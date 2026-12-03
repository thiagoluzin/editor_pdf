using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PDFStudio.Security;

/// <summary>
/// Criptografia seletiva apenas para arquivos anexados (/EFF /StdCF, AES-128 R=4, ISO 32000-1 §7.6).
/// Mantém páginas, textos, miniaturas e metadados abertos sem solicitar senha na abertura.
/// </summary>
public static class AttachmentOnlyEncryption
{
    private static readonly byte[] PasswordPadding =
    [
        0x28, 0xBF, 0x4E, 0x5E, 0x4E, 0x75, 0x8A, 0x41,
        0x64, 0x00, 0x4E, 0x56, 0xFF, 0xFA, 0x01, 0x08,
        0x2E, 0x2E, 0x00, 0xB6, 0xD0, 0x68, 0x3E, 0x80,
        0x2F, 0x0C, 0xA9, 0xFE, 0x64, 0x53, 0x69, 0x7A
    ];

    private static readonly byte[] AesSalt = [(byte)'s', (byte)'A', (byte)'l', (byte)'T'];

    internal static void Encrypt(
        string sourcePath,
        string destinationPath,
        string? userPassword,
        string? ownerPassword,
        PdfPermissions? permissions,
        QpdfSecurityRunner runner,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentNullException.ThrowIfNull(runner);

        var tempDir = Directory.CreateTempSubdirectory("pdfstudio-eff-");
        try
        {
            var unpacked = Path.Combine(tempDir.FullName, "unpacked.pdf");
            var prep = runner.Run(
                ["--warning-exit-0", "--object-streams=disable", "--stream-data=preserve", "--deterministic-id",
                 QpdfSecurityRunner.Normalize(sourcePath), QpdfSecurityRunner.Normalize(unpacked)],
                cancellationToken);
            if (!prep.Success || !File.Exists(unpacked))
                throw new IOException(string.IsNullOrWhiteSpace(prep.StandardError) ? "Falha ao preparar PDF para criptografia de anexos." : prep.StandardError);

            var rawBytes = File.ReadAllBytes(unpacked);
            var (objects, rootRef, existingId) = ParseObjectsAndTrailer(rawBytes);
            byte[] fileId = existingId ?? RandomNumberGenerator.GetBytes(16);

            int pFlags = ComputePermissionInt(permissions ?? PdfPermissions.Padrao);
            // Para criptografia exclusiva de anexos (/EFF), o documento deve abrir sem senha no usuário.
            string effectiveUser = string.Empty;
            string effectiveOwner = !string.IsNullOrWhiteSpace(ownerPassword)
                ? ownerPassword
                : (!string.IsNullOrWhiteSpace(userPassword) ? userPassword : "PDFStudioOwner");

            byte[] oValue = ComputeOwnerKey(effectiveUser, effectiveOwner);
            byte[] fileKey = ComputeFileEncryptionKey(effectiveUser, oValue, pFlags, fileId, encryptMetadata: false);
            byte[] uValue = ComputeUserKey(fileKey, fileId);

            int maxObj = objects.Count > 0 ? objects.Keys.Max() : 0;
            int encryptObjNum = maxObj + 1;

            var encryptDict = string.Create(
                CultureInfo.InvariantCulture,
                $"<< /Filter /Standard /V 4 /R 4 /Length 128 /P {pFlags} /O <{Convert.ToHexString(oValue).ToLowerInvariant()}> /U <{Convert.ToHexString(uValue).ToLowerInvariant()}> /CF << /StdCF << /AuthEvent /EFOpen /CFM /AESV2 /Length 16 >> >> /StmF /Identity /StrF /Identity /EFF /StdCF /EncryptMetadata false >>");

            objects[encryptObjNum] = (0, Encoding.Latin1.GetBytes(encryptDict), null, false);

            foreach (int objNum in objects.Keys.Where(k => k != encryptObjNum).ToArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (gen, dictOrBody, streamData, isStream) = objects[objNum];
                if (!isStream || streamData is null) continue;

                string dictText = Encoding.Latin1.GetString(dictOrBody);
                if (!Regex.IsMatch(dictText, @"/Type\s*/EmbeddedFile\b", RegexOptions.CultureInvariant))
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

    internal static void Decrypt(
        string sourcePath,
        string destinationPath,
        string password,
        QpdfSecurityRunner runner,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentException.ThrowIfNullOrEmpty(password);
        ArgumentNullException.ThrowIfNull(runner);

        var rawBytes = File.ReadAllBytes(sourcePath);
        var (objects, rootRef, existingId) = ParseObjectsAndTrailer(rawBytes);
        var text = Encoding.Latin1.GetString(rawBytes);
        var encMatch = Regex.Match(text, @"/Encrypt\s+(\d+)\s+\d+\s+R");
        if (!encMatch.Success || !int.TryParse(encMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int encObjNum)
            || !objects.TryGetValue(encObjNum, out var encObj))
            throw new InvalidDataException("Dicionário /Encrypt ausente no PDF.");

        var encText = Encoding.Latin1.GetString(encObj.Body);
        byte[] fileId = existingId ?? throw new InvalidDataException("Identificador /ID ausente no trailer do PDF.");

        var oMatch = Regex.Match(encText, @"/O\s*<([0-9A-Fa-f]+)>");
        var uMatch = Regex.Match(encText, @"/U\s*<([0-9A-Fa-f]+)>");
        var pMatch = Regex.Match(encText, @"/P\s+(-?\d+)");
        if (!oMatch.Success || !uMatch.Success || !pMatch.Success)
            throw new InvalidDataException("Entradas /O, /U ou /P ausentes no dicionário /Encrypt.");

        byte[] oValue = Convert.FromHexString(oMatch.Groups[1].Value);
        byte[] uValue = Convert.FromHexString(uMatch.Groups[1].Value);
        int pFlags = int.Parse(pMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture);
        bool encryptMetadata = !Regex.IsMatch(encText, @"/EncryptMetadata\s+false\b", RegexOptions.CultureInvariant);

        byte[]? fileKey = TryDeriveFileKeyFromOwnerOrUser(password, oValue, uValue, pFlags, fileId, encryptMetadata);
        if (fileKey is null)
            throw new UnauthorizedAccessException("Senha incorreta para os anexos criptografados.");

        objects.Remove(encObjNum);
        foreach (int objNum in objects.Keys.ToArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (gen, dictOrBody, streamData, isStream) = objects[objNum];
            if (!isStream || streamData is null) continue;

            string dictText = Encoding.Latin1.GetString(dictOrBody);
            if (!Regex.IsMatch(dictText, @"/Type\s*/EmbeddedFile\b", RegexOptions.CultureInvariant))
                continue;

            byte[] objKey = ComputeAesObjectKey(fileKey, objNum, gen);
            byte[] decrypted = AesCbcDecryptWithPrependedIv(objKey, streamData);
            string updatedDict = ReplaceOrInsertLength(dictText, decrypted.Length);
            objects[objNum] = (gen, Encoding.Latin1.GetBytes(updatedDict), decrypted, true);
        }

        WritePdf(destinationPath, objects, encryptObjNum: null, rootRef, fileId);
    }

    private static byte[]? TryDeriveFileKeyFromOwnerOrUser(
        string password,
        byte[] oValue,
        byte[] uValue,
        int pFlags,
        byte[] fileId,
        bool encryptMetadata)
    {
        // Try as owner password first (reverses Algorithm 3)
        byte[] paddedUser = RecoverUserPaddingFromOwner(oValue, password);
        byte[] keyAsOwner = ComputeFileEncryptionKeyFromPadded(paddedUser, oValue, pFlags, fileId, encryptMetadata);
        if (ComputeUserKey(keyAsOwner, fileId).AsSpan(0, 16).SequenceEqual(uValue.AsSpan(0, 16)))
            return keyAsOwner;

        // Try as user password
        byte[] keyAsUser = ComputeFileEncryptionKey(password, oValue, pFlags, fileId, encryptMetadata);
        if (ComputeUserKey(keyAsUser, fileId).AsSpan(0, 16).SequenceEqual(uValue.AsSpan(0, 16)))
            return keyAsUser;

        return null;
    }

    private static byte[] RecoverUserPaddingFromOwner(byte[] oValue, string ownerPassword)
    {
        byte[] digest = MD5.HashData(PadPassword(ownerPassword));
        for (int i = 0; i < 50; i++)
            digest = MD5.HashData(digest);

        byte[] rc4Key = digest[..16];
        byte[] value = (byte[])oValue.Clone();
        byte[] tweakedKey = new byte[16];
        for (int i = 19; i >= 1; i--)
        {
            for (int j = 0; j < 16; j++)
                tweakedKey[j] = (byte)(rc4Key[j] ^ i);
            value = Rc4(tweakedKey, value);
        }
        return Rc4(rc4Key, value);
    }

    private static (SortedDictionary<int, (int Gen, byte[] Body, byte[]? StreamData, bool IsStream)> Objects, string RootRef, byte[]? Id)
        ParseObjectsAndTrailer(byte[] raw)
    {
        var text = Encoding.Latin1.GetString(raw);
        var rootMatch = Regex.Match(text, @"/Root\s+(\d+\s+\d+\s+R)");
        string rootRef = rootMatch.Success ? rootMatch.Groups[1].Value : "1 0 R";

        byte[]? idBytes = null;
        var idMatch = Regex.Match(text, @"/ID\s*\[\s*<([0-9A-Fa-f]+)>");
        if (idMatch.Success && idMatch.Groups[1].Value.Length >= 2)
            idBytes = Convert.FromHexString(idMatch.Groups[1].Value);

        var objHeaderRegex = new Regex(@"(?m)^(\d+)\s+(\d+)\s+obj\b");
        var matches = objHeaderRegex.Matches(text);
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
            int endObjIdx = text.LastIndexOf("endobj", nextBoundary, nextBoundary - contentStart, StringComparison.Ordinal);
            if (endObjIdx < contentStart)
                endObjIdx = text.IndexOf("endobj", contentStart, StringComparison.Ordinal);
            if (endObjIdx < contentStart) continue;

            // Check whether this object is a stream
            int dictOpen = text.IndexOf("<<", contentStart, endObjIdx - contentStart, StringComparison.Ordinal);
            int streamKw = dictOpen >= 0 ? text.IndexOf("stream", dictOpen, endObjIdx - dictOpen, StringComparison.Ordinal) : -1;
            int endStreamKw = streamKw >= 0 ? text.LastIndexOf("endstream", endObjIdx, endObjIdx - streamKw, StringComparison.Ordinal) : -1;

            if (streamKw > 0 && endStreamKw > streamKw)
            {
                // Verify 'stream' follows the top-level dictionary closing >> cleanly
                int betweenEnd = streamKw;
                string dictHeader = text[contentStart..betweenEnd].TrimEnd();
                if (dictHeader.EndsWith(">>", StringComparison.Ordinal))
                {
                    int payloadStart = streamKw + "stream".Length;
                    if (payloadStart < raw.Length && raw[payloadStart] == '\r') payloadStart++;
                    if (payloadStart < raw.Length && raw[payloadStart] == '\n') payloadStart++;

                    int declaredLen = TryExtractStreamLength(dictHeader);
                    int payloadEnd;
                    if (declaredLen >= 0 && payloadStart + declaredLen <= endStreamKw)
                    {
                        payloadEnd = payloadStart + declaredLen;
                    }
                    else
                    {
                        payloadEnd = endStreamKw;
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

    private static int TryExtractStreamLength(string dict)
    {
        var m = Regex.Match(dict, @"/Length\s+(\d+)(?!\s+\d+\s+R)\b");
        return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int len)
            ? len
            : -1;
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

                    byte[] objHead = Encoding.ASCII.GetBytes($"{kv.Key} {kv.Value.Gen} obj\n");
                    ms.Write(objHead);
                    ms.Write(kv.Value.Body);
                    if (kv.Value.IsStream && kv.Value.StreamData is { } streamData)
                    {
                        ms.Write("\nstream\n"u8);
                        ms.Write(streamData);
                        ms.Write("\nendstream\nendobj\n"u8);
                    }
                    else
                    {
                        ms.Write("\nendobj\n"u8);
                    }
                }

                long xrefPos = ms.Position;
                var sb = new StringBuilder();
                sb.Append("xref\n0 ").Append(maxObj + 1).Append('\n');
                sb.Append("0000000000 65535 f \n");
                for (int i = 1; i <= maxObj; i++)
                {
                    if (offsets[i] > 0)
                        sb.Append(offsets[i].ToString("D10", CultureInfo.InvariantCulture))
                          .Append(' ')
                          .Append(gens[i].ToString("D5", CultureInfo.InvariantCulture))
                          .Append(" n \n");
                    else
                        sb.Append("0000000000 65535 f \n");
                }

                string idHex = Convert.ToHexString(fileId).ToLowerInvariant();
                sb.Append("trailer\n<< /Size ").Append(maxObj + 1)
                  .Append(" /Root ").Append(rootRef);
                if (encryptObjNum.HasValue)
                    sb.Append(" /Encrypt ").Append(encryptObjNum.Value).Append(" 0 R");
                sb.Append(" /ID [<").Append(idHex).Append("><").Append(idHex).Append(">] >>\n")
                  .Append("startxref\n").Append(xrefPos.ToString(CultureInfo.InvariantCulture)).Append("\n%%EOF\n");

                byte[] tail = Encoding.ASCII.GetBytes(sb.ToString());
                ms.Write(tail);
            }

            File.Move(tmp, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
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

    private static byte[] PadPassword(string password)
    {
        byte[] raw = Encoding.Latin1.GetBytes(password ?? string.Empty);
        byte[] result = new byte[32];
        int copyLen = Math.Min(raw.Length, 32);
        Buffer.BlockCopy(raw, 0, result, 0, copyLen);
        if (copyLen < 32)
            Buffer.BlockCopy(PasswordPadding, 0, result, copyLen, 32 - copyLen);
        return result;
    }

    private static byte[] ComputeOwnerKey(string userPassword, string ownerPassword)
    {
        byte[] digest = MD5.HashData(PadPassword(ownerPassword));
        for (int i = 0; i < 50; i++)
            digest = MD5.HashData(digest);

        byte[] rc4Key = digest[..16];
        byte[] result = Rc4(rc4Key, PadPassword(userPassword));
        byte[] tweakedKey = new byte[16];
        for (int i = 1; i <= 19; i++)
        {
            for (int j = 0; j < 16; j++)
                tweakedKey[j] = (byte)(rc4Key[j] ^ i);
            result = Rc4(tweakedKey, result);
        }
        return result;
    }

    private static byte[] ComputeFileEncryptionKey(
        string userPassword,
        byte[] ownerKey,
        int permissions,
        byte[] fileId,
        bool encryptMetadata) =>
        ComputeFileEncryptionKeyFromPadded(PadPassword(userPassword), ownerKey, permissions, fileId, encryptMetadata);

    private static byte[] ComputeFileEncryptionKeyFromPadded(
        byte[] paddedUser,
        byte[] ownerKey,
        int permissions,
        byte[] fileId,
        bool encryptMetadata)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        hasher.AppendData(paddedUser);
        hasher.AppendData(ownerKey);
        hasher.AppendData(BitConverter.GetBytes(permissions));
        hasher.AppendData(fileId);
        if (!encryptMetadata)
            hasher.AppendData([0xFF, 0xFF, 0xFF, 0xFF]);

        byte[] digest = hasher.GetHashAndReset();
        for (int i = 0; i < 50; i++)
            digest = MD5.HashData(digest.AsSpan(0, 16));
        return digest[..16];
    }

    private static byte[] ComputeUserKey(byte[] fileKey, byte[] fileId)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        hasher.AppendData(PasswordPadding);
        hasher.AppendData(fileId);
        byte[] digest = hasher.GetHashAndReset();

        byte[] value = Rc4(fileKey, digest);
        byte[] tweakedKey = new byte[16];
        for (int i = 1; i <= 19; i++)
        {
            for (int j = 0; j < 16; j++)
                tweakedKey[j] = (byte)(fileKey[j] ^ i);
            value = Rc4(tweakedKey, value);
        }

        byte[] u = new byte[32];
        Buffer.BlockCopy(value, 0, u, 0, 16);
        return u;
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
            throw new InvalidDataException("Fluxo criptografado inválido para o anexo.");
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

    private static byte[] Rc4(byte[] key, byte[] data)
    {
        byte[] s = new byte[256];
        for (int i = 0; i < 256; i++) s[i] = (byte)i;
        int j = 0;
        for (int i = 0; i < 256; i++)
        {
            j = (j + s[i] + key[i % key.Length]) & 0xFF;
            (s[i], s[j]) = (s[j], s[i]);
        }

        byte[] output = new byte[data.Length];
        int x = 0, y = 0;
        for (int k = 0; k < data.Length; k++)
        {
            x = (x + 1) & 0xFF;
            y = (y + s[x]) & 0xFF;
            (s[x], s[y]) = (s[y], s[x]);
            output[k] = (byte)(data[k] ^ s[(s[x] + s[y]) & 0xFF]);
        }
        return output;
    }
}
