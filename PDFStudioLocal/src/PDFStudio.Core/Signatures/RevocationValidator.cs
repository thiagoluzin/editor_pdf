using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PDFStudio.Core.Signatures;

public enum RevocationStatus
{
    Unknown = 0,
    Good = 1,
    Revoked = 2
}

public sealed record RevocationCheckResult(
    RevocationStatus Status,
    string Source,
    DateTimeOffset? RevokedAt,
    string Detail);

/// <summary>
/// Validação offline de revogação via CRL (RFC 5280) e respostas OCSP (RFC 6960).
/// </summary>
public static class RevocationValidator
{
    private static readonly Asn1Tag OcspGoodTag = new(TagClass.ContextSpecific, 0, isConstructed: false);
    private static readonly Asn1Tag OcspRevokedTag = new(TagClass.ContextSpecific, 1, isConstructed: true);
    private static readonly Asn1Tag OcspUnknownTag = new(TagClass.ContextSpecific, 2, isConstructed: false);

    public static RevocationCheckResult CheckCertificate(
        X509Certificate2 certificate,
        X509Certificate2? issuer,
        IReadOnlyList<byte[]> crlDerList,
        IReadOnlyList<byte[]> ocspDerList,
        DateTimeOffset verificationTime)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        var utcTime = verificationTime.ToUniversalTime();
        var certSerial = new BigInteger(certificate.GetSerialNumber(), isUnsigned: true, isBigEndian: false);

        RevocationCheckResult? firstGood = null;

        if (ocspDerList is { Count: > 0 })
        {
            foreach (var ocspDer in ocspDerList)
            {
                if (ocspDer is null || ocspDer.Length == 0) continue;
                var result = TryEvaluateOcsp(ocspDer, certificate, certSerial, issuer, utcTime);
                if (result is null) continue;
                if (result.Status == RevocationStatus.Revoked) return result;
                if (result.Status == RevocationStatus.Good && firstGood is null) firstGood = result;
            }
        }

        if (crlDerList is { Count: > 0 })
        {
            foreach (var crlDer in crlDerList)
            {
                if (crlDer is null || crlDer.Length == 0) continue;
                var result = TryEvaluateCrl(crlDer, certificate, certSerial, issuer, utcTime);
                if (result is null) continue;
                if (result.Status == RevocationStatus.Revoked) return result;
                if (result.Status == RevocationStatus.Good && firstGood is null) firstGood = result;
            }
        }

        return firstGood ?? new RevocationCheckResult(
            RevocationStatus.Unknown,
            "Nenhuma evidência",
            null,
            "Nenhuma resposta OCSP ou CRL aplicável encontrada.");
    }

    private static RevocationCheckResult? TryEvaluateCrl(
        byte[] crlDer,
        X509Certificate2 certificate,
        BigInteger certSerial,
        X509Certificate2? issuer,
        DateTimeOffset verificationTime)
    {
        try
        {
            var root = new AsnReader(crlDer, AsnEncodingRules.DER);
            var certList = root.ReadSequence();
            if (root.HasData) return null;

            var tbsRaw = certList.PeekEncodedValue();
            var tbs = certList.ReadSequence();
            var algSeq = certList.ReadSequence();
            string? sigOid = algSeq.ReadObjectIdentifier();
            byte[] signatureBits = certList.ReadBitString(out _);

            if (issuer is not null && !VerifyX509Signature(issuer, tbsRaw.Span, sigOid, signatureBits))
                return null;

            // tbsCertList: version [optional INTEGER], signature, issuer, thisUpdate, nextUpdate [opt], revokedCertificates [opt]
            if (tbs.HasData && tbs.PeekTag() == Asn1Tag.Integer)
                _ = tbs.ReadInteger();
            _ = tbs.ReadSequence(); // signature AlgorithmIdentifier
            var crlIssuerRaw = tbs.ReadEncodedValue();

            if (!crlIssuerRaw.Span.SequenceEqual(certificate.IssuerName.RawData))
                return null;

            var thisUpdate = ReadX509Time(tbs);
            DateTimeOffset? nextUpdate = null;
            if (tbs.HasData && IsTimeTag(tbs.PeekTag()))
                nextUpdate = ReadX509Time(tbs);

            if (tbs.HasData && tbs.PeekTag() == Asn1Tag.Sequence)
            {
                var revokedSeq = tbs.ReadSequence();
                while (revokedSeq.HasData)
                {
                    var entry = revokedSeq.ReadSequence();
                    var entrySerial = new BigInteger(entry.ReadIntegerBytes().Span, isUnsigned: true, isBigEndian: true);
                    var revokedAt = ReadX509Time(entry);
                    if (entrySerial == certSerial)
                    {
                        if (revokedAt <= verificationTime)
                        {
                            return new RevocationCheckResult(
                                RevocationStatus.Revoked,
                                "CRL",
                                revokedAt,
                                $"Certificado revogado em {revokedAt:u} (CRL).");
                        }
                        return new RevocationCheckResult(
                            RevocationStatus.Good,
                            "CRL",
                            null,
                            $"CRL indica que o certificado ainda era válido em {verificationTime:u} (revogação posterior em {revokedAt:u}).");
                    }
                }
            }

            if (thisUpdate > verificationTime || (nextUpdate.HasValue && verificationTime > nextUpdate.Value))
                return new RevocationCheckResult(
                    RevocationStatus.Unknown,
                    "CRL",
                    null,
                    $"CRL fora da janela de validade ({thisUpdate:u} .. {nextUpdate:u}).");

            return new RevocationCheckResult(
                RevocationStatus.Good,
                "CRL",
                null,
                $"CRL válida emitida em {thisUpdate:u} sem registro de revogação.");
        }
        catch (AsnContentException)
        {
            return null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static RevocationCheckResult? TryEvaluateOcsp(
        byte[] ocspDer,
        X509Certificate2 certificate,
        BigInteger certSerial,
        X509Certificate2? issuer,
        DateTimeOffset verificationTime)
    {
        try
        {
            var reader = new AsnReader(ocspDer, AsnEncodingRules.DER);
            var ocspResp = reader.ReadSequence();
            int responseStatus = (int)ocspResp.ReadEnumeratedBytes().Span[0];
            if (responseStatus != 0) // 0 = successful
                return null;

            var respBytesTag = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
            if (!ocspResp.HasData || ocspResp.PeekTag() != respBytesTag)
                return null;

            var respBytesWrapper = ocspResp.ReadSequence(respBytesTag);
            var respBytes = respBytesWrapper.ReadSequence();
            string responseType = respBytes.ReadObjectIdentifier();
            if (responseType != "1.3.6.1.5.5.7.48.1.1") // id-pkix-ocsp-basic
                return null;

            byte[] basicBytes = respBytes.ReadOctetString();
            var basicReader = new AsnReader(basicBytes, AsnEncodingRules.DER);
            var basicOcsp = basicReader.ReadSequence();

            var tbsRespDataRaw = basicOcsp.PeekEncodedValue();
            var tbsRespData = basicOcsp.ReadSequence();
            var sigAlgSeq = basicOcsp.ReadSequence();
            string sigOid = sigAlgSeq.ReadObjectIdentifier();
            byte[] sigBits = basicOcsp.ReadBitString(out _);

            X509Certificate2? responderCert = issuer;
            var certsTag = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
            if (basicOcsp.HasData && basicOcsp.PeekTag() == certsTag)
            {
                var certsExplicit = basicOcsp.ReadSequence(certsTag);
                var certsSeq = certsExplicit.ReadSequence();
                if (certsSeq.HasData)
                {
                    responderCert = X509CertificateLoader.LoadCertificate(certsSeq.ReadEncodedValue().Span);
                }
            }

            if (responderCert is not null && !VerifyX509Signature(responderCert, tbsRespDataRaw.Span, sigOid, sigBits))
                return null;

            var versionTag = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
            if (tbsRespData.HasData && tbsRespData.PeekTag() == versionTag)
                _ = tbsRespData.ReadSequence(versionTag);

            _ = tbsRespData.ReadEncodedValue(); // responderID CHOICE
            var producedAt = tbsRespData.ReadGeneralizedTime();
            var responsesSeq = tbsRespData.ReadSequence();

            while (responsesSeq.HasData)
            {
                var single = responsesSeq.ReadSequence();
                var certId = single.ReadSequence();
                var hashAlgSeq = certId.ReadSequence();
                string? hashAlgOid = hashAlgSeq.ReadObjectIdentifier();
                byte[] issuerNameHash = certId.ReadOctetString();
                byte[] issuerKeyHash = certId.ReadOctetString();
                var respSerial = new BigInteger(certId.ReadIntegerBytes().Span, isUnsigned: true, isBigEndian: true);

                var statusTag = single.PeekTag();
                if (statusTag == OcspGoodTag)
                    single.ReadNull(OcspGoodTag);
                else if (statusTag == OcspRevokedTag)
                {
                    var revInfo = single.ReadSequence(OcspRevokedTag);
                    var revTime = revInfo.ReadGeneralizedTime();
                    if (respSerial == certSerial && MatchesIssuerHashes(hashAlgOid, issuerNameHash, issuerKeyHash, certificate, issuer))
                    {
                        if (revTime <= verificationTime)
                        {
                            return new RevocationCheckResult(
                                RevocationStatus.Revoked,
                                "OCSP",
                                revTime,
                                $"Certificado revogado em {revTime:u} (OCSP).");
                        }
                        return new RevocationCheckResult(
                            RevocationStatus.Good,
                            "OCSP",
                            null,
                            $"Resposta OCSP indica validade na data de verificação (revogado posteriormente em {revTime:u}).");
                    }
                    continue;
                }
                else
                {
                    single.ReadEncodedValue();
                }

                var thisUpdate = single.ReadGeneralizedTime();
                DateTimeOffset? nextUpdate = null;
                var nextUpdateTag = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
                if (single.HasData && single.PeekTag() == nextUpdateTag)
                {
                    var wrapper = single.ReadSequence(nextUpdateTag);
                    nextUpdate = wrapper.ReadGeneralizedTime();
                }

                if (respSerial != certSerial || !MatchesIssuerHashes(hashAlgOid, issuerNameHash, issuerKeyHash, certificate, issuer))
                    continue;

                if (statusTag == OcspGoodTag)
                {
                    if (thisUpdate <= verificationTime && (!nextUpdate.HasValue || verificationTime <= nextUpdate.Value))
                    {
                        return new RevocationCheckResult(
                            RevocationStatus.Good,
                            "OCSP",
                            null,
                            $"Resposta OCSP válida (produzida em {producedAt:u}): certificado ativo.");
                    }
                    return new RevocationCheckResult(
                        RevocationStatus.Unknown,
                        "OCSP",
                        null,
                        $"Resposta OCSP fora da janela de validade ({thisUpdate:u} .. {nextUpdate:u}).");
                }

                if (statusTag == OcspUnknownTag)
                {
                    return new RevocationCheckResult(
                        RevocationStatus.Unknown,
                        "OCSP",
                        null,
                        "Servidor OCSP reportou status desconhecido.");
                }
            }

            return null;
        }
        catch (AsnContentException)
        {
            return null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static bool MatchesIssuerHashes(
        string? hashAlgOid,
        byte[] issuerNameHash,
        byte[] issuerKeyHash,
        X509Certificate2 cert,
        X509Certificate2? issuer)
    {
        if (issuer is null) return true;
        HashAlgorithmName? hashAlg = hashAlgOid switch
        {
            "1.3.14.3.2.26" => HashAlgorithmName.SHA1,
            "2.16.840.1.101.3.4.2.1" => HashAlgorithmName.SHA256,
            "2.16.840.1.101.3.4.2.2" => HashAlgorithmName.SHA384,
            "2.16.840.1.101.3.4.2.3" => HashAlgorithmName.SHA512,
            _ => null
        };
        if (hashAlg is null) return false;

        byte[] expectedName = HashData(hashAlg.Value, issuer.SubjectName.RawData);
        if (!expectedName.AsSpan().SequenceEqual(issuerNameHash))
            return false;

        byte[] spkiKey = ExtractSubjectPublicKeyBits(issuer);
        byte[] expectedKey = HashData(hashAlg.Value, spkiKey);
        return expectedKey.AsSpan().SequenceEqual(issuerKeyHash);
    }

    private static byte[] ExtractSubjectPublicKeyBits(X509Certificate2 cert)
    {
        var spkiReader = new AsnReader(cert.PublicKey.ExportSubjectPublicKeyInfo(), AsnEncodingRules.DER);
        var seq = spkiReader.ReadSequence();
        _ = seq.ReadSequence();
        return seq.ReadBitString(out _);
    }

    private static byte[] HashData(HashAlgorithmName alg, ReadOnlySpan<byte> data)
    {
        if (alg == HashAlgorithmName.SHA1) return SHA1.HashData(data);
        if (alg == HashAlgorithmName.SHA256) return SHA256.HashData(data);
        if (alg == HashAlgorithmName.SHA384) return SHA384.HashData(data);
        if (alg == HashAlgorithmName.SHA512) return SHA512.HashData(data);
        throw new CryptographicException($"Algoritmo de hash não suportado: {alg.Name}");
    }

    private static bool VerifyX509Signature(X509Certificate2 cert, ReadOnlySpan<byte> tbs, string? sigOid, byte[] signature)
    {
        var hashAlg = sigOid switch
        {
            "1.2.840.113549.1.1.11" or "1.2.840.10045.4.3.2" => HashAlgorithmName.SHA256,
            "1.2.840.113549.1.1.12" or "1.2.840.10045.4.3.3" => HashAlgorithmName.SHA384,
            "1.2.840.113549.1.1.13" or "1.2.840.10045.4.3.4" => HashAlgorithmName.SHA512,
            "1.2.840.113549.1.1.5" => HashAlgorithmName.SHA1,
            _ => HashAlgorithmName.SHA256
        };

        using var rsa = cert.GetRSAPublicKey();
        if (rsa is not null)
            return rsa.VerifyData(tbs, signature, hashAlg, RSASignaturePadding.Pkcs1);

        using var ecdsa = cert.GetECDsaPublicKey();
        if (ecdsa is not null)
            return ecdsa.VerifyData(tbs, signature, hashAlg, DSASignatureFormat.Rfc3279DerSequence);

        return false;
    }

    private static bool IsTimeTag(Asn1Tag tag) =>
        tag == Asn1Tag.UtcTime || tag == Asn1Tag.GeneralizedTime;

    private static DateTimeOffset ReadX509Time(AsnReader reader) =>
        reader.PeekTag() == Asn1Tag.UtcTime
            ? reader.ReadUtcTime()
            : reader.ReadGeneralizedTime();
}
