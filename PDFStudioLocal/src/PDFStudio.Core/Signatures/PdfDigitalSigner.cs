using System.Formats.Asn1;
using System.Globalization;
using System.Security.Cryptography.Pkcs;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Forms;
using PDFStudio.Core.Split;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Signatures;

public enum SignatureVerificationTimeMode
{
    CurrentTime,
    Timestamp,
    SigningTime,
    Custom
}

public enum PadesConformanceLevel
{
    Unknown = 0,
    BB = 1,
    BT = 2,
    BLT = 3,
    BLTA = 4
}

public sealed record SignatureVerificationOptions(
    SignatureVerificationTimeMode Mode = SignatureVerificationTimeMode.CurrentTime,
    DateTimeOffset? CustomTime = null,
    EutlTrustList? EutlList = null)
{
    public static SignatureVerificationOptions Default { get; } = new();
}

public sealed record CertificateSummary(
    string SubjectName,
    string SerialNumber,
    DateTimeOffset NotAfter,
    bool HasPrivateKey,
    string? Thumbprint);

public sealed record SigningCertificateDetails(string Subject, string Issuer, string Serial, DateTime Starts,
    DateTime Ends, string PublicKeyAlgorithm, string Sha256)
{
    internal static SigningCertificateDetails Read(X509Certificate2 certificate) =>
        new(certificate.Subject, certificate.Issuer, certificate.SerialNumber, certificate.NotBefore, certificate.NotAfter,
            certificate.PublicKey.Oid.FriendlyName ?? certificate.PublicKey.Oid.Value ?? "",
            certificate.GetCertHashString(HashAlgorithmName.SHA256));
}

public sealed record PdfSignatureVerificationResult(
    string FieldName,
    string SignerName,
    string SerialNumber,
    string? Reason,
    DateTimeOffset? CertificateExpiresAt,
    bool ByteRangeDigestValid,
    bool CryptographicSignatureValid,
    string StatusSummary)
{
    public bool IsValid => ByteRangeDigestValid && CryptographicSignatureValid;
    public bool VerificationUnavailable { get; init; }
    public string? Location { get; init; }
    public string? ContactInfo { get; init; }
    public IEnumerable<string> DeclaredDetails
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Reason)) yield return $"Motivo: {Reason}";
            if (!string.IsNullOrWhiteSpace(Location)) yield return $"Local: {Location}";
            if (!string.IsNullOrWhiteSpace(ContactInfo)) yield return $"Contato: {ContactInfo}";
        }
    }
    public string StatusIcon => VerificationUnavailable ? "?" : !IsValid ? "✕" : TrustedByWindows == true ? "✓" : "?";
    public string StatusLabel => VerificationUnavailable ? "Validação indisponível" : !IsValid ? "Assinatura inválida" :
        TrustedByWindows == true ? "Assinatura válida e confiável" : "Integridade confirmada · confiança não confirmada";
    public SigningCertificateDetails? Certificate { get; init; }
    public bool CoversCurrentRevision { get; init; }
    public bool? TrustedByWindows { get; init; }
    public DateTimeOffset? Timestamp { get; init; }
    public bool? TimestampTrustedByWindows { get; init; }
    public DateTimeOffset? SigningTime { get; init; }
    public DateTimeOffset? EffectiveVerificationTime { get; init; }
    public string? VerificationTimeSource { get; init; }
    public bool CertificateValidAtVerificationTime { get; init; } = true;
    public bool HasSignatureTimestamp => Timestamp.HasValue;
    public PadesConformanceLevel PadesLevel { get; init; } = PadesConformanceLevel.Unknown;
    public bool LtvEnabled { get; init; }
    public RevocationStatus RevocationStatus { get; init; } = RevocationStatus.Unknown;
    public string? RevocationDetail { get; init; }
    public bool IsDocumentTimestamp { get; init; }
    public QualifiedSignatureAssessment? QualifiedAssessment { get; init; }
    public string QualifiedBadgeLabel => QualifiedAssessment?.BadgeLabel ?? "";
    public int RevisionLength { get; internal init; }
    internal string? RevisionSha256 { get; init; }
    internal string? CmsSha1Hex { get; init; }
    internal X509Certificate2Collection? EmbeddedCertificates { get; init; }
}

/// <summary>
/// Assinatura Digital PAdES/PKCS#7 offline (.pfx A1 e Windows Store A1/A3) e verificador criptográfico local (Fase 6).
/// </summary>
public static partial class PdfDigitalSigner
{
    private const int ContentsHexLength = 8192 * 2; // 8 KB DER em hexadecimal
    private const int TimestampContentsHexLength = 16384 * 2; // 16 KB DER quando inclui carimbo RFC 3161
    private const string ByteRangePlaceholder = "[0 0000000000 0000000000 0000000000]";

    /// <summary>Cria um certificado autoassinado em arquivo PKCS#12 (<c>.pfx</c>) para testes ou uso local interno.</summary>
    public static void CreateSelfSignedPfx(string commonName, string password, string outputPfxPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commonName);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPfxPath);

        using var rsa = RSA.Create(2048);
        var subject = new X500DistinguishedNameBuilder();
        subject.AddCommonName(commonName);
        var req = new CertificateRequest(
            subject.Build(),
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, false));

        var now = DateTimeOffset.UtcNow;
        using var cert = req.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(2));
        var pfxBytes = cert.ExportPkcs12(Pkcs12ExportPbeParameters.Pbes2Aes256Sha256, password);
        try { WriteIdentityFile(outputPfxPath, pfxBytes); }
        finally { CryptographicOperations.ZeroMemory(pfxBytes); }
    }

    public static void ExportPublicCertificate(string pfxPath, string? password, string outputPath)
    {
        if (string.Equals(Path.GetFullPath(pfxPath), Path.GetFullPath(outputPath), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um arquivo diferente do original para o certificado público.");
        using var cert = X509CertificateLoader.LoadPkcs12FromFile(pfxPath, password, X509KeyStorageFlags.EphemeralKeySet);
        WriteIdentityFile(outputPath, cert.Export(X509ContentType.Cert));
    }

    private static void WriteIdentityFile(string path, byte[] bytes)
    {
        var destination = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, destination, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    public static X509Certificate2 LoadPfx(string pfxPath, string? password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pfxPath);
        return X509CertificateLoader.LoadPkcs12FromFile(pfxPath, password);
    }

    /// <summary>Lista certificados pessoais com chave privada no repositório do Windows (A1/A3).</summary>
    public static IReadOnlyList<CertificateSummary> ListWindowsStoreCertificates()
    {
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly);
        var list = new List<CertificateSummary>();
        foreach (var cert in store.Certificates)
        {
            using var owned = cert;
            if (!cert.HasPrivateKey) continue;
            list.Add(new CertificateSummary(
                cert.GetNameInfo(X509NameType.SimpleName, false),
                cert.SerialNumber,
                new DateTimeOffset(cert.NotAfter.ToUniversalTime(), TimeSpan.Zero),
                cert.HasPrivateKey,
                cert.Thumbprint));
        }
        return list;
    }

    public static bool CanSignWith(X509Certificate2 certificate, DateTime now) =>
        certificate.HasPrivateKey && now >= certificate.NotBefore && now <= certificate.NotAfter &&
        certificate.Extensions.OfType<X509KeyUsageExtension>().All(usage =>
            (usage.KeyUsages & (X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation)) != 0);

    /// <summary>
    /// Assina o PDF aplicando campo <c>/Sig</c>, aparência visual na página e envelope CMS PKCS#7 destacado sobre <c>/ByteRange</c>.
    /// </summary>
    public static void SignPdf(
        string sourcePath,
        string outputPath,
        X509Certificate2 certificate,
        string reason = "Documento aprovado e assinado",
        string location = "Brasil",
        int pageIndex = 0,
        ModelBounds? visualBox = null, HashAlgorithmName? digest = null, bool usePades = true, string? contactInfo = null, SignatureAppearance? appearance = null, SignatureTextLayout? textLayout = null, TimestampTokenProvider? timestampProvider = null) =>
        SignPdfCore(sourcePath, outputPath, certificate, reason, location, pageIndex, visualBox, null, digest, usePades, contactInfo, appearance, textLayout, timestampProvider, externalCmsBuilder: null);

    public static void SignField(string sourcePath, string outputPath, X509Certificate2 certificate,
        string fieldName, int pageIndex, string reason = "Documento aprovado e assinado", string location = "Brasil",
        HashAlgorithmName? digest = null, bool usePades = true, string? contactInfo = null, SignatureAppearance? appearance = null, SignatureTextLayout? textLayout = null, TimestampTokenProvider? timestampProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldName);
        SignPdfCore(sourcePath, outputPath, certificate, reason, location, pageIndex, null, fieldName, digest, usePades, contactInfo, appearance, textLayout, timestampProvider, externalCmsBuilder: null);
    }

    internal static void SignPdfWithExternalCms(
        string sourcePath,
        string outputPath,
        X509Certificate2 publicCertificate,
        Func<byte[], HashAlgorithmName, byte[]> externalCmsBuilder,
        string reason = "Assinado com token PKCS#11",
        string location = "Brasil",
        int pageIndex = 0,
        ModelBounds? visualBox = null,
        HashAlgorithmName? digest = null,
        bool usePades = true,
        string? contactInfo = null,
        SignatureAppearance? appearance = null,
        SignatureTextLayout? textLayout = null,
        TimestampTokenProvider? timestampProvider = null) =>
        SignPdfCore(sourcePath, outputPath, publicCertificate, reason, location, pageIndex, visualBox, null, digest, usePades, contactInfo, appearance, textLayout, timestampProvider, externalCmsBuilder);

    private static void SignPdfCore(string sourcePath, string outputPath, X509Certificate2 certificate,
        string reason, string location, int pageIndex, ModelBounds? visualBox, string? fieldName, HashAlgorithmName? digest, bool usePades,
        string? contactInfo, SignatureAppearance? appearance, SignatureTextLayout? textLayout, TimestampTokenProvider? timestampProvider,
        Func<byte[], HashAlgorithmName, byte[]>? externalCmsBuilder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(certificate);
        var digestAlgorithm = digest ?? HashAlgorithmName.SHA256;
        string oid = digestAlgorithm.Name switch
        {
            "SHA256" => "2.16.840.1.101.3.4.2.1",
            "SHA384" => "2.16.840.1.101.3.4.2.2",
            "SHA512" => "2.16.840.1.101.3.4.2.3",
            _ => throw new ArgumentException("Escolha SHA-256, SHA-384 ou SHA-512.", nameof(digest))
        };
        if (externalCmsBuilder is null && !certificate.HasPrivateKey)
        {
            throw new InvalidOperationException("O certificado escolhido não possui chave privada para assinar.");
        }

        var sourceBytes = File.ReadAllBytes(sourcePath);
        using var reader = PdfTextObjectReader.OpenSignatureSnapshot(sourceBytes);
        var rootObjNum = reader.RootObjectNumber();
        var catalogDict = rootObjNum > 0 ? reader.DictionaryOf(rootObjNum) : null;
        if (catalogDict is null)
        {
            throw new NotSupportedException("PDF incompatível ou com catálogo comprimido (/ObjStm). Salve uma cópia padrão antes de assinar.");
        }

        var pagesAt = PdfDictionaryText.FindTopLevelKey(catalogDict, "Pages");
        var pagesRef = pagesAt >= 0 ? PdfDictionaryText.ReadReference(catalogDict, PdfDictionaryText.SkipWhitespace(catalogDict, pagesAt)).objNum : -1;
        if (pagesRef <= 0)
        {
            throw new InvalidDataException("Catálogo do PDF sem árvore /Pages.");
        }

        var pageTree = PdfPageTree.Read(pagesRef, reader);
        if (pageTree.PageCount == 0)
        {
            throw new InvalidDataException("O documento não possui páginas.");
        }

        var clampedPage = Math.Clamp(pageIndex, 0, pageTree.PageCount - 1);
        var pageObjNum = pageTree.PageOrder[clampedPage];
        var pageDict = pageTree.Leaves[pageObjNum].Dictionary;

        var maxObj = reader.HighestIndexedObject;
        var sigObjNum = maxObj + 1;
        var widgetObjNum = maxObj + 2;
        var lastNumber = widgetObjNum;

        IReadOnlyList<PdfFormField> existing = fieldName is null ? [] :
            FindUnsignedField(reader, fieldName, clampedPage);
        if (fieldName is not null)
        {
            var seed = SignatureSeedValues.ReadFromReader(reader, fieldName);
            reason = SignatureSeedValues.Validate(seed, usePades, reason, timestampProvider is not null) ?? reason;
        }
        var fieldLock = existing.FirstOrDefault()?.SignatureLock;
        var rotation = pageTree.EffectiveRotation(pageObjNum);
        var box = existing.FirstOrDefault(f => f.PageIndex == clampedPage)?.Bounds ?? visualBox ?? reader.DefaultSignatureBox(clampedPage, rotation);
        var signerName = certificate.GetNameInfo(X509NameType.SimpleName, false);
        var signDate = DateTimeOffset.UtcNow;

        var objects = new List<(int ObjNum, byte[] BodyBytes)>();
        var faces = new Dictionary<(double Width, double Height, int Rotation), int>();
        appearance ??= new SignatureAppearance();
        int FaceFor(ModelBounds bounds, int angle)
        {
            double width = angle is 90 or 270 ? bounds.Height : bounds.Width;
            double height = angle is 90 or 270 ? bounds.Width : bounds.Height;
            var key = (width, height, angle);
            if (faces.TryGetValue(key, out int face)) return face;
            face = ++lastNumber;
            if (bounds.IsEmpty)
                objects.Add((face, BuildStreamObjBytes(face, "<< /Type /XObject /Subtype /Form /BBox [0 0 1 1] /Resources << >> /Length 0 >>", [])));
            else
            {
                var pdf = appearance.CreatePdf((float)width, (float)height, signerName, reason, location, contactInfo, signDate, textLayout);
                AddSignatureFace(pdf, width, height, angle, face, objects, () => ++lastNumber);
            }
            faces[key] = face;
            return face;
        }

        // 2. Dicionário /Sig com marcador fixo para ByteRange e Contents hexadecimal
        int reservedHexLength = timestampProvider is null ? ContentsHexLength : TimestampContentsHexLength;
        var contentsPlaceholder = new string('0', reservedHexLength);
        var subfilter = usePades ? "ETSI.CAdES.detached" : "adbe.pkcs7.detached";
        static string Entry(string key, string? text) => string.IsNullOrWhiteSpace(text) ? "" : $" /{key} {PdfDictionaryText.TextString(text)}";
        var details = Entry("Reason", reason) + Entry("Location", location) + Entry("ContactInfo", contactInfo);
        if (fieldLock is not null)
            details += $" /Reference [<< /Type /SigRef /TransformMethod /FieldMDP /Data {rootObjNum} {reader.GenerationOf(rootObjNum)} R" +
                $" /TransformParams << /Type /TransformParams /V /1.2 {AcroFormEngine.FieldLockEntries(fieldLock)} >> >>]";
        var sigDict = string.Create(
            CultureInfo.InvariantCulture,
            $"<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /{subfilter} /ByteRange {ByteRangePlaceholder} /Contents <{contentsPlaceholder}> /Name {PdfDictionaryText.TextString(signerName)}{details} /M (D:{signDate:yyyyMMddHHmmss}+00'00') >>");

        // 3. Widget /FT /Sig ligado à página e ao /AcroForm
        var widgetName = $"Assinatura_{sigObjNum}";
        var updatedCatalog = AppendAcroFormFieldAndSigFlag(reader, catalogDict, existing.Count == 0 ? $"{widgetObjNum} 0 R" : null);
        if (fieldLock != null)
            updatedCatalog = AcroFormEngine.EnsureFieldLockVersion(updatedCatalog, sourceBytes.AsSpan(0, Math.Min(1024, sourceBytes.Length)));

        var tmpPreSign = outputPath + "." + Guid.NewGuid().ToString("N") + ".presign.tmp";
        objects.Add((sigObjNum, Encoding.Latin1.GetBytes($"{sigObjNum} 0 obj\n{sigDict}\nendobj\n")));
        objects.Add((rootObjNum, Encoding.Latin1.GetBytes($"{rootObjNum} {reader.GenerationOf(rootObjNum)} obj\n{updatedCatalog}\nendobj\n")));
        void AddDictionary(int number, string dictionary) =>
            objects.Add((number, Encoding.Latin1.GetBytes($"{number} {reader.GenerationOf(number)} obj\n{dictionary}\nendobj\n")));
        if (existing.Count == 0)
        {
            var widgetDict = string.Create(
                CultureInfo.InvariantCulture,
                $"<< /Type /Annot /Subtype /Widget /FT /Sig /T ({widgetName}) /Rect [{N(box.Left)} {N(box.Bottom)} {N(box.Right)} {N(box.Top)}] /P {pageObjNum} {reader.GenerationOf(pageObjNum)} R /V {sigObjNum} 0 R /F 132 /AP << /N {FaceFor(box, rotation)} 0 R >> >>");
            AddDictionary(widgetObjNum, widgetDict);
            AddDictionary(pageObjNum, AppendRefToArrayEntry(reader, pageDict, "Annots", $"{widgetObjNum} 0 R"));
        }
        else
        {
            int owner = FieldOwner(existing[0]);
            var revised = new Dictionary<int, string>
                { [owner] = PdfAEngine.SetEntry(reader.DictionaryOf(owner)!, "V", $"{sigObjNum} 0 R") };
            foreach (var widget in existing)
            {
                int number = widget.WidgetObjectNumber;
                var dictionary = revised.GetValueOrDefault(number) ?? reader.DictionaryOf(number)!;
                revised[number] = PdfAEngine.SetEntry(dictionary, "AP", $"<< /N {FaceFor(widget.Bounds, widget.AppearanceRotation)} 0 R >>");
            }
            if (fieldLock is not null) AcroFormEngine.ApplySignedFieldLock(reader, catalogDict, fieldLock, revised);
            foreach (var item in revised) AddDictionary(item.Key, item.Value);
        }

        byte[] pdfBytes;
        try
        {
            PdfAEngine.AppendIncrementalObjects(sourceBytes, tmpPreSign, objects, lastNumber, rootObjNum, reader);
            pdfBytes = File.ReadAllBytes(tmpPreSign);
        }
        finally { File.Delete(tmpPreSign); }

        var appended = pdfBytes.AsSpan(sourceBytes.Length);
        var markerOffset = appended.IndexOf(Encoding.ASCII.GetBytes($"<{contentsPlaceholder}>"));
        if (markerOffset < 0)
        {
            throw new InvalidOperationException("Não foi possível localizar o marcador de conteúdo da assinatura.");
        }

        var ltOffset = sourceBytes.Length + markerOffset;
        var gtOffset = ltOffset + 1 + reservedHexLength; // posição do '>'
        var secondRangeStart = gtOffset + 1;
        var secondRangeLen = pdfBytes.Length - secondRangeStart;

        var brIdx = appended[..markerOffset].LastIndexOf(Encoding.ASCII.GetBytes(ByteRangePlaceholder));
        if (brIdx < 0)
        {
            throw new InvalidOperationException("Não foi possível localizar o marcador /ByteRange.");
        }

        var actualByteRange = string.Create(
            CultureInfo.InvariantCulture,
            $"[0 {ltOffset} {secondRangeStart} {secondRangeLen}]").PadRight(ByteRangePlaceholder.Length, ' ');
        var brBytes = Encoding.ASCII.GetBytes(actualByteRange);
        brBytes.CopyTo(appended[brIdx..]);

        var signedContent = SignedContent(pdfBytes, ltOffset, secondRangeStart, secondRangeLen);
        var cmsDer = externalCmsBuilder is not null
            ? externalCmsBuilder(signedContent, digestAlgorithm)
            : SignContent(certificate, signedContent, oid, usePades, digestAlgorithm, timestampProvider);
        if (cmsDer.Length * 2 > reservedHexLength)
        {
            throw new InvalidOperationException("Envelope PKCS#7 excede o buffer reservado para a assinatura.");
        }

        WritePatchedPdf(pdfBytes, ltOffset, cmsDer, outputPath);
    }

    /// <summary>Acrescenta carimbo do tempo de documento (/Type /DocTimeStamp /SubFilter /ETSI.RFC3161) para PAdES B-LTA.</summary>
    public static void AppendDocumentTimestamp(
        string sourcePath,
        string outputPath,
        TimestampTokenProvider timestampProvider,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(timestampProvider);
        token.ThrowIfCancellationRequested();

        var sourceBytes = File.ReadAllBytes(sourcePath);
        using var reader = PdfTextObjectReader.OpenSignatureSnapshot(sourceBytes);
        var rootObjNum = reader.RootObjectNumber();
        var catalogDict = rootObjNum > 0 ? reader.DictionaryOf(rootObjNum) : null;
        if (catalogDict is null)
            throw new NotSupportedException("PDF incompatível ou catálogo indisponível para carimbo do tempo de documento.");

        var pagesAt = PdfDictionaryText.FindTopLevelKey(catalogDict, "Pages");
        var pagesRef = pagesAt >= 0 ? PdfDictionaryText.ReadReference(catalogDict, PdfDictionaryText.SkipWhitespace(catalogDict, pagesAt)).objNum : -1;
        if (pagesRef <= 0)
            throw new InvalidDataException("Catálogo do PDF sem árvore /Pages.");
        var pageTree = PdfPageTree.Read(pagesRef, reader);
        if (pageTree.PageCount == 0)
            throw new InvalidDataException("O documento não possui páginas.");

        int pageObjNum = pageTree.PageOrder[0];
        string pageDict = pageTree.Leaves[pageObjNum].Dictionary;
        int maxObj = reader.HighestIndexedObject;
        int tsObjNum = maxObj + 1;
        int widgetObjNum = maxObj + 2;
        int lastNumber = widgetObjNum;

        int reservedHexLength = TimestampContentsHexLength;
        string contentsPlaceholder = new('0', reservedHexLength);
        string tsDict = $"<< /Type /DocTimeStamp /Filter /Adobe.PPKLite /SubFilter /ETSI.RFC3161 /ByteRange {ByteRangePlaceholder} /Contents <{contentsPlaceholder}> >>";
        string widgetName = $"DocTimeStamp_{tsObjNum}";
        string updatedCatalog = AppendAcroFormFieldAndSigFlag(reader, catalogDict, $"{widgetObjNum} 0 R");
        string widgetDict = $"<< /Type /Annot /Subtype /Widget /FT /Sig /T ({widgetName}) /Rect [0 0 0 0] /P {pageObjNum} {reader.GenerationOf(pageObjNum)} R /V {tsObjNum} 0 R /F 132 >>";

        var objects = new List<(int ObjNum, byte[] BodyBytes)>
        {
            (tsObjNum, Encoding.Latin1.GetBytes($"{tsObjNum} 0 obj\n{tsDict}\nendobj\n")),
            (widgetObjNum, Encoding.Latin1.GetBytes($"{widgetObjNum} {reader.GenerationOf(widgetObjNum)} obj\n{widgetDict}\nendobj\n")),
            (pageObjNum, Encoding.Latin1.GetBytes($"{pageObjNum} {reader.GenerationOf(pageObjNum)} obj\n{AppendRefToArrayEntry(reader, pageDict, "Annots", $"{widgetObjNum} 0 R")}\nendobj\n")),
            (rootObjNum, Encoding.Latin1.GetBytes($"{rootObjNum} {reader.GenerationOf(rootObjNum)} obj\n{updatedCatalog}\nendobj\n"))
        };

        var tmpPreSign = outputPath + "." + Guid.NewGuid().ToString("N") + ".tspresign.tmp";
        byte[] pdfBytes;
        try
        {
            PdfAEngine.AppendIncrementalObjects(sourceBytes, tmpPreSign, objects, lastNumber, rootObjNum, reader);
            pdfBytes = File.ReadAllBytes(tmpPreSign);
        }
        finally
        {
            if (File.Exists(tmpPreSign)) File.Delete(tmpPreSign);
        }

        var appended = pdfBytes.AsSpan(sourceBytes.Length);
        var markerOffset = appended.IndexOf(Encoding.ASCII.GetBytes($"<{contentsPlaceholder}>"));
        if (markerOffset < 0)
            throw new InvalidOperationException("Não foi possível localizar o marcador de conteúdo do carimbo do tempo.");

        int ltOffset = sourceBytes.Length + markerOffset;
        int gtOffset = ltOffset + 1 + reservedHexLength;
        int secondRangeStart = gtOffset + 1;
        int secondRangeLen = pdfBytes.Length - secondRangeStart;

        int brIdx = appended[..markerOffset].LastIndexOf(Encoding.ASCII.GetBytes(ByteRangePlaceholder));
        if (brIdx < 0)
            throw new InvalidOperationException("Não foi possível localizar o marcador /ByteRange do carimbo.");

        var actualByteRange = string.Create(CultureInfo.InvariantCulture, $"[0 {ltOffset} {secondRangeStart} {secondRangeLen}]").PadRight(ByteRangePlaceholder.Length, ' ');
        Encoding.ASCII.GetBytes(actualByteRange).CopyTo(appended[brIdx..]);

        byte[] tsToken = timestampProvider(SignedContent(pdfBytes, ltOffset, secondRangeStart, secondRangeLen), HashAlgorithmName.SHA256);
        if (tsToken.Length * 2 > reservedHexLength)
            throw new InvalidOperationException("Token RFC 3161 excede o buffer reservado.");

        WritePatchedPdf(pdfBytes, ltOffset, tsToken, outputPath);
    }

    /// <summary>Promove um PDF assinado para PAdES B-LT (/DSS e /VRI) e opcionalmente B-LTA (+ DocTimeStamp).</summary>
    public static void UpgradeToPadesLtv(
        string sourcePath,
        string outputPath,
        PdfLtvData ltvData,
        TimestampTokenProvider? archiveTimestampProvider = null,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(ltvData);

        if (archiveTimestampProvider is null)
        {
            PdfLtvStore.EmbedLtv(sourcePath, outputPath, ltvData, token);
            return;
        }

        var ltvStage = outputPath + "." + Guid.NewGuid().ToString("N") + ".ltv.tmp";
        try
        {
            PdfLtvStore.EmbedLtv(sourcePath, ltvStage, ltvData, token);
            AppendDocumentTimestamp(ltvStage, outputPath, archiveTimestampProvider, token);
        }
        finally
        {
            if (File.Exists(ltvStage)) File.Delete(ltvStage);
        }
    }

    private static void WritePatchedPdf(byte[] pdfBytes, int ltOffset, byte[] derBytes, string outputPath)
    {
        var hex = Convert.ToHexString(derBytes).ToLowerInvariant();
        var hexBytes = Encoding.ASCII.GetBytes(hex);
        Array.Copy(hexBytes, 0, pdfBytes, ltOffset + 1, hexBytes.Length);

        var outTmp = outputPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(outTmp, pdfBytes);
            File.Move(outTmp, outputPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(outTmp)) File.Delete(outTmp);
        }
    }

    /// <summary>Verifica todas as assinaturas digitais (/Type /Sig) de um PDF offline usando SHA-256 + PKCS#7 DER.</summary>
    public static IReadOnlyList<PdfSignatureVerificationResult> VerifyPdfSignatures(string pdfPath, CancellationToken token = default) =>
        VerifyPdfSignatures(pdfPath, SignatureVerificationOptions.Default, token);

    /// <summary>Verifica todas as assinaturas digitais considerando o modo/data de verificação escolhidos.</summary>
    public static IReadOnlyList<PdfSignatureVerificationResult> VerifyPdfSignatures(
        string pdfPath,
        SignatureVerificationOptions? options,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        options ??= SignatureVerificationOptions.Default;
        var qpdf = new QpdfTool();
        var file = Path.GetFullPath(pdfPath);
        var fieldsResult = qpdf.Run(["--warning-exit-0", "--json", "--json-key=acroform", file], token);
        if (!fieldsResult.Success) throw new InvalidDataException(fieldsResult.StandardError.Trim());
        var fields = JsonNode.Parse(fieldsResult.StandardOutput)!["acroform"]!["fields"]!.AsArray()
            .OfType<JsonObject>().Where(f => (string?)f["fieldtype"] == "/Sig" && f["value"] is not null).ToArray();
        if (fields.Length == 0) return [];
        var references = fields.Select(f => f["value"]).OfType<JsonValue>().Select(v => v.ToString()).Distinct().ToArray();
        JsonObject? objects = null;
        if (references.Length > 0)
        {
            var args = new List<string> { "--warning-exit-0", "--json-output", "--json-stream-data=none" };
            foreach (var id in references)
            {
                if (!id.EndsWith(" R", StringComparison.Ordinal)) throw new InvalidDataException("Referência de assinatura inválida.");
                args.Add("--json-object=" + id[..^2].Replace(' ', ','));
            }
            args.Add(file);
            var result = qpdf.Run(args, token);
            if (!result.Success) throw new InvalidDataException(result.StandardError.Trim());
            objects = JsonNode.Parse(result.StandardOutput)!["qpdf"]![1]!.AsObject();
        }
        token.ThrowIfCancellationRequested();
        var bytes = File.ReadAllBytes(file);
        var dss = PdfLtvStore.ReadDss(file, token);
        var rawResults = fields.DistinctBy(f => ((string?)f["fullname"], f["value"]?.ToJsonString())).Select(field =>
        {
            token.ThrowIfCancellationRequested();
            var value = field["value"];
            var dict = value as JsonObject ?? objects?["obj:" + value]?["value"] as JsonObject;
            return VerifyField(bytes, (string?)field["fullname"] ?? "Assinatura", dict, options) with
            {
                Location = SignatureText(dict, "/Location"), ContactInfo = SignatureText(dict, "/ContactInfo")
            };
        }).ToArray();

        int maxDocTimestampRevision = rawResults
            .Where(r => r.IsDocumentTimestamp && r.IsValid)
            .Select(r => r.RevisionLength)
            .DefaultIfEmpty(0)
            .Max();

        return rawResults.Select(r => EnrichWithLtvAndRevocation(r, dss, maxDocTimestampRevision)).ToArray();
    }

    private static PdfSignatureVerificationResult EnrichWithLtvAndRevocation(
        PdfSignatureVerificationResult result,
        PdfDssSnapshot dss,
        int maxDocTimestampRevision)
    {
        if (result.IsDocumentTimestamp)
            return result;

        var extraCerts = new X509Certificate2Collection();
        if (result.EmbeddedCertificates is not null)
            extraCerts.AddRange(result.EmbeddedCertificates);
        var ownedDssCerts = new List<X509Certificate2>();
        foreach (var derCert in dss.Certificates)
        {
            try
            {
                var c = X509CertificateLoader.LoadCertificate(derCert);
                ownedDssCerts.Add(c);
                extraCerts.Add(c);
            }
            catch (CryptographicException) { }
        }

        try
        {
            bool hasLtvEvidence = dss.HasDss &&
                ((result.CmsSha1Hex is not null && dss.VriKeys.Contains(result.CmsSha1Hex))
                 || dss.Certificates.Count > 0 || dss.Crls.Count > 0 || dss.Ocsps.Count > 0);
            bool hasArchiveTimestamp = maxDocTimestampRevision > result.RevisionLength && result.RevisionLength > 0;

            PadesConformanceLevel level = hasLtvEvidence && hasArchiveTimestamp
                ? PadesConformanceLevel.BLTA
                : hasLtvEvidence
                    ? PadesConformanceLevel.BLT
                    : result.HasSignatureTimestamp
                        ? PadesConformanceLevel.BT
                        : result.IsValid ? PadesConformanceLevel.BB : PadesConformanceLevel.Unknown;

            RevocationCheckResult? revocation = null;
            if (result.Certificate is not null)
            {
                X509Certificate2? leaf = FindLeafCertificate(result.EmbeddedCertificates, result.Certificate.Sha256);
                if (leaf is not null)
                {
                    X509Certificate2? issuer = extraCerts.OfType<X509Certificate2>()
                        .FirstOrDefault(c => c.SubjectName.RawData.SequenceEqual(leaf.IssuerName.RawData) && c.Thumbprint != leaf.Thumbprint)
                        ?? (leaf.SubjectName.RawData.SequenceEqual(leaf.IssuerName.RawData) ? leaf : null);
                    var evalAt = result.EffectiveVerificationTime ?? DateTimeOffset.UtcNow;
                    revocation = RevocationValidator.CheckCertificate(leaf, issuer, dss.Crls, dss.Ocsps, evalAt);
                }
            }

            string summary = result.StatusSummary;
            if (level != PadesConformanceLevel.Unknown)
                summary += $" [PAdES {(level switch { PadesConformanceLevel.BB => "B-B", PadesConformanceLevel.BT => "B-T", PadesConformanceLevel.BLT => "B-LT", PadesConformanceLevel.BLTA => "B-LTA", _ => "" })}]";
            if (revocation is not null && revocation.Status != RevocationStatus.Unknown)
                summary += $" Revogação: {revocation.Detail}";

            return result with
            {
                PadesLevel = level,
                LtvEnabled = hasLtvEvidence,
                RevocationStatus = revocation?.Status ?? RevocationStatus.Unknown,
                RevocationDetail = revocation?.Detail,
                StatusSummary = summary,
                EmbeddedCertificates = null
            };
        }
        finally
        {
            foreach (var owned in ownedDssCerts) owned.Dispose();
        }
    }

    private static X509Certificate2? FindLeafCertificate(X509Certificate2Collection? certs, string sha256)
    {
        if (certs is null) return null;
        foreach (var c in certs)
        {
            if (string.Equals(c.GetCertHashString(HashAlgorithmName.SHA256), sha256, StringComparison.OrdinalIgnoreCase))
                return c;
        }
        return null;
    }

    /// <summary>Limpa o valor de um campo de assinatura (/V e aparência) ou de todos os campos assinados via atualização incremental.</summary>
    public static int ClearSignatureFields(string sourcePath, string outputPath, string? fieldName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        var sourceBytes = File.ReadAllBytes(sourcePath);
        using var reader = PdfTextObjectReader.OpenSignatureSnapshot(sourceBytes);
        var rootObjNum = reader.RootObjectNumber();
        var catalogDict = rootObjNum > 0 ? reader.DictionaryOf(rootObjNum) : null;
        if (catalogDict is null)
            throw new NotSupportedException("PDF incompatível ou com catálogo comprimido (/ObjStm). Salve uma cópia padrão antes de limpar assinaturas.");

        var allSigWidgets = AcroFormEngine.ReadFields(reader)
            .Where(f => f.Kind == PdfFormFieldKind.SignatureField && f.IsSigned)
            .ToList();
        var targets = string.IsNullOrWhiteSpace(fieldName)
            ? allSigWidgets
            : allSigWidgets.Where(f => string.Equals(f.Name, fieldName, StringComparison.Ordinal)).ToList();
        if (targets.Count == 0)
        {
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(fieldName)
                ? "Não há campos de assinatura preenchidos neste documento."
                : "O campo de assinatura selecionado não contém assinatura para limpar.");
        }

        var clearedOwners = targets.Select(FieldOwner).ToHashSet();
        var remainingSigned = allSigWidgets.Any(f => !clearedOwners.Contains(FieldOwner(f)));

        var revised = new Dictionary<int, string>();
        string ReadCurrent(int objNum) =>
            revised.TryGetValue(objNum, out var existingDict)
                ? existingDict
                : reader.DictionaryOf(objNum) ?? throw new InvalidDataException($"Dicionário de objeto {objNum} ausente.");

        foreach (int ownerObjNum in clearedOwners)
        {
            var dict = PdfDictionaryText.RemoveEntry(ReadCurrent(ownerObjNum), "V");
            revised[ownerObjNum] = dict;
        }

        foreach (var widget in targets)
        {
            int wObjNum = widget.WidgetObjectNumber;
            var wDict = PdfDictionaryText.RemoveEntry(ReadCurrent(wObjNum), "AP");
            if (PdfDictionaryText.FindTopLevelKey(wDict, "V") >= 0)
                wDict = PdfDictionaryText.RemoveEntry(wDict, "V");
            revised[wObjNum] = wDict;
        }

        if (!remainingSigned)
        {
            var updatedCatalog = catalogDict;
            if (PdfDictionaryText.FindTopLevelKey(updatedCatalog, "Perms") >= 0)
                updatedCatalog = PdfDictionaryText.RemoveEntry(updatedCatalog, "Perms");

            var afAt = PdfDictionaryText.FindTopLevelKey(updatedCatalog, "AcroForm");
            if (afAt >= 0)
            {
                var vs = PdfDictionaryText.SkipWhitespace(updatedCatalog, afAt);
                var ve = PdfDictionaryText.SkipValue(updatedCatalog, vs);
                if (PdfDictionaryText.IsDirectDictionary(updatedCatalog, vs))
                {
                    var acroDict = PdfDictionaryText.ReadBalancedDictionary(updatedCatalog, vs) ?? "<< >>";
                    acroDict = PdfDictionaryText.RemoveEntry(acroDict, "SigFlags");
                    updatedCatalog = updatedCatalog[..vs] + acroDict + updatedCatalog[ve..];
                }
                else
                {
                    var afRef = PdfDictionaryText.ReadReference(updatedCatalog, vs).objNum;
                    if (afRef > 0 && reader.DictionaryOf(afRef) is { } afDict)
                    {
                        revised[afRef] = PdfDictionaryText.RemoveEntry(afDict, "SigFlags");
                    }
                }
            }

            if (updatedCatalog != catalogDict)
                revised[rootObjNum] = updatedCatalog;
        }

        var objects = new List<(int ObjNum, byte[] BodyBytes)>(revised.Count);
        foreach (var (objNum, dict) in revised)
            objects.Add((objNum, Encoding.Latin1.GetBytes($"{objNum} {reader.GenerationOf(objNum)} obj\n{dict}\nendobj\n")));

        var outTmp = outputPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            PdfAEngine.AppendIncrementalObjects(sourceBytes, outTmp, objects, reader.HighestIndexedObject, rootObjNum, reader);
            var resolved = Path.GetFullPath(outputPath);
            Directory.CreateDirectory(Path.GetDirectoryName(resolved)!);
            File.Move(outTmp, resolved, overwrite: true);
        }
        finally { File.Delete(outTmp); }

        return clearedOwners.Count;
    }

    private static string? SignatureText(JsonObject? dictionary, string key) =>
        dictionary?[key] is JsonValue value && value.TryGetValue<string>(out var text) && text.StartsWith("u:", StringComparison.Ordinal)
            ? text[2..] : null;

    private static DateTimeOffset? TryParsePdfDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var text = raw.Trim();
        if (text.StartsWith("D:", StringComparison.OrdinalIgnoreCase)) text = text[2..];
        if (text.Length < 4 || !int.TryParse(text[..4], CultureInfo.InvariantCulture, out int year)) return null;
        int month = text.Length >= 6 && int.TryParse(text.AsSpan(4, 2), CultureInfo.InvariantCulture, out int m) ? m : 1;
        int day = text.Length >= 8 && int.TryParse(text.AsSpan(6, 2), CultureInfo.InvariantCulture, out int d) ? d : 1;
        int hour = text.Length >= 10 && int.TryParse(text.AsSpan(8, 2), CultureInfo.InvariantCulture, out int h) ? h : 0;
        int minute = text.Length >= 12 && int.TryParse(text.AsSpan(10, 2), CultureInfo.InvariantCulture, out int mi) ? mi : 0;
        int second = text.Length >= 14 && int.TryParse(text.AsSpan(12, 2), CultureInfo.InvariantCulture, out int s) ? s : 0;
        var offset = TimeSpan.Zero;
        if (text.Length > 14)
        {
            char sign = text[14];
            if (sign is '+' or '-')
            {
                var tzPart = text[15..].Replace("'", "");
                if (tzPart.Length >= 2 && int.TryParse(tzPart[..2], CultureInfo.InvariantCulture, out int tzh))
                {
                    int tzm = tzPart.Length >= 4 && int.TryParse(tzPart.AsSpan(2, 2), CultureInfo.InvariantCulture, out int tzmi) ? tzmi : 0;
                    offset = new TimeSpan(tzh, tzm, 0);
                    if (sign == '-') offset = -offset;
                }
            }
        }
        try { return new DateTimeOffset(year, month, day, hour, minute, second, offset).ToUniversalTime(); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private static DateTimeOffset? ExtractCmsSigningTime(SignerInfo signerInfo, JsonObject? dict)
    {
        foreach (CryptographicAttributeObject attr in signerInfo.SignedAttributes)
        {
            if (attr.Oid.Value == "1.2.840.113549.1.9.5" && attr.Values.Count > 0)
            {
                try
                {
                    var st = new Pkcs9SigningTime(attr.Values[0].RawData);
                    return new DateTimeOffset(DateTime.SpecifyKind(st.SigningTime, DateTimeKind.Utc));
                }
                catch (CryptographicException) { }
            }
        }
        return TryParsePdfDate(SignatureText(dict, "/M"));
    }

    private static (DateTimeOffset EffectiveTime, string Source) ResolveVerificationTime(
        SignatureVerificationOptions options,
        DateTimeOffset? timestampTime,
        DateTimeOffset? signingTime) =>
        options.Mode switch
        {
            SignatureVerificationTimeMode.Timestamp =>
                timestampTime.HasValue ? (timestampTime.Value.ToUniversalTime(), "carimbo do tempo") :
                signingTime.HasValue ? (signingTime.Value.ToUniversalTime(), "hora declarada (sem carimbo)") :
                (DateTimeOffset.UtcNow, "hora atual (sem carimbo)"),
            SignatureVerificationTimeMode.SigningTime =>
                signingTime.HasValue ? (signingTime.Value.ToUniversalTime(), "hora da assinatura") :
                timestampTime.HasValue ? (timestampTime.Value.ToUniversalTime(), "carimbo do tempo (sem data declarada)") :
                (DateTimeOffset.UtcNow, "hora atual (sem data declarada)"),
            SignatureVerificationTimeMode.Custom =>
                ((options.CustomTime ?? DateTimeOffset.UtcNow).ToUniversalTime(), "data personalizada"),
            _ => (DateTimeOffset.UtcNow, "hora atual")
        };

    private static bool IsCertificateValidAt(X509Certificate2 certificate, DateTimeOffset atUtc)
    {
        var utc = atUtc.ToUniversalTime();
        var notBefore = new DateTimeOffset(certificate.NotBefore.ToUniversalTime(), TimeSpan.Zero);
        var notAfter = new DateTimeOffset(certificate.NotAfter.ToUniversalTime(), TimeSpan.Zero);
        return utc >= notBefore && utc <= notAfter;
    }

    private static PdfSignatureVerificationResult VerifyField(
        byte[] bytes,
        string field,
        JsonObject? dict,
        SignatureVerificationOptions options)
    {
        var reason = SignatureText(dict, "/Reason");
        PdfSignatureVerificationResult Invalid(string message) => new(field, "Desconhecido", "-", reason, null, false, false, message);
        if (dict?["/ByteRange"] is not JsonArray { Count: 4 } range ||
            !range.All(v => v is JsonValue n && n.TryGetValue<int>(out var offset) && offset >= 0))
            return Invalid("Intervalos da assinatura inválidos.");
        int firstLength = (int)range[1]!, next = (int)range[2]!, lastLength = (int)range[3]!;
        if ((int)range[0]! != 0 || next > bytes.Length || next - (long)firstLength < 2 || lastLength > bytes.Length - next ||
            bytes[firstLength] != '<' || bytes[next - 1] != '>')
            return Invalid("A assinatura não cobre os intervalos esperados desta revisão.");
        try
        {
            var raw = (string?)dict["/Contents"];
            if (raw?.StartsWith("b:", StringComparison.Ordinal) != true) return Invalid("Conteúdo CMS ausente.");
            var contents = Convert.FromHexString(raw[2..]);
            var gap = Encoding.ASCII.GetString(bytes, firstLength + 1, next - firstLength - 2);
            if (gap.Any(char.IsWhiteSpace)) gap = string.Concat(gap.Where(c => !char.IsWhiteSpace(c)));
            if (!Convert.FromHexString(gap).AsSpan().SequenceEqual(contents))
                return Invalid("O intervalo excluído não corresponde ao conteúdo da assinatura.");
            var der = new AsnReader(contents, AsnEncodingRules.BER).ReadEncodedValue();
            if (contents.AsSpan(der.Length).IndexOfAnyExcept((byte)0) >= 0) return Invalid("Preenchimento inválido após o envelope CMS.");
            var signed = SignedContent(bytes, firstLength, next, lastLength);
            var current = next + lastLength == bytes.Length;
            var length = next + lastLength;
            var coverage = current ? "cobre a revisão atual" : "há dados acrescentados depois da revisão assinada";
            if (dict["/SubFilter"]?.ToString() == "/ETSI.RFC3161")
            {
                if (!Rfc3161TimestampToken.TryDecode(der, out var timestamp, out var read) || read != der.Length ||
                    !timestamp.VerifySignatureForData(signed, out var authority) || authority is null)
                    return Invalid("Carimbo do tempo INVÁLIDO ou conteúdo da revisão alterado.");
                var when = timestamp.TokenInfo.Timestamp;
                var (effectiveTime, timeSource) = ResolveVerificationTime(options, when, when);
                var validAtTime = IsCertificateValidAt(authority, effectiveTime);
                var trust = CheckLocalTrust(authority, timestamp.AsSignedCms().Certificates, effectiveTime);
                var validityNote = validAtTime ? "" : $" · certificado fora da validade na data de verificação ({effectiveTime:u})";
                return new(field, authority.GetNameInfo(X509NameType.SimpleName, false), authority.SerialNumber, reason,
                    authority.NotAfter, true, true, $"Carimbo do tempo válido de {when:u} · {coverage} · {TrustLabel(trust)}{validityNote}.")
                    { CoversCurrentRevision = current, TrustedByWindows = trust, Timestamp = when, TimestampTrustedByWindows = trust,
                        SigningTime = when, EffectiveVerificationTime = effectiveTime, VerificationTimeSource = timeSource,
                        CertificateValidAtVerificationTime = validAtTime,
                        Certificate = SigningCertificateDetails.Read(authority),
                        IsDocumentTimestamp = true,
                        RevisionLength = length, RevisionSha256 = Convert.ToHexString(SHA256.HashData(bytes.AsSpan(0, length))) };
            }
            if (dict["/SubFilter"]?.ToString() is not ("/ETSI.CAdES.detached" or "/adbe.pkcs7.detached"))
                return Invalid("Formato de assinatura não avaliado pelo verificador CMS.") with { VerificationUnavailable = true };
            var cms = new SignedCms(new ContentInfo(signed), detached: true);
            cms.Decode(der.Span);
            if (cms.SignerInfos.Count != 1 || cms.SignerInfos[0].Certificate is not { } certificate)
                return Invalid("O certificado do signatário não foi identificado.") with { VerificationUnavailable = true };
            cms.CheckSignature(verifySignatureOnly: true);

            var signingTime = ExtractCmsSigningTime(cms.SignerInfos[0], dict);
            DateTimeOffset? tsTime = null;
            bool? tsTrust = null;
            bool tsAttrPresent = false;
            bool tsFailed = false;
            foreach (CryptographicAttributeObject attribute in cms.SignerInfos[0].UnsignedAttributes)
            {
                if (attribute.Oid.Value != "1.2.840.113549.1.9.16.2.14") continue;
                tsAttrPresent = true;
                foreach (AsnEncodedData item in attribute.Values)
                {
                    try
                    {
                        if (!Rfc3161TimestampToken.TryDecode(item.RawData, out var token, out var size) || size != item.RawData.Length ||
                            !token.VerifySignatureForSignerInfo(cms.SignerInfos[0], out var tsa, cms.Certificates) || tsa is null) continue;
                        tsTime = token.TokenInfo.Timestamp;
                        tsTrust = CheckLocalTrust(tsa, token.AsSignedCms().Certificates, tsTime);
                        break;
                    }
                    catch (CryptographicException) { }
                }
                if (!tsTime.HasValue) tsFailed = true;
                break;
            }

            var (evalTime, evalSource) = ResolveVerificationTime(options, tsTime, signingTime);
            var validAtEvalTime = IsCertificateValidAt(certificate, evalTime);
            var effectiveEutl = options.EutlList ?? EutlTrustList.LoadFromDirectory();
            var qualified = QualifiedSignatureClassifier.Evaluate(certificate, cms.Certificates, effectiveEutl);
            var trusted = CheckLocalTrust(certificate, cms.Certificates, evalTime) || qualified.TrustedByEutl;
            var signer = certificate.GetNameInfo(X509NameType.SimpleName, false);
            var modeNote = options.Mode != SignatureVerificationTimeMode.CurrentTime
                ? $" · verificado em {evalTime:u} ({evalSource})"
                : "";
            var validitySuffix = validAtEvalTime ? "" : " · certificado fora da validade na data de verificação";
            var qualifiedSuffix = qualified.Level != QualifiedSignatureLevel.None ? $" · {qualified.BadgeLabel}" : "";
            var summary = $"Assinatura criptográfica VÁLIDA ({signer}) · {coverage} · {TrustLabel(trusted)}{modeNote}{validitySuffix}{qualifiedSuffix}.";
            if (tsTime.HasValue && tsTrust.HasValue)
                summary += $" Carimbo do tempo válido de {tsTime.Value:u} · {TrustLabel(tsTrust.Value)}.";
            else if (tsAttrPresent && tsFailed)
                summary += " O carimbo do tempo anexado não pôde ser validado.";

            return new PdfSignatureVerificationResult(field, signer, certificate.SerialNumber, reason, certificate.NotAfter, true, true, summary)
            {
                CoversCurrentRevision = current,
                TrustedByWindows = trusted,
                Timestamp = tsTime,
                TimestampTrustedByWindows = tsTrust,
                SigningTime = signingTime,
                EffectiveVerificationTime = evalTime,
                VerificationTimeSource = evalSource,
                CertificateValidAtVerificationTime = validAtEvalTime,
                Certificate = SigningCertificateDetails.Read(certificate),
                QualifiedAssessment = qualified,
                RevisionLength = length,
                RevisionSha256 = Convert.ToHexString(SHA256.HashData(bytes.AsSpan(0, length))),
                CmsSha1Hex = Convert.ToHexString(SHA1.HashData(der.Span)),
                EmbeddedCertificates = cms.Certificates
            };
        }
        catch (Exception ex) when (ex is CryptographicException or AsnContentException or FormatException)
        { return Invalid("Assinatura INVÁLIDA ou conteúdo assinado alterado."); }
    }

    public static void CopySignedRevision(string source, PdfSignatureVerificationResult signature, string destination, CancellationToken token)
    {
        if (!signature.IsValid || signature.RevisionSha256 is null || signature.RevisionLength <= 0)
            throw new InvalidDataException("A integridade desta revisão não foi confirmada.");
        using var input = File.OpenRead(source);
        var output = Path.GetFullPath(destination);
        var temp = Path.Combine(Path.GetDirectoryName(output)!, $"{Guid.NewGuid():N}.tmp");
        try
        {
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] buffer = new byte[81920];
                for (int remaining = signature.RevisionLength; remaining > 0;)
                {
                    token.ThrowIfCancellationRequested();
                    var n = input.Read(buffer, 0, Math.Min(remaining, buffer.Length));
                    if (n == 0) throw new EndOfStreamException("A revisão assinada está incompleta.");
                    stream.Write(buffer, 0, n);
                    digest.AppendData(buffer, 0, n);
                    remaining -= n;
                }
            }
            if (Convert.ToHexString(digest.GetHashAndReset()) != signature.RevisionSha256)
                throw new InvalidDataException("O arquivo mudou desde a verificação da assinatura.");
            File.Move(temp, output);
        }
        finally { File.Delete(temp); }
    }

    private static bool CheckLocalTrust(X509Certificate2 certificate, X509Certificate2Collection extra, DateTimeOffset? at = null)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.RevocationMode = X509RevocationMode.Offline;
        if (at.HasValue) chain.ChainPolicy.VerificationTime = at.Value.LocalDateTime;
        chain.ChainPolicy.ExtraStore.AddRange(extra);
        return chain.Build(certificate);
    }

    private static string TrustLabel(bool trusted) => trusted ? "certificado confiável no Windows" : "confiança do certificado não confirmada offline";

    private static byte[] SignedContent(byte[] bytes, int firstLength, int next, int lastLength)
    {
        var content = new byte[checked(firstLength + lastLength)];
        Buffer.BlockCopy(bytes, 0, content, 0, firstLength);
        Buffer.BlockCopy(bytes, next, content, firstLength, lastLength);
        return content;
    }

    private static byte[] SignContent(
        X509Certificate2 certificate,
        byte[] content,
        string digestOid,
        bool usePades,
        HashAlgorithmName digestAlgorithm,
        TimestampTokenProvider? timestampProvider)
    {
        var attributes = new AsnWriter(AsnEncodingRules.DER);
        // RFC 5035 SigningCertificateV2 > certs > ESSCertIDv2. SHA-256 is the default.
        using (attributes.PushSequence())
        using (attributes.PushSequence())
        using (attributes.PushSequence())
            attributes.WriteOctetString(SHA256.HashData(certificate.RawData));
        var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, certificate)
        {
            DigestAlgorithm = new Oid(digestOid), IncludeOption = X509IncludeOption.EndCertOnly
        };
        if (usePades) signer.SignedAttributes.Add(new AsnEncodedData(new Oid("1.2.840.113549.1.9.16.2.47"), attributes.Encode()));
        else signer.SignedAttributes.Add(new Pkcs9SigningTime(DateTime.UtcNow));
        var cms = new SignedCms(new ContentInfo(content), detached: true);
        cms.ComputeSignature(signer, silent: false);
        if (timestampProvider is not null)
        {
            var signatureBytes = cms.SignerInfos[0].GetSignature();
            var tokenDer = timestampProvider(signatureBytes, digestAlgorithm);
            if (tokenDer is not { Length: > 0 } ||
                !Rfc3161TimestampToken.TryDecode(tokenDer, out var parsed, out var read) ||
                read != tokenDer.Length ||
                !parsed.VerifySignatureForData(signatureBytes, out _))
            {
                throw new CryptographicException("O carimbo do tempo RFC 3161 retornado é inválido para esta assinatura.");
            }
            cms.SignerInfos[0].AddUnsignedAttribute(new AsnEncodedData(new Oid("1.2.840.113549.1.9.16.2.14"), tokenDer));
        }
        return cms.Encode();
    }

    private static string AppendRefToArrayEntry(PdfTextObjectReader reader, string dict, string key, string newRef)
    {
        var at = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (at < 0)
        {
            return PdfDictionaryText.InsertEntry(dict, PdfDictionaryText.EndOfDictionary(dict, 0), key, $"[{newRef}]");
        }

        var vs = PdfDictionaryText.SkipWhitespace(dict, at);
        var ve = PdfDictionaryText.SkipValue(dict, vs);
        var existing = dict[vs..ve].Trim();

        string merged;
        if (existing.StartsWith('['))
        {
            merged = existing[..existing.LastIndexOf(']')].TrimEnd() + " " + newRef + "]";
        }
        else
        {
            var rf = PdfDictionaryText.ReadReference(dict, vs).objNum;
            var body = rf > 0 ? reader.ObjectBodyOf(rf) : null;
            var lb = body?.IndexOf('[') ?? -1;
            var rb = body?.LastIndexOf(']') ?? -1;
            merged = lb >= 0 && rb > lb
                ? "[" + body![(lb + 1)..rb].Trim() + " " + newRef + "]"
                : "[" + newRef + "]";
        }

        return dict[..vs] + merged + dict[ve..];
    }

    private static int FieldOwner(PdfFormField field) => field.ParentFieldObjectNumber > 0 ? field.ParentFieldObjectNumber : field.WidgetObjectNumber;

    private static IReadOnlyList<PdfFormField> FindUnsignedField(PdfTextObjectReader reader, string name, int pageIndex)
    {
        var widgets = AcroFormEngine.ReadFields(reader).Where(f => f.Name == name && f.Kind == PdfFormFieldKind.SignatureField).ToList();
        if (widgets.All(f => f.PageIndex != pageIndex) || widgets.Select(FieldOwner).Distinct().Count() != 1)
            throw new InvalidOperationException("O campo de assinatura não está disponível na página selecionada.");
        if (widgets.Any(f => f.IsReadOnly)) throw new InvalidOperationException("O campo de assinatura é somente leitura.");
        var rule = widgets[0].SignatureLock;
        if (widgets.Any(f => f.UnsupportedSignatureLock || (rule is null ? f.SignatureLock is not null : !rule.Matches(f.SignatureLock))))
            throw new NotSupportedException("Não foi possível aplicar a política de bloqueio deste campo de assinatura.");
        var visited = new HashSet<int>();
        foreach (var widget in widgets)
        {
            int number = widget.WidgetObjectNumber;
            while (number > 0 && visited.Add(number))
            {
                var dictionary = reader.DictionaryOf(number) ?? throw new InvalidDataException("Dicionário do campo de assinatura ausente.");
                var valueAt = PdfDictionaryText.FindTopLevelKey(dictionary, "V");
                if (valueAt >= 0)
                {
                    int start = PdfDictionaryText.SkipWhitespace(dictionary, valueAt);
                    if (dictionary[start..PdfDictionaryText.SkipValue(dictionary, start)] != "null")
                        throw new InvalidOperationException("Este campo já contém uma assinatura.");
                }
                var parent = PdfDictionaryText.FindTopLevelKey(dictionary, "Parent");
                number = parent < 0 ? 0 : PdfDictionaryText.ReadReference(dictionary, PdfDictionaryText.SkipWhitespace(dictionary, parent)).objNum;
            }
        }
        return widgets;
    }

    private static string AppendAcroFormFieldAndSigFlag(PdfTextObjectReader reader, string catalogDict, string? widgetRef)
    {
        var afAt = PdfDictionaryText.FindTopLevelKey(catalogDict, "AcroForm");
        var acroDict = "<< >>";
        var replaceSpan = (-1, -1);

        if (afAt >= 0)
        {
            var vs = PdfDictionaryText.SkipWhitespace(catalogDict, afAt);
            var ve = PdfDictionaryText.SkipValue(catalogDict, vs);
            if (PdfDictionaryText.IsDirectDictionary(catalogDict, vs))
            {
                acroDict = PdfDictionaryText.ReadBalancedDictionary(catalogDict, vs) ?? "<< >>";
                replaceSpan = (vs, ve);
            }
            else
            {
                var rf = PdfDictionaryText.ReadReference(catalogDict, vs).objNum;
                if (rf > 0)
                {
                    acroDict = reader.DictionaryOf(rf) ?? "<< >>";
                }
                replaceSpan = (vs, ve);
            }
        }

        if (widgetRef is not null) acroDict = AppendRefToArrayEntry(reader, acroDict, "Fields", widgetRef);
        var sfAt = PdfDictionaryText.FindTopLevelKey(acroDict, "SigFlags");
        if (sfAt < 0)
        {
            acroDict = PdfDictionaryText.InsertEntry(acroDict, PdfDictionaryText.EndOfDictionary(acroDict, 0), "SigFlags", "3");
        }
        else
        {
            var sfs = PdfDictionaryText.SkipWhitespace(acroDict, sfAt);
            var sfe = PdfDictionaryText.SkipValue(acroDict, sfs);
            acroDict = acroDict[..sfs] + "3" + acroDict[sfe..];
        }

        return replaceSpan.Item1 >= 0
            ? catalogDict[..replaceSpan.Item1] + acroDict + catalogDict[replaceSpan.Item2..]
            : PdfDictionaryText.InsertEntry(catalogDict, PdfDictionaryText.EndOfDictionary(catalogDict, 0), "AcroForm", acroDict);
    }

    private static byte[] BuildStreamObjBytes(int objNum, string dict, byte[] data)
    {
        var head = Encoding.ASCII.GetBytes($"{objNum} 0 obj\n{dict}\nstream\n");
        var foot = Encoding.ASCII.GetBytes("\nendstream\nendobj\n");
        var all = new byte[head.Length + data.Length + foot.Length];
        Array.Copy(head, 0, all, 0, head.Length);
        Array.Copy(data, 0, all, head.Length, data.Length);
        Array.Copy(foot, 0, all, head.Length + data.Length, foot.Length);
        return all;
    }

    private static string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}
