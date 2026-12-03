using System.IO;
using System.Windows.Threading;
using Microsoft.Win32;
using PDFStudio.Core;

namespace PDFStudio.App.Services;

internal enum ShellThemeChoice { System, Light, Dark }

internal sealed class ShellAppearance : IDisposable
{
    private readonly string _path;
    private readonly Func<bool> _readDark;
    private readonly Dispatcher _dispatcher;
    private readonly bool _watchWindows;
    private bool _disposed;
    public ShellThemeChoice Choice { get; private set; }
    public bool Dark { get; private set; }
    public event EventHandler? Changed;

    public ShellAppearance() : this(Path.Combine(AppPaths.LocalAppDataRoot, "tema.txt"), ReadWindows, true) { }
    internal ShellAppearance(string path, Func<bool> readDark, bool watchWindows = false)
    {
        _path = path;
        _readDark = readDark;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _watchWindows = watchWindows;
        try
        {
            if (File.Exists(path) && Enum.TryParse<ShellThemeChoice>(File.ReadAllText(path).Trim(), out var mode) && Enum.IsDefined(mode))
                Choice = mode;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Serilog.Log.Debug(ex, "Falha ao ler a preferência de tema."); }
        Dark = Resolve();
        if (watchWindows) SystemEvents.UserPreferenceChanged += WindowsChanged;
    }

    private static bool ReadWindows()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is 0;
    }
    private bool Resolve() => Choice == ShellThemeChoice.Dark || Choice == ShellThemeChoice.System && _readDark();
    private void WindowsChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (!_dispatcher.HasShutdownStarted) _dispatcher.InvokeAsync(RefreshSystem);
    }
    internal void RefreshSystem()
    {
        if (_disposed || Choice != ShellThemeChoice.System) return;
        bool dark = Resolve();
        if (Dark == dark) return;
        Dark = dark;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Select(ShellThemeChoice choice)
    {
        if (_disposed || Choice == choice) return;
        Choice = choice;
        Dark = Resolve();
        var directory = Path.GetDirectoryName(Path.GetFullPath(_path))!;
        string temp = Path.Combine(directory, $"tema-{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(temp, choice.ToString());
            File.Move(temp, _path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Serilog.Log.Warning(ex, "Falha ao guardar o tema da interface."); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        Changed?.Invoke(this, EventArgs.Empty);
    }
    public void Dispose()
    {
        _disposed = true;
        if (_watchWindows) SystemEvents.UserPreferenceChanged -= WindowsChanged;
    }
}
