namespace PDFStudio.Core;

public static class StagedFilePublication
{
    public static void Publish(string staging, string outputDirectory, IEnumerable<string> fileNames,
        bool overwrite, CancellationToken token, ref bool preserveBackup)
    {
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory)).ToUpperInvariant();
        var key = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(directory));
        using var gate = new Mutex(false, "PDFStudioSplit-" + Convert.ToHexString(key));
        try { while (!gate.WaitOne(100)) token.ThrowIfCancellationRequested(); }
        catch (AbandonedMutexException) { /* A posse já passou para esta operação. */ }
        var published = new Stack<(string Destination, string? Backup)>();
        try
        {
            foreach (var fileName in fileNames)
            {
                token.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(fileName) || fileName is "." or ".." || Path.GetFileName(fileName) != fileName)
                    throw new ArgumentException("Nome de saída inválido.", nameof(fileNames));
                string destination = Path.Combine(outputDirectory, fileName);
                string source = Path.Combine(staging, fileName);
                string? backup = null;
                if (overwrite && File.Exists(destination))
                {
                    string backupFolder = Path.Combine(staging, "anteriores");
                    Directory.CreateDirectory(backupFolder);
                    backup = Path.Combine(backupFolder, fileName);
                    File.Replace(source, destination, backup);
                }
                else File.Move(source, destination);
                published.Push((destination, backup));
            }
        }
        catch
        {
            while (published.TryPop(out var item))
            {
                try
                {
                    if (item.Backup is null) File.Delete(item.Destination);
                    else File.Move(item.Backup, item.Destination, true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { preserveBackup = true; }
            }
            if (preserveBackup) throw new IOException($"Falha ao restaurar todas as saídas. Cópias de recuperação preservadas em {staging}.");
            throw;
        }
        finally { gate.ReleaseMutex(); }
    }
}
