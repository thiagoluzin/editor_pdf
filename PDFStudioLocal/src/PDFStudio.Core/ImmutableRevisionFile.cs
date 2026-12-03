using System.Runtime.InteropServices;

namespace PDFStudio.Core;

public static class ImmutableRevisionFile
{
    // The caller owns the source and will never modify its contents in place.
    public static bool TryLink(string source, string destination) =>
        OperatingSystem.IsWindows() && CreateHardLink(destination, source, IntPtr.Zero);

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode)]
    private static extern bool CreateHardLink(string link, string existing, IntPtr reserved);
}
