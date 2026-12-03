using System.Formats.Asn1;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;

namespace PDFStudio.Tests.Unit.Support;

/// <summary>
/// Servidor HTTP RFC 3161 local em loopback (127.0.0.1) para testes offline de carimbo do tempo PAdES B-T.
/// </summary>
public sealed class LocalRfc3161TsaServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly RSA _tsaKey;
    private readonly X509Certificate2 _tsaCert;
    private readonly Task _loop;
    private long _serial;

    public string Url { get; }
    public DateTimeOffset TimestampTime { get; set; } = DateTimeOffset.UtcNow;
    public int? ForcedPkiFailureStatus { get; set; }
    public int RequestCount { get; private set; }

    public LocalRfc3161TsaServer(DateTimeOffset? certNotBefore = null, DateTimeOffset? certNotAfter = null)
    {
        _tsaKey = RSA.Create(2048);
        var req = new CertificateRequest("CN=PDFStudio Local Test TSA", _tsaKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, false));
        // RFC 3161 §2.3: O EKU id-kp-timeStamping (1.3.6.1.5.5.7.3.8) deve ser crítico.
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid("1.3.6.1.5.5.7.3.8")],
            critical: true));

        var start = certNotBefore ?? new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var end = certNotAfter ?? DateTimeOffset.UtcNow.AddYears(2);
        _tsaCert = req.CreateSelfSigned(start, end);

        for (int attempt = 0; attempt < 5; attempt++)
        {
            int port = ReserveFreeLoopbackPort();
            var url = $"http://127.0.0.1:{port}/tsa/";
            var candidate = new HttpListener();
            candidate.Prefixes.Add(url);
            try
            {
                candidate.Start();
                _listener = candidate;
                Url = url;
                _loop = Task.Run(() => ServeAsync(_stop.Token));
                return;
            }
            catch (HttpListenerException)
            {
                candidate.Close();
            }
        }
        throw new InvalidOperationException("Não foi possível iniciar o servidor TSA local em loopback.");
    }

    private static int ReserveFreeLoopbackPort()
    {
        using var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        return ((IPEndPoint)socket.LocalEndpoint).Port;
    }

    private async Task ServeAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested && _listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync().WaitAsync(token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or HttpListenerException or ObjectDisposedException)
            {
                break;
            }

            try
            {
                using var ms = new MemoryStream();
                await context.Request.InputStream.CopyToAsync(ms, token);
                RequestCount++;
                byte[] reply = ForcedPkiFailureStatus is { } failure
                    ? BuildRejectionResponse(failure)
                    : BuildTimestampResponse(ms.ToArray());

                context.Response.StatusCode = 200;
                context.Response.ContentType = "application/timestamp-reply";
                context.Response.ContentLength64 = reply.Length;
                await context.Response.OutputStream.WriteAsync(reply, token);
                context.Response.Close();
            }
            catch
            {
                try
                {
                    context.Response.StatusCode = 500;
                    context.Response.Close();
                }
                catch
                {
                }
            }
        }
    }

    private static byte[] BuildRejectionResponse(int pkiStatus)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        using (writer.PushSequence())
        {
            writer.WriteInteger(pkiStatus);
            using (writer.PushSequence())
                writer.WriteCharacterString(UniversalTagNumber.UTF8String, "Recusado em teste local");
        }
        return writer.Encode();
    }

    private byte[] BuildTimestampResponse(byte[] requestDer)
    {
        var reader = new AsnReader(requestDer, AsnEncodingRules.DER);
        var reqSeq = reader.ReadSequence();
        reqSeq.TryReadInt32(out _);
        byte[] messageImprintDer = reqSeq.ReadEncodedValue().ToArray();

        string policyOid = "1.3.6.1.4.1.55555.1.1";
        if (reqSeq.HasData && reqSeq.PeekTag() == Asn1Tag.ObjectIdentifier)
            policyOid = reqSeq.ReadObjectIdentifier();

        byte[]? nonceDer = null;
        if (reqSeq.HasData && reqSeq.PeekTag() == Asn1Tag.Integer)
            nonceDer = reqSeq.ReadEncodedValue().ToArray();

        long serial = Interlocked.Increment(ref _serial);
        var tstWriter = new AsnWriter(AsnEncodingRules.DER);
        using (tstWriter.PushSequence())
        {
            tstWriter.WriteInteger(1);
            tstWriter.WriteObjectIdentifier(policyOid);
            tstWriter.WriteEncodedValue(messageImprintDer);
            tstWriter.WriteInteger(serial);
            tstWriter.WriteGeneralizedTime(TimestampTime.ToUniversalTime(), omitFractionalSeconds: true);
            if (nonceDer is not null) tstWriter.WriteEncodedValue(nonceDer);
        }
        var tstInfoDer = tstWriter.Encode();

        var essWriter = new AsnWriter(AsnEncodingRules.DER);
        using (essWriter.PushSequence())
        using (essWriter.PushSequence())
        using (essWriter.PushSequence())
            essWriter.WriteOctetString(SHA256.HashData(_tsaCert.RawData));

        var cms = new SignedCms(new ContentInfo(new Oid("1.2.840.113549.1.9.16.1.4"), tstInfoDer), detached: false);
        var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, _tsaCert)
        {
            DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1"),
            IncludeOption = X509IncludeOption.EndCertOnly
        };
        signer.SignedAttributes.Add(new AsnEncodedData(new Oid("1.2.840.113549.1.9.16.2.47"), essWriter.Encode()));
        cms.ComputeSignature(signer, silent: true);
        var tokenDer = cms.Encode();

        var respWriter = new AsnWriter(AsnEncodingRules.DER);
        using (respWriter.PushSequence())
        {
            using (respWriter.PushSequence())
                respWriter.WriteInteger(0);
            respWriter.WriteEncodedValue(tokenDer);
        }
        return respWriter.Encode();
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener.Stop(); _listener.Close(); } catch { }
        try { _loop.Wait(TimeSpan.FromSeconds(2)); } catch { }
        _stop.Dispose();
        _tsaCert.Dispose();
        _tsaKey.Dispose();
    }
}
