using System.Formats.Asn1;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;

namespace PDFStudio.Core.Signatures;

/// <summary>
/// Perfil nomeado de servidor de carimbo de tempo RFC 3161 (TSA).
/// </summary>
public sealed record TimestampServerProfile(string Name, string Url, bool IsDefault = false)
{
    public static bool IsValidUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        return Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }
}

/// <summary>
/// Provedor de token DER RFC 3161 para o valor bruto de uma assinatura CMS.
/// </summary>
public delegate byte[] TimestampTokenProvider(byte[] signatureBytes, HashAlgorithmName digestAlgorithm);

/// <summary>
/// Cliente RFC 3161 sobre HTTP/HTTPS para solicitação e validação local de tokens de carimbo de tempo.
/// </summary>
public static class Rfc3161TimestampClient
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    public static byte[] RequestToken(
        string serverUrl,
        byte[] data,
        HashAlgorithmName hashAlgorithm,
        TimeSpan? timeout = null,
        CancellationToken token = default)
    {
        if (!TimestampServerProfile.IsValidUrl(serverUrl))
            throw new ArgumentException("Informe uma URL HTTP ou HTTPS válida para o servidor de carimbo de tempo.", nameof(serverUrl));

        return RequestToken(new Uri(serverUrl.Trim(), UriKind.Absolute), data, hashAlgorithm, timeout, null, token);
    }

    public static byte[] RequestToken(
        Uri serverUri,
        byte[] data,
        HashAlgorithmName hashAlgorithm,
        TimeSpan? timeout = null,
        HttpMessageHandler? handler = null,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(serverUri);
        ArgumentNullException.ThrowIfNull(data);
        if (!serverUri.IsAbsoluteUri || (serverUri.Scheme != Uri.UriSchemeHttp && serverUri.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("A URL do servidor TSA deve usar HTTP ou HTTPS.", nameof(serverUri));

        var nonce = RandomNumberGenerator.GetBytes(8);
        nonce[0] = (byte)((nonce[0] & 0x7F) | 0x01); // garante inteiro DER positivo e canônico (sem bit de sinal nem zero à esquerda)
        var request = Rfc3161TimestampRequest.CreateFromData(
            data,
            hashAlgorithm,
            requestSignerCertificates: true,
            nonce: nonce);
        var queryBytes = request.Encode();

        using var client = handler is null
            ? new HttpClient()
            : new HttpClient(handler, disposeHandler: false);
        client.Timeout = timeout ?? DefaultTimeout;

        using var message = new HttpRequestMessage(HttpMethod.Post, serverUri)
        {
            Content = new ByteArrayContent(queryBytes)
        };
        message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/timestamp-query");
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/timestamp-reply"));

        using var response = client.Send(message, token);
        response.EnsureSuccessStatusCode();
        var responseBytes = response.Content.ReadAsByteArrayAsync(token).GetAwaiter().GetResult();
        return ExtractAndVerifyToken(responseBytes, data, nonce);
    }

    internal static byte[] ExtractAndVerifyToken(byte[] responseBytes, byte[] data, ReadOnlySpan<byte> expectedNonce)
    {
        var reader = new AsnReader(responseBytes, AsnEncodingRules.DER);
        var outer = reader.ReadSequence();
        reader.ThrowIfNotEmpty();

        var statusInfo = outer.ReadSequence();
        if (!statusInfo.TryReadInt32(out int status))
            throw new CryptographicException("Resposta RFC 3161 sem código de status PKIStatus válido.");

        var statusDetails = new List<string>();
        if (statusInfo.HasData && statusInfo.PeekTag() == Asn1Tag.Sequence)
        {
            var freeText = statusInfo.ReadSequence();
            while (freeText.HasData)
            {
                if (freeText.PeekTag().TagClass == TagClass.Universal &&
                    freeText.PeekTag().TagValue == (int)UniversalTagNumber.UTF8String)
                    statusDetails.Add(freeText.ReadCharacterString(UniversalTagNumber.UTF8String));
                else
                    freeText.ReadEncodedValue();
            }
        }
        while (statusInfo.HasData) statusInfo.ReadEncodedValue();

        if (status is not (0 or 1))
        {
            var detail = statusDetails.Count > 0 ? $" ({string.Join("; ", statusDetails)})" : string.Empty;
            throw new CryptographicException($"Servidor de carimbo de tempo recusou a solicitação com status {status}{detail}.");
        }

        if (!outer.HasData)
            throw new CryptographicException("Resposta RFC 3161 concedida sem token TimeStampToken.");

        var tokenDer = outer.ReadEncodedValue().ToArray();
        if (!Rfc3161TimestampToken.TryDecode(tokenDer, out var token, out var read) || read != tokenDer.Length)
            throw new CryptographicException("Token RFC 3161 retornado em formato inválido.");

        if (!token.VerifySignatureForData(data, out _))
            throw new CryptographicException("A assinatura do carimbo de tempo RFC 3161 não corresponde aos dados enviados.");

        var returnedNonce = token.TokenInfo.GetNonce();
        if (!expectedNonce.IsEmpty && returnedNonce.HasValue && !returnedNonce.Value.Span.SequenceEqual(expectedNonce))
            throw new CryptographicException("O nonce do carimbo de tempo RFC 3161 não corresponde à solicitação.");

        return tokenDer;
    }
}
