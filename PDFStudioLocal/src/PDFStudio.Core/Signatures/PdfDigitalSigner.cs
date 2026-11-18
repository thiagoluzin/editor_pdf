using System.Formats.Asn1;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using PDFStudio.Core.Annotations;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Forms;
using PDFStudio.Core.Split;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Signatures;

public sealed record CertificateSummary(
    string SubjectName,
    string SerialNumber,
    DateTimeOffset NotAfter,
    bool HasPrivateKey,
    string? Thumbprint);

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
}

/// <summary>
/// Assinatura Digital PAdES/PKCS#7 offline (.pfx A1 e Windows Store A1/A3) e verificador criptográfico local (Fase 6).
/// </summary>
public static partial class PdfDigitalSigner
{
    private const int ContentsHexLength = 8192 * 2; // 8 KB DER em hexadecimal
    private const string ByteRangePlaceholder = "[0 0000000000 0000000000 0000000000]";

    [GeneratedRegex(@"/ByteRange\s*\[\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s*\]", RegexOptions.Compiled)]
    private static partial Regex ByteRangeRegex();

    /// <summary>Cria um certificado autoassinado em arquivo PKCS#12 (<c>.pfx</c>) para testes ou uso local interno.</summary>
    public static void CreateSelfSignedPfx(string commonName, string password, string outputPfxPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commonName);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPfxPath);

        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest(
            $"CN={commonName}",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, false));

        var now = DateTimeOffset.UtcNow;
        using var cert = req.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(2));
        var pfxBytes = cert.Export(X509ContentType.Pfx, password);
        var dir = Path.GetDirectoryName(outputPfxPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        File.WriteAllBytes(outputPfxPath, pfxBytes);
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
        ModelBounds? visualBox = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(certificate);
        if (!certificate.HasPrivateKey)
        {
            throw new InvalidOperationException("O certificado escolhido não possui chave privada para assinar.");
        }

        var sourceBytes = File.ReadAllBytes(sourcePath);
        var text = Encoding.Latin1.GetString(sourceBytes);
        var reader = new PdfTextObjectReader(text);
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

        var maxObj = PdfAEngine.FindMaxObjectNumber(text, rootObjNum);
        var sigObjNum = maxObj + 1;
        var widgetObjNum = maxObj + 2;
        var apObjNum = maxObj + 3;

        var box = visualBox ?? new ModelBounds(40, 40, 220, 48);
        var signerName = certificate.GetNameInfo(X509NameType.SimpleName, false);
        var signDate = DateTimeOffset.UtcNow;

        // 1. Fluxo visual do carimbo de assinatura digital
        var apSb = new StringBuilder();
        apSb.Append("q\n0.95 0.98 1 rg 0.08 0.30 0.68 RG 1.4 w\n");
        apSb.Append("0 0 ").Append(N(box.Width)).Append(' ').Append(N(box.Height)).Append(" re B\n");
        apSb.Append("0.08 0.22 0.52 rg BT /Helv 8.5 Tf 1 0 0 1 6 ").Append(N(box.Height - 13)).Append(" Tm ");
        apSb.Append("(Assinado digitalmente por: ").Append(PdfAnnotationEngine.EscapePdfString(signerName)).Append(") Tj ET\n");
        apSb.Append("0.25 0.25 0.30 rg BT /Helv 7.5 Tf 1 0 0 1 6 ").Append(N(box.Height - 25)).Append(" Tm ");
        apSb.Append("(Motivo: ").Append(PdfAnnotationEngine.EscapePdfString(reason)).Append(") Tj ET\n");
        apSb.Append("0.35 0.35 0.40 rg BT /Helv 7 Tf 1 0 0 1 6 ").Append(N(box.Height - 36)).Append(" Tm ");
        apSb.Append("(Data UTC: ").Append(signDate.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)).Append(") Tj ET\nQ\n");
        var apBytes = Encoding.Latin1.GetBytes(apSb.ToString());
        var apDict = string.Create(
            CultureInfo.InvariantCulture,
            $"<< /Type /XObject /Subtype /Form /BBox [0 0 {N(box.Width)} {N(box.Height)}] /Resources << /Font << /Helv << /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >> >> >> /Length {apBytes.Length} >>");

        // 2. Dicionário /Sig com marcador fixo para ByteRange e Contents hexadecimal
        var contentsPlaceholder = new string('0', ContentsHexLength);
        var sigDict = string.Create(
            CultureInfo.InvariantCulture,
            $"<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /adbe.pkcs7.detached /ByteRange {ByteRangePlaceholder} /Contents <{contentsPlaceholder}> /Name ({PdfAnnotationEngine.EscapePdfString(signerName)}) /Reason ({PdfAnnotationEngine.EscapePdfString(reason)}) /Location ({PdfAnnotationEngine.EscapePdfString(location)}) /M (D:{signDate:yyyyMMddHHmmss}+00'00') >>");

        // 3. Widget /FT /Sig ligado à página e ao /AcroForm
        var widgetName = $"Assinatura_{sigObjNum}";
        var widgetDict = string.Create(
            CultureInfo.InvariantCulture,
            $"<< /Type /Annot /Subtype /Widget /FT /Sig /T ({widgetName}) /Rect [{N(box.Left)} {N(box.Bottom)} {N(box.Right)} {N(box.Top)}] /P {pageObjNum} 0 R /V {sigObjNum} 0 R /F 132 /AP << /N {apObjNum} 0 R >> >>");

        var updatedPage = AppendRefToArrayEntry(reader, pageDict, "Annots", $"{widgetObjNum} 0 R");
        var updatedCatalog = AppendAcroFormFieldAndSigFlag(reader, catalogDict, $"{widgetObjNum} 0 R");

        var tmpPreSign = outputPath + ".presign.tmp";
        var objects = new List<(int ObjNum, byte[] BodyBytes)>
        {
            (sigObjNum, Encoding.Latin1.GetBytes($"{sigObjNum} 0 obj\n{sigDict}\nendobj\n")),
            (widgetObjNum, Encoding.Latin1.GetBytes($"{widgetObjNum} 0 obj\n{widgetDict}\nendobj\n")),
            (apObjNum, BuildStreamObjBytes(apObjNum, apDict, apBytes)),
            (pageObjNum, Encoding.Latin1.GetBytes($"{pageObjNum} 0 obj\n{updatedPage}\nendobj\n")),
            (rootObjNum, Encoding.Latin1.GetBytes($"{rootObjNum} 0 obj\n{updatedCatalog}\nendobj\n")),
        };

        PdfAEngine.AppendIncrementalObjects(sourceBytes, tmpPreSign, objects, maxObj + 3, rootObjNum);

        // 4. Localiza os limites reais do <0000...> do último /Sig e grava /ByteRange + DER PKCS#7 real
        var pdfBytes = File.ReadAllBytes(tmpPreSign);
        try
        {
            File.Delete(tmpPreSign);
        }
        catch
        {
            // Melhor esforço
        }

        var pdfLatin1 = Encoding.Latin1.GetString(pdfBytes);
        var markerOffset = pdfLatin1.LastIndexOf($"<{contentsPlaceholder}>", StringComparison.Ordinal);
        if (markerOffset < 0)
        {
            throw new InvalidOperationException("Não foi possível localizar o marcador de conteúdo da assinatura.");
        }

        var ltOffset = markerOffset;
        var gtOffset = markerOffset + 1 + ContentsHexLength; // posição do '>'
        var secondRangeStart = gtOffset + 1;
        var secondRangeLen = pdfBytes.Length - secondRangeStart;

        var brIdx = pdfLatin1.LastIndexOf(ByteRangePlaceholder, ltOffset, StringComparison.Ordinal);
        if (brIdx < 0)
        {
            throw new InvalidOperationException("Não foi possível localizar o marcador /ByteRange.");
        }

        var actualByteRange = string.Create(
            CultureInfo.InvariantCulture,
            $"[0 {ltOffset} {secondRangeStart} {secondRangeLen}]").PadRight(ByteRangePlaceholder.Length, ' ');
        var brBytes = Encoding.ASCII.GetBytes(actualByteRange);
        Array.Copy(brBytes, 0, pdfBytes, brIdx, brBytes.Length);

        var digest = ComputeByteRangeSha256(pdfBytes, 0, ltOffset, secondRangeStart, secondRangeLen);
        var cmsDer = BuildDetachedCmsSignedData(certificate, digest);
        if (cmsDer.Length * 2 > ContentsHexLength)
        {
            throw new InvalidOperationException("Envelope PKCS#7 excede o buffer reservado para a assinatura.");
        }

        var hex = Convert.ToHexString(cmsDer).ToLowerInvariant();
        var hexBytes = Encoding.ASCII.GetBytes(hex);
        Array.Copy(hexBytes, 0, pdfBytes, ltOffset + 1, hexBytes.Length);

        var outTmp = outputPath + ".tmp";
        File.WriteAllBytes(outTmp, pdfBytes);
        File.Move(outTmp, outputPath, overwrite: true);
    }

    /// <summary>Verifica todas as assinaturas digitais (/Type /Sig) de um PDF offline usando SHA-256 + PKCS#7 DER.</summary>
    public static IReadOnlyList<PdfSignatureVerificationResult> VerifyPdfSignatures(string pdfPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        var bytes = File.ReadAllBytes(pdfPath);
        var latin1 = Encoding.Latin1.GetString(bytes);
        var results = new List<PdfSignatureVerificationResult>();

        var idx = 0;
        while ((idx = latin1.IndexOf("/Type /Sig", idx, StringComparison.Ordinal)) >= 0)
        {
            var dictStart = latin1.LastIndexOf("<<", idx, StringComparison.Ordinal);
            idx += "/Type /Sig".Length;
            if (dictStart < 0) continue;

            var sigDict = PdfDictionaryText.ReadBalancedDictionary(latin1, dictStart);
            if (sigDict is null) continue;

            var brMatch = ByteRangeRegex().Match(sigDict);
            if (!brMatch.Success) continue;

            var a = int.Parse(brMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            var b = int.Parse(brMatch.Groups[2].Value, CultureInfo.InvariantCulture);
            var c = int.Parse(brMatch.Groups[3].Value, CultureInfo.InvariantCulture);
            var d = int.Parse(brMatch.Groups[4].Value, CultureInfo.InvariantCulture);

            if (a < 0 || b < 0 || c < a + b || c + d > bytes.Length)
            {
                results.Add(new PdfSignatureVerificationResult(
                    "Sig", "Desconhecido", "-", ReadSimplePdfStr(sigDict, "Reason"),
                    null, false, false, "ByteRange inválido ou arquivo truncado."));
                continue;
            }

            var contentsAt = PdfDictionaryText.FindTopLevelKey(sigDict, "Contents");
            if (contentsAt < 0) continue;
            var hexStart = sigDict.IndexOf('<', contentsAt);
            var hexEnd = hexStart >= 0 ? sigDict.IndexOf('>', hexStart) : -1;
            if (hexStart < 0 || hexEnd <= hexStart) continue;

            var rawHex = sigDict[(hexStart + 1)..hexEnd].Trim();
            byte[] derBytes;
            try
            {
                derBytes = TrimTrailingDerPadding(Convert.FromHexString(rawHex));
            }
            catch
            {
                results.Add(new PdfSignatureVerificationResult(
                    "Sig", "Desconhecido", "-", ReadSimplePdfStr(sigDict, "Reason"),
                    null, false, false, "Conteúdo hexadecimal da assinatura corrompido."));
                continue;
            }

            var digest = ComputeByteRangeSha256(bytes, a, b, c, d);
            var verified = VerifyCmsDetachedSignature(derBytes, digest, out var signerName, out var serial, out var expiresAt);

            results.Add(new PdfSignatureVerificationResult(
                ReadSimplePdfStr(sigDict, "Name") ?? "Assinatura",
                signerName,
                serial,
                ReadSimplePdfStr(sigDict, "Reason"),
                expiresAt,
                ByteRangeDigestValid: verified,
                CryptographicSignatureValid: verified,
                verified ? $"Assinatura criptográfica VÁLIDA ({signerName})" : "Assinatura INVÁLIDA ou documento adulterado após assinar."));
        }

        return results;
    }

    private static byte[] ComputeByteRangeSha256(byte[] pdfBytes, int r1Start, int r1Len, int r2Start, int r2Len)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(pdfBytes, r1Start, r1Len);
        sha.AppendData(pdfBytes, r2Start, r2Len);
        return sha.GetHashAndReset();
    }

    private static byte[] BuildDetachedCmsSignedData(X509Certificate2 cert, byte[] sha256Digest)
    {
        byte[] sigBytes;
        string sigAlgOid;
        if (cert.GetRSAPrivateKey() is { } rsa)
        {
            sigBytes = rsa.SignHash(sha256Digest, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            sigAlgOid = "1.2.840.113549.1.1.11"; // sha256WithRSAEncryption
        }
        else if (cert.GetECDsaPrivateKey() is { } ecdsa)
        {
            sigBytes = ecdsa.SignHash(sha256Digest);
            sigAlgOid = "1.2.840.10045.4.3.2"; // ecdsa-with-SHA256
        }
        else
        {
            throw new NotSupportedException("Apenas certificados RSA e ECDSA são suportados na assinatura digital.");
        }

        const string oidSignedData = "1.2.840.113549.1.7.2";
        const string oidData = "1.2.840.113549.1.7.1";
        const string oidSha256 = "2.16.840.1.101.3.4.2.1";

        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence()) // ContentInfo
        {
            writer.WriteObjectIdentifier(oidSignedData);
            using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true))) // [0] EXPLICIT SignedData
            {
                using (writer.PushSequence()) // SignedData
                {
                    writer.WriteInteger(1); // version

                    using (writer.PushSetOf()) // digestAlgorithms
                    {
                        using (writer.PushSequence())
                        {
                            writer.WriteObjectIdentifier(oidSha256);
                            writer.WriteNull();
                        }
                    }

                    using (writer.PushSequence()) // encapContentInfo (detached)
                    {
                        writer.WriteObjectIdentifier(oidData);
                    }

                    using (writer.PushSetOf(new Asn1Tag(TagClass.ContextSpecific, 0, true))) // [0] IMPLICIT certificates
                    {
                        writer.WriteEncodedValue(cert.RawData);
                    }

                    using (writer.PushSetOf()) // signerInfos
                    {
                        using (writer.PushSequence()) // SignerInfo
                        {
                            writer.WriteInteger(1);
                            using (writer.PushSequence()) // IssuerAndSerialNumber
                            {
                                writer.WriteEncodedValue(cert.IssuerName.RawData);
                                var serialBigEndian = cert.SerialNumberBytes.ToArray();
                                writer.WriteInteger(new BigInteger(serialBigEndian, isUnsigned: true, isBigEndian: true));
                            }

                            using (writer.PushSequence()) // digestAlgorithm
                            {
                                writer.WriteObjectIdentifier(oidSha256);
                                writer.WriteNull();
                            }

                            using (writer.PushSequence()) // signatureAlgorithm
                            {
                                writer.WriteObjectIdentifier(sigAlgOid);
                                if (sigAlgOid == "1.2.840.113549.1.1.11")
                                {
                                    writer.WriteNull();
                                }
                            }

                            writer.WriteOctetString(sigBytes);
                        }
                    }
                }
            }
        }

        return writer.Encode();
    }

    private static bool VerifyCmsDetachedSignature(
        byte[] cmsDer,
        byte[] computedSha256Digest,
        out string signerName,
        out string serialNumber,
        out DateTimeOffset? expiresAt)
    {
        signerName = "Desconhecido";
        serialNumber = "-";
        expiresAt = null;

        try
        {
            var reader = new AsnReader(cmsDer, AsnEncodingRules.DER);
            var contentInfo = reader.ReadSequence();
            _ = contentInfo.ReadObjectIdentifier(); // signedData OID
            var explicitTag = contentInfo.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true));
            var signedData = explicitTag.ReadSequence();
            _ = signedData.ReadInteger(); // version
            _ = signedData.ReadSetOf();   // digestAlgorithms
            _ = signedData.ReadSequence(); // encapContentInfo

            var certsSet = signedData.ReadSetOf(new Asn1Tag(TagClass.ContextSpecific, 0, true));
            var certDer = certsSet.ReadEncodedValue().ToArray();
            using var cert = X509CertificateLoader.LoadCertificate(certDer);
            signerName = cert.GetNameInfo(X509NameType.SimpleName, false);
            serialNumber = cert.SerialNumber;
            expiresAt = new DateTimeOffset(cert.NotAfter.ToUniversalTime(), TimeSpan.Zero);

            var signerInfos = signedData.ReadSetOf();
            var signerInfo = signerInfos.ReadSequence();
            _ = signerInfo.ReadInteger(); // version
            _ = signerInfo.ReadSequence(); // sid
            _ = signerInfo.ReadSequence(); // digestAlg
            _ = signerInfo.ReadSequence(); // sigAlg
            var sigBytes = signerInfo.ReadOctetString();

            if (cert.GetRSAPublicKey() is { } rsa)
            {
                return rsa.VerifyHash(computedSha256Digest, sigBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            }
            if (cert.GetECDsaPublicKey() is { } ecdsa)
            {
                return ecdsa.VerifyHash(computedSha256Digest, sigBytes);
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    private static byte[] TrimTrailingDerPadding(byte[] raw)
    {
        if (raw.Length < 4 || raw[0] != 0x30)
        {
            return raw;
        }

        // Lê comprimento exato da SEQUENCE raiz ASN.1 DER
        var lenByte = raw[1];
        int totalLen;
        if ((lenByte & 0x80) == 0)
        {
            totalLen = 2 + lenByte;
        }
        else
        {
            var octets = lenByte & 0x7F;
            if (octets is <= 0 or > 4 || 2 + octets >= raw.Length) return raw;
            var bodyLen = 0;
            for (var i = 0; i < octets; i++)
            {
                bodyLen = (bodyLen << 8) | raw[2 + i];
            }
            totalLen = 2 + octets + bodyLen;
        }

        return totalLen > 0 && totalLen <= raw.Length ? raw[..totalLen] : raw;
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

    private static string AppendAcroFormFieldAndSigFlag(PdfTextObjectReader reader, string catalogDict, string widgetRef)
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

        acroDict = AppendRefToArrayEntry(reader, acroDict, "Fields", widgetRef);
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

    private static string? ReadSimplePdfStr(string dict, string key)
    {
        var at = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (at < 0) return null;
        var vs = PdfDictionaryText.SkipWhitespace(dict, at);
        if (vs >= dict.Length || dict[vs] != '(') return null;
        var ve = PdfDictionaryText.SkipValue(dict, vs);
        return ve - vs >= 2 ? dict[(vs + 1)..(ve - 1)] : string.Empty;
    }

    private static string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}
