using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml;
using System.Xml.Linq;

namespace PDFStudio.Core.Signatures;

public sealed record EutlTrustService(
    string CountryCode,
    string TspName,
    string ServiceName,
    string ServiceTypeIdentifier,
    string ServiceStatus,
    X509Certificate2 Certificate)
{
    public bool IsQualifiedCa =>
        ServiceTypeIdentifier.EndsWith("/CA/QC", StringComparison.OrdinalIgnoreCase);

    public bool IsGranted =>
        ServiceStatus.EndsWith("/granted", StringComparison.OrdinalIgnoreCase) ||
        ServiceStatus.EndsWith("/recognisedatnationallevel", StringComparison.OrdinalIgnoreCase);
}

public enum QualifiedSignatureLevel
{
    None = 0,
    AdES = 1,
    QES = 2,
    QSeal = 3
}

public sealed record QualifiedSignatureAssessment(
    QualifiedSignatureLevel Level,
    string BadgeLabel,
    bool HasQcCompliance,
    bool HasQcSscd,
    string? QcTypeOid,
    bool TrustedByEutl,
    string? EutlProviderName,
    string? EutlCountry);

/// <summary>
/// Parser offline de Listas de Confiança da União Europeia (ETSI TS 119 612 XML) e verificador de cadeia personalizada.
/// </summary>
public sealed class EutlTrustList
{
    public const string EnvironmentVariableName = "PDFSTUDIO_EUTL_DIR";

    public static string DefaultDirectory => Path.Combine(AppPaths.LocalAppDataRoot, "eutl");

    public IReadOnlyList<EutlTrustService> Services { get; }

    public EutlTrustList(IReadOnlyList<EutlTrustService> services)
    {
        ArgumentNullException.ThrowIfNull(services);
        Services = services;
    }

    public static EutlTrustList Empty { get; } = new([]);

    public static EutlTrustList LoadFromDirectory(string? directory = null)
    {
        var dir = !string.IsNullOrWhiteSpace(directory)
            ? directory
            : Environment.GetEnvironmentVariable(EnvironmentVariableName);

        if (string.IsNullOrWhiteSpace(dir))
            dir = DefaultDirectory;

        if (!Directory.Exists(dir))
            return Empty;

        var services = new List<EutlTrustService>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.xml", SearchOption.TopDirectoryOnly))
        {
            var xml = File.ReadAllText(file);
            var parsed = ParseXml(xml);
            services.AddRange(parsed.Services);
        }

        return services.Count == 0 ? Empty : new EutlTrustList(services);
    }

    public static EutlTrustList ParseXml(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return Empty;

        using var reader = XmlReader.Create(
            new StringReader(xml),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var doc = XDocument.Load(reader);
        var root = doc.Root;
        if (root is null) return Empty;

        var country = DescendantsByLocalName(root, "SchemeTerritory").FirstOrDefault()?.Value.Trim() ?? "";
        var services = new List<EutlTrustService>();

        foreach (var tsp in DescendantsByLocalName(root, "TrustServiceProvider"))
        {
            var tspName = DescendantsByLocalName(tsp, "TSPName")
                .SelectMany(el => DescendantsByLocalName(el, "Name"))
                .FirstOrDefault()?.Value.Trim()
                ?? "Provedor EUTL";

            foreach (var service in DescendantsByLocalName(tsp, "TSPService"))
            {
                var info = DescendantsByLocalName(service, "ServiceInformation").FirstOrDefault();
                if (info is null) continue;

                var typeId = DescendantsByLocalName(info, "ServiceTypeIdentifier").FirstOrDefault()?.Value.Trim() ?? "";
                var serviceName = DescendantsByLocalName(info, "ServiceName")
                    .SelectMany(el => DescendantsByLocalName(el, "Name"))
                    .FirstOrDefault()?.Value.Trim()
                    ?? tspName;
                var status = DescendantsByLocalName(info, "ServiceStatus").FirstOrDefault()?.Value.Trim() ?? "";

                foreach (var certEl in DescendantsByLocalName(info, "X509Certificate"))
                {
                    var b64 = certEl.Value.Trim();
                    if (string.IsNullOrWhiteSpace(b64)) continue;
                    try
                    {
                        var raw = Convert.FromBase64String(b64);
                        var cert = X509CertificateLoader.LoadCertificate(raw);
                        services.Add(new EutlTrustService(country, tspName, serviceName, typeId, status, cert));
                    }
                    catch (Exception ex) when (ex is FormatException or CryptographicException)
                    {
                    }
                }
            }
        }

        return new EutlTrustList(services);
    }

    public EutlTrustService? FindMatchingQualifiedCa(
        X509Certificate2 signerCertificate,
        X509Certificate2Collection? chainCertificates = null)
    {
        ArgumentNullException.ThrowIfNull(signerCertificate);

        var qualifiedCas = Services.Where(s => s.IsQualifiedCa && s.IsGranted).ToArray();
        if (qualifiedCas.Length == 0)
            return null;

        // Verifica primeiramente emissão direta ou cadeia completa via CustomRootTrust offline
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.IgnoreCertificateAuthorityRevocationUnknown
                                            | X509VerificationFlags.IgnoreEndRevocationUnknown
                                            | X509VerificationFlags.IgnoreNotTimeValid;

        foreach (var ca in qualifiedCas)
            chain.ChainPolicy.CustomTrustStore.Add(ca.Certificate);

        if (chainCertificates is not null)
        {
            foreach (var extra in chainCertificates)
                chain.ChainPolicy.ExtraStore.Add(extra);
        }

        if (!chain.Build(signerCertificate))
            return null;

        foreach (var element in chain.ChainElements)
        {
            var matched = qualifiedCas.FirstOrDefault(ca =>
                string.Equals(ca.Certificate.Thumbprint, element.Certificate.Thumbprint, StringComparison.OrdinalIgnoreCase));
            if (matched is not null)
                return matched;
        }

        return null;
    }

    private static IEnumerable<XElement> DescendantsByLocalName(XElement container, string localName) =>
        container.Descendants().Where(el => string.Equals(el.Name.LocalName, localName, StringComparison.Ordinal));
}

/// <summary>
/// Analisa declarações RFC 3739 / ETSI EN 319 412-5 QCStatements e identifica rótulos QES, QSeal e AdES.
/// </summary>
public static class QualifiedSignatureClassifier
{
    public const string QcStatementsOid = "1.3.6.1.5.5.7.1.3";
    public const string QcComplianceOid = "0.4.0.1862.1.1";
    public const string QcSscdOid = "0.4.0.1862.1.4";
    public const string QcTypeOid = "0.4.0.1862.1.6";
    public const string QcTypeEsignOid = "0.4.0.1862.1.6.1";
    public const string QcTypeEsealOid = "0.4.0.1862.1.6.2";

    public static QualifiedSignatureAssessment Evaluate(
        X509Certificate2 signerCertificate,
        X509Certificate2Collection? chainCertificates = null,
        EutlTrustList? eutlList = null)
    {
        ArgumentNullException.ThrowIfNull(signerCertificate);

        bool hasQcCompliance = false;
        bool hasQcSscd = false;
        string? qcTypeOid = null;

        foreach (var ext in signerCertificate.Extensions)
        {
            if (!string.Equals(ext.Oid?.Value, QcStatementsOid, StringComparison.Ordinal))
                continue;

            ParseQcStatements(ext.RawData, ref hasQcCompliance, ref hasQcSscd, ref qcTypeOid);
        }

        var matchedCa = eutlList?.FindMatchingQualifiedCa(signerCertificate, chainCertificates);
        bool eutlTrusted = matchedCa is not null;

        bool isSeal = string.Equals(qcTypeOid, QcTypeEsealOid, StringComparison.Ordinal);
        bool qualifiedStructure = hasQcCompliance && (hasQcSscd || isSeal || !string.IsNullOrEmpty(qcTypeOid));

        if (eutlTrusted && qualifiedStructure)
        {
            var level = isSeal ? QualifiedSignatureLevel.QSeal : QualifiedSignatureLevel.QES;
            var label = isSeal
                ? $"QSeal · Selo Eletrônico Qualificado ({matchedCa!.CountryCode} · {matchedCa.TspName})"
                : $"QES · Assinatura Eletrônica Qualificada ({matchedCa!.CountryCode} · {matchedCa.TspName})";
            return new QualifiedSignatureAssessment(
                level,
                label,
                hasQcCompliance,
                hasQcSscd,
                qcTypeOid,
                true,
                matchedCa.TspName,
                matchedCa.CountryCode);
        }

        if (eutlTrusted || hasQcCompliance)
        {
            var reason = eutlTrusted
                ? $"AdES · Provedor EUTL ({matchedCa!.CountryCode} · {matchedCa.TspName})"
                : "AdES · Certificado com declaração QC (fora da EUTL local)";
            return new QualifiedSignatureAssessment(
                QualifiedSignatureLevel.AdES,
                reason,
                hasQcCompliance,
                hasQcSscd,
                qcTypeOid,
                eutlTrusted,
                matchedCa?.TspName,
                matchedCa?.CountryCode);
        }

        return new QualifiedSignatureAssessment(
            QualifiedSignatureLevel.None,
            "",
            false,
            false,
            null,
            false,
            null,
            null);
    }

    public static X509Extension BuildQcStatementsExtension(
        bool isSeal = false,
        bool includeSscd = true,
        bool critical = false)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            using (writer.PushSequence())
                writer.WriteObjectIdentifier(QcComplianceOid);

            if (includeSscd)
            {
                using (writer.PushSequence())
                    writer.WriteObjectIdentifier(QcSscdOid);
            }

            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier(QcTypeOid);
                using (writer.PushSequence())
                    writer.WriteObjectIdentifier(isSeal ? QcTypeEsealOid : QcTypeEsignOid);
            }
        }

        return new X509Extension(QcStatementsOid, writer.Encode(), critical);
    }

    private static void ParseQcStatements(
        byte[] rawData,
        ref bool hasQcCompliance,
        ref bool hasQcSscd,
        ref string? qcTypeOid)
    {
        try
        {
            var outer = new AsnReader(rawData, AsnEncodingRules.DER);
            var list = outer.ReadSequence();
            while (list.HasData)
            {
                var stmt = list.ReadSequence();
                var oid = stmt.ReadObjectIdentifier();
                if (oid == QcComplianceOid)
                {
                    hasQcCompliance = true;
                }
                else if (oid == QcSscdOid)
                {
                    hasQcSscd = true;
                }
                else if (oid == QcTypeOid && stmt.HasData)
                {
                    var typesSeq = stmt.ReadSequence();
                    if (typesSeq.HasData)
                        qcTypeOid = typesSeq.ReadObjectIdentifier();
                }
            }
        }
        catch (AsnContentException)
        {
        }
    }
}
