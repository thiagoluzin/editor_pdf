using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PDFStudio.Core.Editing;

public sealed class DocumentConflictException(string message, Exception? inner = null) : IOException(message, inner);

/// <summary>
/// Windows publication: deny external writes/deletes while comparing content and
/// preparing the result. Rename the protected old file by its own handle, then
/// install with no-overwrite semantics. A competing creation is never overwritten;
/// the old revision remains recoverable in the backup if restoration cannot win.
/// </summary>
internal sealed class ProtectedPdfPublication : IDisposable
{
    private readonly string _destination;
    private readonly FileStream? _protected;
    private readonly string? _previousSha256;

    public ProtectedPdfPublication(string destination, string? expectedSha256)
    {
        _destination = destination;
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Protected PDF publication requires Windows.");
        try { _protected = OpenProtected(destination); }
        catch (FileNotFoundException) when (expectedSha256 is null) { return; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DocumentConflictException("O destino mudou ou não permite proteção de escrita. Preserve as edições usando Salvar como em outro arquivo.", ex);
        }
        try
        {
            _previousSha256 = PublicationRecovery.Hash(_protected);
            if (expectedSha256 is not null && _previousSha256 != expectedSha256)
                throw new DocumentConflictException("O PDF foi alterado por outro programa. Use Salvar como para gravar as edições sobre a revisão aberta, ou recarregue o documento.");
        }
        catch { _protected.Dispose(); throw; }
    }

    public void Publish(string staged, string id, PublicationRecovery recovery, Action? beforeInstall,
        Action<PublicationCheckpoint>? checkpoint)
    {
        using (var flush = new FileStream(staged, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
            flush.Flush(flushToDisk: true);
        using var stagedProtection = OpenProtected(staged);
        var backup = Path.Combine(Path.GetDirectoryName(_destination)!, $".pdfstudio-backup-{id}.pdf");
        var record = new PublicationRecord(1, id, _destination, staged, backup,
            _previousSha256, PublicationRecovery.Hash(stagedProtection));
        using var journal = recovery.Record(record);
        checkpoint?.Invoke(PublicationCheckpoint.Prepared);
        if (_protected is not null) Rename(_protected.SafeFileHandle, backup);
        checkpoint?.Invoke(PublicationCheckpoint.BackupCreated);
        try
        {
            beforeInstall?.Invoke();
            checkpoint?.Invoke(PublicationCheckpoint.BeforeInstall);
            Rename(stagedProtection.SafeFileHandle, _destination);
        }
        catch (Exception error)
        {
            try { if (_protected is not null) Rename(_protected.SafeFileHandle, _destination); }
            catch (IOException)
            {
                throw new DocumentConflictException($"O destino foi ocupado durante a publicação. A revisão anterior foi preservada em {backup}.", error);
            }
            // A handled failure successfully rolled back. Edits remain in the live
            // session; the durable intent is needed only if cleanup cannot finish.
            try
            {
                MarkForDeletion(stagedProtection.SafeFileHandle);
                MarkForDeletion(journal.SafeFileHandle);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            { Serilog.Log.Warning(cleanup, "Restauração concluída; registro preservado em {Registro}.", journal.Name); }
            throw;
        }
        checkpoint?.Invoke(PublicationCheckpoint.Installed);
        _protected?.Dispose();
        // Publication is complete. A cleanup failure leaves a durable record;
        // the next startup can retry without claiming that the save failed.
        try
        {
            if (PublicationRecovery.CleanupOwned(record))
            {
                MarkForDeletion(journal.SafeFileHandle);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Serilog.Log.Warning(ex, "Publicação concluída; limpeza pendente em {Registro}.", journal.Name); }
    }

    internal static FileStream OpenProtected(string path)
    {
        var handle = CreateFileW(path, 0x80010000, 1, IntPtr.Zero, 3, 0x00200080, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            if (error == 2) throw new FileNotFoundException("Arquivo não encontrado.", path);
            if (error == 5) throw new UnauthorizedAccessException($"Sem permissão para proteger {path}.");
            throw new IOException($"Não foi possível proteger {path}: {new Win32Exception(error).Message}", unchecked((int)0x80070000) | error);
        }
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("O arquivo é um link; os dados foram preservados.");
            if ((attributes & FileAttributes.ReadOnly) != 0)
                throw new UnauthorizedAccessException("O arquivo é somente leitura; os dados foram preservados.");
            return new FileStream(handle, FileAccess.Read);
        }
        catch { handle.Dispose(); throw; }
    }

    internal static FileStream CreateJournal(string path)
    {
        var handle = CreateFileW(path, 0xC0010000, 1, IntPtr.Zero, 1, 0x80000080, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            if (error == 5) throw new UnauthorizedAccessException("Sem permissão para registrar a publicação.");
            throw new IOException($"Não foi possível registrar a publicação: {new Win32Exception(error).Message}", unchecked((int)0x80070000) | error);
        }
        return new FileStream(handle, FileAccess.ReadWrite);
    }

    internal static bool DeleteIfMatches(string path, string expected)
    {
        FileStream file;
        try { file = OpenProtected(path); }
        catch (FileNotFoundException) { return true; }
        using (file)
        {
            if (PublicationRecovery.Hash(file) != expected) return false;
            MarkForDeletion(file.SafeFileHandle);
            return true;
        }
    }

    internal static void MarkForDeletion(SafeFileHandle handle)
    {
        var buffer = Marshal.AllocHGlobal(4);
        try
        {
            Marshal.WriteInt32(buffer, 1);
            if (!SetFileInformationByHandle(handle, 4, buffer, 4))
                throw new IOException("Não foi possível limpar o temporário protegido.", new Win32Exception(Marshal.GetLastWin32Error()));
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    internal static void Rename(SafeFileHandle handle, string path)
    {
        var name = Encoding.Unicode.GetBytes(Path.GetFullPath(path));
        var rootOffset = IntPtr.Size == 8 ? 8 : 4;
        var lengthOffset = rootOffset + IntPtr.Size;
        var nameOffset = lengthOffset + 4;
        var buffer = Marshal.AllocHGlobal(nameOffset + name.Length + 2);
        try
        {
            Marshal.Copy(new byte[nameOffset + name.Length + 2], 0, buffer, nameOffset + name.Length + 2);
            Marshal.WriteInt32(buffer, lengthOffset, name.Length);
            Marshal.Copy(name, 0, buffer + nameOffset, name.Length);
            if (!SetFileInformationByHandle(handle, 3, buffer, (uint)(nameOffset + name.Length + 2)))
                throw new IOException("Não foi possível publicar o PDF protegido.", new Win32Exception(Marshal.GetLastWin32Error()));
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public void Dispose() => _protected?.Dispose();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass, IntPtr information, uint size);
}
