using Microsoft.Win32;
using System;
using System.IO;
using System.Runtime.InteropServices;

namespace PDFStudioSetup
{
    internal static class WindowsRegistration
    {
        private const string Name = "FolioForge";
        private const string Document = "FolioForge.Document";
        private const string ClassKey = @"Software\Classes\" + Document;
        private const string Choices = @"Software\Classes\.pdf\OpenWithProgids";
        private const string Capabilities = @"Software\FolioForge\Capabilities";
        private const string Registered = @"Software\RegisteredApplications";
        private const string Uninstaller = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\FolioForge";

        private static RegistryKey CurrentUser()
        {
            return RegistryKey.OpenBaseKey(RegistryHive.CurrentUser,
                Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32);
        }

        internal static void Install(string root, string version)
        {
            string application = Path.Combine(root, "PDFStudio.App.exe");
            string remove = Path.Combine(root, "Desinstalar.exe");
            string icon = "\"" + Path.Combine(root, "appicon.ico") + "\",0";
            using (RegistryKey user = CurrentUser())
            {
                using (RegistryKey key = user.CreateSubKey(ClassKey)) key.SetValue("", "Documento PDF");
                using (RegistryKey key = user.CreateSubKey(ClassKey + @"\Application"))
                    key.SetValue("ApplicationName", Name);
                using (RegistryKey key = user.CreateSubKey(ClassKey + @"\DefaultIcon")) key.SetValue("", icon);
                using (RegistryKey key = user.CreateSubKey(ClassKey + @"\shell\open\command"))
                    key.SetValue("", "\"" + application + "\" \"%1\"");
                using (RegistryKey key = user.CreateSubKey(Choices)) key.SetValue(Document, new byte[0], RegistryValueKind.None);
                using (RegistryKey key = user.CreateSubKey(Capabilities))
                {
                    key.SetValue("ApplicationName", Name);
                    key.SetValue("ApplicationDescription", "Leitura e edição local de arquivos PDF");
                    key.SetValue("ApplicationIcon", icon);
                }
                using (RegistryKey key = user.CreateSubKey(Capabilities + @"\FileAssociations")) key.SetValue(".pdf", Document);
                using (RegistryKey key = user.CreateSubKey(Registered)) key.SetValue(Name, Capabilities);
                using (RegistryKey key = user.CreateSubKey(Uninstaller))
                {
                    key.SetValue("DisplayName", Name);
                    key.SetValue("DisplayVersion", version);
                    key.SetValue("DisplayIcon", icon);
                    key.SetValue("InstallLocation", root);
                    key.SetValue("UninstallString", "\"" + remove + "\" --uninstall");
                    key.SetValue("QuietUninstallString", "\"" + remove + "\" --uninstall --silent");
                    key.SetValue("NoModify", 1);
                    key.SetValue("NoRepair", 1);
                }
            }
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
        }

        internal static bool Remove(string root)
        {
            using (RegistryKey user = CurrentUser())
            {
                using (RegistryKey key = user.OpenSubKey(Uninstaller))
                {
                    if (key == null) return true; // Legacy installations had only shortcuts.
                    if (!string.Equals(key.GetValue("InstallLocation") as string, root, StringComparison.OrdinalIgnoreCase)) return false;
                }
                user.DeleteSubKeyTree(Uninstaller, false);
                user.DeleteSubKeyTree(ClassKey, false);
                user.DeleteSubKeyTree(Capabilities, false);
                using (RegistryKey key = user.OpenSubKey(Choices, true)) if (key != null) key.DeleteValue(Document, false);
                using (RegistryKey key = user.OpenSubKey(Registered, true)) if (key != null) key.DeleteValue(Name, false);
            }
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
            return true;
        }

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int change, uint flags, IntPtr item1, IntPtr item2);
    }
}
