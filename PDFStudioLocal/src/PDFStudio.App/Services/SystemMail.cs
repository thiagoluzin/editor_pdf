using System.IO;
using System.Runtime.InteropServices;

namespace PDFStudio.App.Services;

internal static class SystemMail
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct Attachment
    {
        public uint Reserved, Flags, Position;
        public string Path, Name;
        public nint FileType;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct Message
    {
        public uint Reserved;
        public string Subject;
        public nint Note, MessageType, Date, Conversation;
        public uint Flags;
        public nint Originator;
        public uint RecipientCount;
        public nint Recipients;
        public uint FileCount;
        public nint Files;
    }

    internal delegate uint SendMail(nuint session, nint owner, ref Message message, uint flags, uint reserved);
    [DllImport("mapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint MAPISendMailW(nuint session, nint owner, ref Message message, uint flags, uint reserved);

    internal static bool Compose(nint owner, string path, string name, SendMail? open = null)
    {
        var file = new Attachment { Path = Path.GetFullPath(path), Name = name, Position = uint.MaxValue };
        var ptr = Marshal.AllocHGlobal(Marshal.SizeOf<Attachment>());
        try
        {
            Marshal.StructureToPtr(file, ptr, false);
            try
            {
                var message = new Message { Subject = name, FileCount = 1, Files = ptr };
                const uint dialog = 0x8;
                uint result = (open ?? MAPISendMailW)(0, owner, ref message, dialog, 0);
                return result switch
                {
                    0 => true, 1 => false,
                    _ => throw new IOException($"O aplicativo de e-mail retornou o código {result}. Configure um cliente MAPI no Windows ou use “Salvar rascunho no computador”.")
                };
            }
            finally { Marshal.DestroyStructure<Attachment>(ptr); }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            throw new IOException("O cliente de e-mail do Windows está indisponível. Use “Salvar rascunho no computador”.", ex);
        }
        finally { Marshal.FreeHGlobal(ptr); }
    }
}
