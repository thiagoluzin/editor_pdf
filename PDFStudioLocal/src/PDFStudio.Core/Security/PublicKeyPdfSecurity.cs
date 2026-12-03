using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using PDFStudio.Core.Editing;
using PDFStudio.Security;

namespace PDFStudio.Core.Security;

public sealed record PublicKeyRecipient(X509Certificate2 Certificate, PdfPermissions Permissions);

public sealed record PublicKeyDecryptResult(
    bool Success,
    PdfPermissions? GrantedPermissions,
    string? RecipientSubject,
    string Message);

/// <summary>
/// Criptografia por chave pública (/Filter /Adobe.PubSec /SubFilter /adbe.pkcs7.s5, ISO 32000-1 §7.6.4.3.3)
/// com envelope CMS RFC 5652 e permissões independentes por destinatário.
/// </summary>
public static class PublicKeyPdfSecurity
{
    private static readonly byte[] AesSalt = [(byte)'s', (byte)'A', (byte)'l', (byte)'T'];

    public static bool IsPublicKeyEncrypted(string pdfPath)
    {
        if (string.IsNullOrWhiteSpace(pdfPath) || !File.Exists(pdfPath))
            return false;

        try
        {
            string raw = Encoding.Latin1.GetString(File.ReadAllBytes(pdfPath));
            return Regex.IsMatch(raw, @"/Filter\s*/Adobe\.PubSec\b", RegexOptions.CultureInvariant);
        }
        catch
        {
            return false;
        }
    }

    public static void EncryptForRecipients(
        string sourcePath,
        string destinationPath,
        IReadOnlyList<PublicKeyRecipient> recipients,
        bool encryptMetadata = false,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentNullException.ThrowIfNull(recipients);
        if (recipients.Count == 0)
            throw new ArgumentException("Informe ao menos um certificado de destinatário.", nameof(recipients));

        var tempDir = Directory.CreateTempSubdirectory("pdfstudio-pubkey-");
        try
        {
            var unpacked = Path.Combine(tempDir.FullName, "unpacked.pdf");
            var prep = new QpdfTool().Run(
                ["--warning-exit-0", "--object-streams=disable", "--stream-data=preserve", "--deterministic-id", sourcePath, unpacked],
                token);
            if (!prep.Success || !File.Exists(unpacked))
                throw new IOException(string.IsNullOrWhiteSpace(prep.StandardError) ? "Falha ao preparar PDF para criptografia por certificado." : prep.StandardError);

            var rawBytes = File.ReadAllBytes(unpacked);
            var (objects, rootRef, fileId) = ParseObjectsAndTrailer(rawBytes);

            byte[] seed = RandomNumberGenerator.GetBytes(20);
            var envelopes = new List<byte[]>(recipients.Count);
            foreach (var recipient in recipients)
            {
                token.ThrowIfCancellationRequested();
                byte[] plain = new byte[24];
                Buffer.BlockCopy(seed, 0, plain, 0, 20);
                int pFlags = ComputePermissionInt(recipient.Permissions ?? PdfPermissions.Padrao);
                BinaryPrimitives.WriteInt32BigEndian(plain.AsSpan(20, 4), pFlags);

                var content = new ContentInfo(plain);
                var env = new EnvelopedCms(content, new AlgorithmIdentifier(new Oid("2.16.840.1.101.3.4.1.42")));
                env.Encrypt(new CmsRecipient(SubjectIdentifierType.IssuerAndSerialNumber, recipient.Certificate));
                envelopes.Add(env.Encode());
            }

            byte[] fileKey = ComputePublicKeyFileKey(seed, envelopes, encryptMetadata);
            int maxObj = objects.Count > 0 ? objects.Keys.Max() : 0;
            int encryptObjNum = maxObj + 1;

            var recipientsArray = string.Join(" ", envelopes.Select(e => $"<{Convert.ToHexString(e).ToLowerInvariant()}>"));
            string metaFlag = encryptMetadata ? "true" : "false";
            string encryptDict =
                $"<< /Filter /Adobe.PubSec /SubFilter /adbe.pkcs7.s5 /V 4 /R 4 /Length 128 " +
                $"/CF << /DefaultCryptFilter << /AuthEvent /DocOpen /CFM /AESV2 /Length 16 /EncryptMetadata {metaFlag} /Recipients [{recipientsArray}] >> >> " +
                $"/StmF /DefaultCryptFilter /StrF /Identity >>";

            objects[encryptObjNum] = (0, Encoding.Latin1.GetBytes(encryptDict), null, false);

            foreach (int objNum in objects.Keys.Where(k => k != encryptObjNum).ToArray())
            {
                token.ThrowIfCancellationRequested();
                var (gen, dictOrBody, streamData, isStream) = objects[objNum];
                if (!isStream || streamData is null) continue;

                string dictText = Encoding.Latin1.GetString(dictOrBody);
                if (!encryptMetadata && Regex.IsMatch(dictText, @"/Type\s*/Metadata\b", RegexOptions.CultureInvariant))
                    continue;

                byte[] objKey = ComputeAesObjectKey(fileKey, objNum, gen);
                byte[] encrypted = AesCbcEncryptWithRandomIv(objKey, streamData);
                string updatedDict = ReplaceOrInsertLength(dictText, encrypted.Length);
                objects[objNum] = (gen, Encoding.Latin1.GetBytes(updatedDict), encrypted, true);
            }

            WritePdf(destinationPath, objects, encryptObjNum, rootRef, fileId);
        }
        finally
        {
            if (Directory.Exists(tempDir.FullName))
                try { Directory.Delete(tempDir.FullName, true); } catch { }
        }
    }

    public static PublicKeyDecryptResult DecryptForRecipient(
        string sourcePath,
        string destinationPath,
        X509Certificate2 recipientCertificate,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentNullException.ThrowIfNull(recipientCertificate);

        if (!recipientCertificate.HasPrivateKey)
            return new PublicKeyDecryptResult(false, null, recipientCertificate.Subject, "O certificado informado não possui chave privada para descriptografar.");

        var rawBytes = File.ReadAllBytes(sourcePath);
        var (objects, rootRef, fileId) = ParseObjectsAndTrailer(rawBytes);
        var text = Encoding.Latin1.GetString(rawBytes);

        var encMatch = Regex.Match(text, @"/Encrypt\s+(\d+)\s+\d+\s+R");
        if (!encMatch.Success || !int.TryParse(encMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int encObjNum)
            || !objects.TryGetValue(encObjNum, out var encObj))
            return new PublicKeyDecryptResult(false, null, recipientCertificate.Subject, "Dicionário /Encrypt não encontrado.");

        string encText = Encoding.Latin1.GetString(encObj.Body);
        if (!Regex.IsMatch(encText, @"/Filter\s*/Adobe\.PubSec\b", RegexOptions.CultureInvariant))
            return new PublicKeyDecryptResult(false, null, recipientCertificate.Subject, "O PDF não usa segurança por chave pública (/Adobe.PubSec).");

        bool encryptMetadata = !Regex.IsMatch(encText, @"/EncryptMetadata\s+false\b", RegexOptions.CultureInvariant);
        var recMatch = Regex.Match(encText, @"/Recipients\s*\[(.*?)\]", RegexOptions.Singleline);
        if (!recMatch.Success)
            return new PublicKeyDecryptResult(false, null, recipientCertificate.Subject, "Lista /Recipients ausente no dicionário de criptografia.");

        var envelopes = new List<byte[]>();
        foreach (Match hex in Regex.Matches(recMatch.Groups[1].Value, @"<([0-9A-Fa-f]+)>"))
            envelopes.Add(Convert.FromHexString(hex.Groups[1].Value));

        if (envelopes.Count == 0)
            return new PublicKeyDecryptResult(false, null, recipientCertificate.Subject, "Nenhum destinatário CMS encontrado no PDF.");

        byte[]? decryptedSeedAndPerms = null;
        var extraStore = new X509Certificate2Collection(recipientCertificate);
        foreach (var envBytes in envelopes)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var cms = new EnvelopedCms();
                cms.Decode(envBytes);
                cms.Decrypt(extraStore);
                decryptedSeedAndPerms = cms.ContentInfo.Content;
                if (decryptedSeedAndPerms.Length >= 24)
                    break;
            }
            catch (CryptographicException)
            {
                decryptedSeedAndPerms = null;
            }
        }

        if (decryptedSeedAndPerms is null || decryptedSeedAndPerms.Length < 24)
            return new PublicKeyDecryptResult(false, null, recipientCertificate.Subject, "O certificado selecionado não corresponde a nenhum destinatário autorizado.");

        byte[] seed = decryptedSeedAndPerms[..20];
        int permInt = BinaryPrimitives.ReadInt32BigEndian(decryptedSeedAndPerms.AsSpan(20, 4));
        var permissions = DecodePermissionInt(permInt);
        byte[] fileKey = ComputePublicKeyFileKey(seed, envelopes, encryptMetadata);

        objects.Remove(encObjNum);
        foreach (int objNum in objects.Keys.ToArray())
        {
            token.ThrowIfCancellationRequested();
            var (gen, dictOrBody, streamData, isStream) = objects[objNum];
            if (!isStream || streamData is null) continue;

            string dictText = Encoding.Latin1.GetString(dictOrBody);
            if (!encryptMetadata && Regex.IsMatch(dictText, @"/Type\s*/Metadata\b", RegexOptions.CultureInvariant))
                continue;

            byte[] objKey = ComputeAesObjectKey(fileKey, objNum, gen);
            byte[] plainStream = AesCbcDecryptWithPrependedIv(objKey, streamData);
            string updatedDict = ReplaceOrInsertLength(dictText, plainStream.Length);
            objects[objNum] = (gen, Encoding.Latin1.GetBytes(updatedDict), plainStream, true);
        }

        WritePdf(destinationPath, objects, encryptObjNum: null, rootRef, fileId);
        return new PublicKeyDecryptResult(true, permissions, recipientCertificate.Subject, "PDF descriptografado com certificado de destinatário.");
    }

    private static byte[] ComputePublicKeyFileKey(byte[] seed, IReadOnlyList<byte[]> envelopes, bool encryptMetadata)
    {
        using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        sha1.AppendData(seed);
        foreach (var env in envelopes)
            sha1.AppendData(env);
        if (!encryptMetadata)
            sha1.AppendData([0xFF, 0xFF, 0xFF, 0xFF]);
        return sha1.GetHashAndReset()[..16];
    }

    private static int ComputePermissionInt(PdfPermissions permissions)
    {
        uint p = 0xFFFFF0C0u;
        if (permissions.Imprimir) p |= (1u << 2) | (1u << 11);
        if (permissions.Editar) p |= (1u << 3) | (1u << 5) | (1u << 10);
        if (permissions.Copiar) p |= (1u << 4) | (1u << 9);
        if (permissions.PreencherFormulario) p |= (1u << 8);
        return unchecked((int)p);
    }

    private static PdfPermissions DecodePermissionInt(int permInt)
    {
        uint p = unchecked((uint)permInt);
        return new PdfPermissions(
            Imprimir: (p & ((1u << 2) | (1u << 11))) != 0,
            Copiar: (p & ((1u << 4) | (1u << 9))) != 0,
            Editar: (p & ((1u << 3) | (1u << 5) | (1u << 10))) != 0,
            PreencherFormulario: (p & (1u << 8)) != 0);
    }

    private static (SortedDictionary<int, (int Gen, byte[] Body, byte[]? StreamData, bool IsStream)> Objects, string RootRef, byte[] FileId)
        ParseObjectsAndTrailer(byte[] raw)
    {
        var text = Encoding.Latin1.GetString(raw);
        var rootMatch = Regex.Match(text, @"/Root\s+(\d+\s+\d+\s+R)");
        string rootRef = rootMatch.Success ? rootMatch.Groups[1].Value : "1 0 R";

        byte[]? idBytes = null;
        var idMatch = Regex.Match(text, @"/ID\s*\[\s*<([0-9A-Fa-f]+)>");
        if (idMatch.Success && idMatch.Groups[1].Value.Length >= 2)
            idBytes = Convert.FromHexString(idMatch.Groups[1].Value);
        idBytes ??= RandomNumberGenerator.GetBytes(16);

        var matches = Regex.Matches(text, @"(?m)^(\d+)\s+(\d+)\s+obj\b");
        var objects = new SortedDictionary<int, (int Gen, byte[] Body, byte[]? StreamData, bool IsStream)>();

        for (int idx = 0; idx < matches.Count; idx++)
        {
            var m = matches[idx];
            int objNum = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            int gen = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            int contentStart = m.Index + m.Length;
            while (contentStart < raw.Length && (raw[contentStart] == '\r' || raw[contentStart] == '\n' || raw[contentStart] == ' '))
                contentStart++;

            int nextBoundary = idx + 1 < matches.Count ? matches[idx + 1].Index : raw.Length;
            int endObjIdx = text.LastIndexOf("endobj", Math.Min(nextBoundary, raw.Length - 1), nextBoundary - contentStart, StringComparison.Ordinal);
            if (endObjIdx < contentStart)
                endObjIdx = text.IndexOf("endobj", contentStart, StringComparison.Ordinal);
            if (endObjIdx < contentStart) continue;

            int dictOpen = text.IndexOf("<<", contentStart, endObjIdx - contentStart, StringComparison.Ordinal);
            int streamKw = dictOpen >= 0 ? text.IndexOf("stream", dictOpen, endObjIdx - dictOpen, StringComparison.Ordinal) : -1;
            int endStreamKw = streamKw >= 0 ? text.LastIndexOf("endstream", endObjIdx, endObjIdx - streamKw, StringComparison.Ordinal) : -1;

            if (streamKw > 0 && endStreamKw > streamKw)
            {
                string dictHeader = text[contentStart..streamKw].TrimEnd();
                if (dictHeader.EndsWith(">>", StringComparison.Ordinal))
                {
                    int payloadStart = streamKw + "stream".Length;
                    if (payloadStart < raw.Length && raw[payloadStart] == '\r') payloadStart++;
                    if (payloadStart < raw.Length && raw[payloadStart] == '\n') payloadStart++;

                    var lenMatch = Regex.Match(dictHeader, @"/Length\s+(\d+)(?!\s+\d+\s+R)\b");
                    int declaredLen = lenMatch.Success && int.TryParse(lenMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int dl) ? dl : -1;
                    int payloadEnd = declaredLen >= 0 && payloadStart + declaredLen <= endStreamKw
                        ? payloadStart + declaredLen
                        : endStreamKw;
                    if (declaredLen < 0)
                    {
                        if (payloadEnd > payloadStart && raw[payloadEnd - 1] == '\n') payloadEnd--;
                        if (payloadEnd > payloadStart && raw[payloadEnd - 1] == '\r') payloadEnd--;
                    }

                    byte[] payload = new byte[Math.Max(0, payloadEnd - payloadStart)];
                    Buffer.BlockCopy(raw, payloadStart, payload, 0, payload.Length);
                    objects[objNum] = (gen, Encoding.Latin1.GetBytes(dictHeader), payload, true);
                    continue;
                }
            }

            string body = text[contentStart..endObjIdx].Trim();
            objects[objNum] = (gen, Encoding.Latin1.GetBytes(body), null, false);
        }

        return (objects, rootRef, idBytes);
    }

    private static string ReplaceOrInsertLength(string dict, int newLength)
    {
        string removed = Regex.Replace(dict, @"/Length\s+\d+(?:\s+\d+\s+R)?", "", RegexOptions.CultureInvariant);
        int close = removed.LastIndexOf(">>", StringComparison.Ordinal);
        return close >= 0
            ? removed[..close].TrimEnd() + $" /Length {newLength} >>"
            : dict;
    }

    private static void WritePdf(
        string destination,
        SortedDictionary<int, (int Gen, byte[] Body, byte[]? StreamData, bool IsStream)> objects,
        int? encryptObjNum,
        string rootRef,
        byte[] fileId)
    {
        var tmp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var ms = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] header = [0x25, 0x50, 0x44, 0x46, 0x2D, 0x31, 0x2E, 0x37, 0x0A, 0x25, 0xE2, 0xE3, 0xCF, 0xD3, 0x0A];
                ms.Write(header);

                int maxObj = objects.Keys.Max();
                var offsets = new long[maxObj + 1];
                var gens = new int[maxObj + 1];
                foreach (var kv in objects)
                {
                    offsets[kv.Key] = ms.Position;
                    gens[kv.Key] = kv.Value.Gen;
                    ms.Write(Encoding.ASCII.GetBytes($"{kv.Key} {kv.Value.Gen} obj\n"));
                    ms.Write(kv.Value.Body);
                    if (kv.Value.IsStream && kv.Value.StreamData is { } sd)
                    {
                        ms.Write("\nstream\n"u8);
                        ms.Write(sd);
                        ms.Write("\nendstream\nendobj\n"u8);
                    }
                    else
                    {
                        ms.Write("\nendobj\n"u8);
                    }
                }

                long xrefPos = ms.Position;
                var sb = new StringBuilder();
                sb.Append("xref\n0 ").Append(maxObj + 1).Append('\n').Append("0000000000 65535 f \n");
                for (int i = 1; i <= maxObj; i++)
                {
                    if (offsets[i] > 0)
                        sb.Append(offsets[i].ToString("D10", CultureInfo.InvariantCulture))
                          .Append(' ').Append(gens[i].ToString("D5", CultureInfo.InvariantCulture)).Append(" n \n");
                    else
                        sb.Append("0000000000 65535 f \n");
                }
                string idHex = Convert.ToHexString(fileId).ToLowerInvariant();
                sb.Append("trailer\n<< /Size ").Append(maxObj + 1).Append(" /Root ").Append(rootRef);
                if (encryptObjNum.HasValue) sb.Append(" /Encrypt ").Append(encryptObjNum.Value).Append(" 0 R");
                sb.Append(" /ID [<").Append(idHex).Append("><").Append(idHex).Append(">] >>\n")
                  .Append("startxref\n").Append(xrefPos.ToString(CultureInfo.InvariantCulture)).Append("\n%%EOF\n");
                ms.Write(Encoding.ASCII.GetBytes(sb.ToString()));
            }
            File.Move(tmp, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    private static byte[] ComputeAesObjectKey(byte[] fileKey, int objNum, int gen)
    {
        byte[] input = new byte[fileKey.Length + 9];
        Buffer.BlockCopy(fileKey, 0, input, 0, fileKey.Length);
        int pos = fileKey.Length;
        input[pos++] = (byte)(objNum & 0xFF);
        input[pos++] = (byte)((objNum >> 8) & 0xFF);
        input[pos++] = (byte)((objNum >> 16) & 0xFF);
        input[pos++] = (byte)(gen & 0xFF);
        input[pos++] = (byte)((gen >> 8) & 0xFF);
        Buffer.BlockCopy(AesSalt, 0, input, pos, 4);
        return MD5.HashData(input)[..16];
    }

    private static byte[] AesCbcEncryptWithRandomIv(byte[] key, byte[] plaintext)
    {
        byte[] iv = RandomNumberGenerator.GetBytes(16);
        using var aes = Aes.Create();
        aes.KeySize = 128;
        aes.Key = key;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        using var encryptor = aes.CreateEncryptor();
        byte[] cipher = encryptor.TransformFinalBlock(plaintext, 0, plaintext.Length);
        byte[] result = new byte[iv.Length + cipher.Length];
        Buffer.BlockCopy(iv, 0, result, 0, iv.Length);
        Buffer.BlockCopy(cipher, 0, result, iv.Length, cipher.Length);
        return result;
    }

    private static byte[] AesCbcDecryptWithPrependedIv(byte[] key, byte[] encrypted)
    {
        if (encrypted.Length < 32)
            throw new InvalidDataException("Fluxo criptografado inválido para segurança por certificado.");
        byte[] iv = new byte[16];
        Buffer.BlockCopy(encrypted, 0, iv, 0, 16);
        using var aes = Aes.Create();
        aes.KeySize = 128;
        aes.Key = key;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        using var decryptor = aes.CreateDecryptor();
        return decryptor.TransformFinalBlock(encrypted, 16, encrypted.Length - 16);
    }
}
