using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Signatures;

public sealed record Pkcs11SlotInfo(
    int SlotId,
    string Label,
    string Manufacturer,
    string SerialNumber,
    bool TokenPresent,
    string ModulePath);

public sealed record Pkcs11SigningIdentity(
    string KeyLabel,
    X509Certificate2 Certificate,
    Func<byte[], HashAlgorithmName, byte[]> SignData);

public interface IPkcs11TokenProvider
{
    string ProviderName { get; }
    IReadOnlyList<Pkcs11SlotInfo> EnumerateSlots();
    IReadOnlyList<Pkcs11SigningIdentity> ListIdentities(int slotId, string? pin = null);
}

public static class Pkcs11ModuleLocator
{
    private static readonly string[] DefaultCandidatePaths =
    [
        @"C:\Windows\System32\eps2003csp11.dll",
        @"C:\Windows\System32\aetpkss1.dll",
        @"C:\Windows\System32\gclib.dll",
        @"C:\Windows\System32\Watchdata\Watchdata Brazil CSP v1.0\WDPKCS.dll",
        @"C:\Program Files\OpenSC Project\OpenSC\pkcs11\opensc-pkcs11.dll"
    ];

    public static IReadOnlyList<string> DiscoverAvailableModules(IEnumerable<string>? additionalPaths = null)
    {
        var candidates = new List<string>(DefaultCandidatePaths);
        var env = Environment.GetEnvironmentVariable("PDFSTUDIO_PKCS11_MODULES");
        if (!string.IsNullOrWhiteSpace(env))
            candidates.AddRange(env.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (additionalPaths is not null)
            candidates.AddRange(additionalPaths);

        return candidates
            .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}

/// <summary>
/// Provedor de smart cards e tokens criptográficos acessados pelo repositório Windows My (CNG/PKCS#11 minidriver).
/// </summary>
public sealed class WindowsSmartCardTokenProvider : IPkcs11TokenProvider
{
    public string ProviderName => "Windows Smart Card / PKCS#11 Minidriver";

    public IReadOnlyList<Pkcs11SlotInfo> EnumerateSlots()
    {
        var slots = new List<Pkcs11SlotInfo>();
        foreach (string module in Pkcs11ModuleLocator.DiscoverAvailableModules())
            slots.Add(new Pkcs11SlotInfo(slots.Count, Path.GetFileNameWithoutExtension(module), "PKCS#11 Native", "-", TokenPresent: true, module));

        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly);
        int smartCertCount = store.Certificates.Count(c => c.HasPrivateKey);
        if (smartCertCount > 0)
            slots.Add(new Pkcs11SlotInfo(slots.Count, $"Windows MY Store ({smartCertCount})", "Microsoft CNG", "LOCAL", TokenPresent: true, "ncrypt.dll"));
        return slots;
    }

    public IReadOnlyList<Pkcs11SigningIdentity> ListIdentities(int slotId, string? pin = null)
    {
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly);
        var identities = new List<Pkcs11SigningIdentity>();
        foreach (var cert in store.Certificates)
        {
            if (!cert.HasPrivateKey) continue;
            string subject = cert.GetNameInfo(X509NameType.SimpleName, false);
            var copy = X509CertificateLoader.LoadCertificate(cert.RawData);
            identities.Add(new Pkcs11SigningIdentity(
                subject,
                copy,
                (data, hashAlg) =>
                {
                    using var store2 = new X509Store(StoreName.My, StoreLocation.CurrentUser);
                    store2.Open(OpenFlags.ReadOnly);
                    var live = store2.Certificates.Find(X509FindType.FindByThumbprint, cert.Thumbprint, false)[0];
                    using var rsa = live.GetRSAPrivateKey()
                        ?? throw new InvalidOperationException("Chave RSA indisponível no token.");
                    return rsa.SignData(data, hashAlg, RSASignaturePadding.Pkcs1);
                }));
        }
        return identities;
    }
}

/// <summary>
/// Assinatura PDF PAdES/CMS via retorno externo de hardware/token PKCS#11 sem exportar a chave privada.
/// </summary>
public static class Pkcs11PdfSigner
{
    private static readonly Asn1Tag ImplicitContext0 = new(TagClass.ContextSpecific, 0, isConstructed: true);

    public static void SignPdfWithToken(
        string sourcePath,
        string outputPath,
        Pkcs11SigningIdentity identity,
        string reason = "Assinado com token PKCS#11",
        string location = "Brasil",
        int pageIndex = 0,
        ModelBounds? visualBox = null,
        HashAlgorithmName? digest = null,
        bool usePades = true,
        TimestampTokenProvider? timestampProvider = null)
    {
        ArgumentNullException.ThrowIfNull(identity);
        var digestAlg = digest ?? HashAlgorithmName.SHA256;

        PdfDigitalSigner.SignPdfWithExternalCms(
            sourcePath,
            outputPath,
            identity.Certificate,
            (signedContent, alg) => BuildExternalCmsSignedData(identity.Certificate, signedContent, identity.SignData, alg),
            reason,
            location,
            pageIndex,
            visualBox,
            digestAlg,
            usePades,
            timestampProvider: timestampProvider);
    }

    public static byte[] BuildExternalCmsSignedData(
        X509Certificate2 certificate,
        byte[] signedContent,
        Func<byte[], HashAlgorithmName, byte[]> signData,
        HashAlgorithmName digestAlgorithm)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(signedContent);
        ArgumentNullException.ThrowIfNull(signData);

        (string digestOid, byte[] messageDigest) = ComputeDigest(signedContent, digestAlgorithm);

        // 1. Canonical DER SET OF SignedAttributes (sorted per X.690 by AsnWriter(DER).PushSetOf)
        var attrsWriter = new AsnWriter(AsnEncodingRules.DER);
        using (attrsWriter.PushSetOf())
        {
            WriteAttribute(attrsWriter, "1.2.840.113549.1.9.3", w => w.WriteObjectIdentifier("1.2.840.113549.1.7.1"));
            WriteAttribute(attrsWriter, "1.2.840.113549.1.9.4", w => w.WriteOctetString(messageDigest));
            WriteAttribute(attrsWriter, "1.2.840.113549.1.9.16.2.47", w =>
            {
                using (w.PushSequence())
                using (w.PushSequence())
                using (w.PushSequence())
                    w.WriteOctetString(SHA256.HashData(certificate.RawData));
            });
        }
        byte[] signedAttrsSetDer = attrsWriter.Encode();
        byte[] signatureBytes = signData(signedAttrsSetDer, digestAlgorithm);

        // Replace outer SET tag (0x31) with [0] IMPLICIT (0xA0) for SignerInfo.signedAttrs
        byte[] implicitSignedAttrs = (byte[])signedAttrsSetDer.Clone();
        implicitSignedAttrs[0] = 0xA0;

        string sigAlgOid = GetSignatureAlgorithmOid(certificate, digestAlgorithm);
        var serial = new BigInteger(certificate.GetSerialNumber(), isUnsigned: true, isBigEndian: false);

        var root = new AsnWriter(AsnEncodingRules.DER);
        using (root.PushSequence()) // ContentInfo
        {
            root.WriteObjectIdentifier("1.2.840.113549.1.7.2"); // signedData
            using (root.PushSequence(ImplicitContext0)) // [0] EXPLICIT SignedData
            {
                using (root.PushSequence()) // SignedData
                {
                    root.WriteInteger(1); // version = 1
                    using (root.PushSetOf()) // digestAlgorithms
                    {
                        using (root.PushSequence())
                        {
                            root.WriteObjectIdentifier(digestOid);
                            root.WriteNull();
                        }
                    }
                    using (root.PushSequence()) // encapContentInfo (detached)
                    {
                        root.WriteObjectIdentifier("1.2.840.113549.1.7.1");
                    }
                    using (root.PushSetOf(ImplicitContext0)) // certificates [0] IMPLICIT
                    {
                        root.WriteEncodedValue(certificate.RawData);
                    }
                    using (root.PushSetOf()) // signerInfos
                    {
                        using (root.PushSequence()) // SignerInfo
                        {
                            root.WriteInteger(1); // version = 1
                            using (root.PushSequence()) // IssuerAndSerialNumber
                            {
                                root.WriteEncodedValue(certificate.IssuerName.RawData);
                                root.WriteInteger(serial);
                            }
                            using (root.PushSequence()) // digestAlgorithm
                            {
                                root.WriteObjectIdentifier(digestOid);
                                root.WriteNull();
                            }
                            root.WriteEncodedValue(implicitSignedAttrs); // signedAttrs [0] IMPLICIT
                            using (root.PushSequence()) // signatureAlgorithm
                            {
                                root.WriteObjectIdentifier(sigAlgOid);
                                if (sigAlgOid.StartsWith("1.2.840.113549.", StringComparison.Ordinal))
                                    root.WriteNull();
                            }
                            root.WriteOctetString(signatureBytes);
                        }
                    }
                }
            }
        }
        return root.Encode();
    }

    private static void WriteAttribute(AsnWriter parent, string oid, Action<AsnWriter> writeValue)
    {
        using (parent.PushSequence())
        {
            parent.WriteObjectIdentifier(oid);
            using (parent.PushSetOf())
                writeValue(parent);
        }
    }

    private static (string DigestOid, byte[] Digest) ComputeDigest(byte[] data, HashAlgorithmName alg)
    {
        if (alg == HashAlgorithmName.SHA256) return ("2.16.840.1.101.3.4.2.1", SHA256.HashData(data));
        if (alg == HashAlgorithmName.SHA384) return ("2.16.840.1.101.3.4.2.2", SHA384.HashData(data));
        if (alg == HashAlgorithmName.SHA512) return ("2.16.840.1.101.3.4.2.3", SHA512.HashData(data));
        throw new ArgumentException("Algoritmo de hash deve ser SHA-256, SHA-384 ou SHA-512.", nameof(alg));
    }

    private static string GetSignatureAlgorithmOid(X509Certificate2 cert, HashAlgorithmName alg)
    {
        bool isEcdsa = cert.PublicKey.Oid.Value == "1.2.840.10045.2.1";
        if (isEcdsa)
        {
            if (alg == HashAlgorithmName.SHA384) return "1.2.840.10045.4.3.3";
            if (alg == HashAlgorithmName.SHA512) return "1.2.840.10045.4.3.4";
            return "1.2.840.10045.4.3.2";
        }
        if (alg == HashAlgorithmName.SHA384) return "1.2.840.113549.1.1.12";
        if (alg == HashAlgorithmName.SHA512) return "1.2.840.113549.1.1.13";
        return "1.2.840.113549.1.1.11";
    }
}
