using System.IO;
using System.Text;

namespace PDFStudio.App.Services;

internal static class PdfEmailDraft
{
    internal static async Task SaveAsync(string destination, string pdfPath, string attachmentName)
    {
        destination = Path.GetFullPath(destination);
        if (!string.Equals(Path.GetExtension(destination), ".eml", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um arquivo com extensão .eml para o rascunho.");
        var stage = Path.Combine(Path.GetDirectoryName(destination)!, $".pdfstudio-{Guid.NewGuid():N}.tmp");
        var boundary = "pdfstudio-" + Guid.NewGuid().ToString("N");
        string name = Path.GetFileName(attachmentName);
        try
        {
            await using (var input = File.OpenRead(pdfPath))
            await using (var output = new StreamWriter(stage, false, Encoding.ASCII) { NewLine = "\r\n" })
            {
                await output.WriteLineAsync("X-Unsent: 1");
                await output.WriteLineAsync("Subject: Documento PDF");
                await output.WriteLineAsync("MIME-Version: 1.0");
                await output.WriteLineAsync($"Content-Type: multipart/mixed; boundary=\"{boundary}\"");
                await output.WriteLineAsync();
                await output.WriteLineAsync("--" + boundary);
                await output.WriteLineAsync("Content-Type: text/plain; charset=UTF-8");
                await output.WriteLineAsync();
                await output.WriteLineAsync();
                await output.WriteLineAsync("--" + boundary);
                await output.WriteLineAsync("Content-Type: application/pdf");
                await output.WriteLineAsync("Content-Transfer-Encoding: base64");
                await output.WriteLineAsync("Content-Disposition: attachment;");
                if (name.All(c => c is >= ' ' and <= '~' && c != '"' && c != '\\'))
                    await output.WriteLineAsync($" filename=\"{name}\"");
                else
                {
                    var utf8 = Encoding.UTF8.GetBytes(name);
                    for (int offset = 0; offset < utf8.Length; offset += 16)
                    {
                        var part = string.Concat(utf8.Skip(offset).Take(16).Select(b => $"%{b:X2}"));
                        string end = offset + 16 < utf8.Length ? ";" : "";
                        await output.WriteLineAsync($" filename*{offset / 16}*={(offset == 0 ? "UTF-8''" : "")}{part}{end}");
                    }
                }
                await output.WriteLineAsync();
                // 57 bytes encode to one MIME line of 76 characters.
                var buffer = new byte[57 * 512];
                int read;
                while ((read = await input.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false)) > 0)
                    await output.WriteLineAsync(Convert.ToBase64String(buffer, 0, read, Base64FormattingOptions.InsertLineBreaks));
                await output.WriteLineAsync("--" + boundary + "--");
            }
            File.Move(stage, destination, true);
        }
        finally { File.Delete(stage); }
    }
}
