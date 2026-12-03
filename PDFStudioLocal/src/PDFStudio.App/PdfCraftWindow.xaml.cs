using System.ComponentModel;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace PDFStudio.App;

public partial class PdfCraftWindow : Window
{
    private const string Host = "pdfcraft.localhost";
    private const string Release = "pdfcraft-web-0.21.1";
    private readonly string? _source;
    private readonly string? _documentPath;
    private readonly HashSet<string> _openPaths;
    private readonly Func<string, string?> _pickOutput;
    private readonly bool _testControls;
    private FileStream? _input;
    private bool _dirty, _writing, _started, _closed;
    private int _pending;
    public string? SavedPdf { get; private set; }

    internal PdfCraftWindow(string? source, IEnumerable<string> openPaths,
        Func<string, string?>? pickOutput = null, bool testControls = false, string? documentPath = null)
    {
        InitializeComponent();
        _source = source;
        _documentPath = documentPath ?? source;
        _openPaths = openPaths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(Path.GetFullPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        _pickOutput = pickOutput ?? PickOutput;
        _testControls = testControls;
        Loaded += Start;
        Closed += (_, _) => { _closed = true; Browser.Dispose(); _input?.Dispose(); };
    }

    private async void Start(object sender, RoutedEventArgs args)
    {
        try
        {
            var folder = FindAssets();
            var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PDFStudioLocal", "WebView2");
            var environment = await CoreWebView2Environment.CreateAsync(SelectBrowser(folder), profile);
            if (_closed) return;
            await Browser.EnsureCoreWebView2Async(environment);
            if (_closed) return;
            var core = Browser.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            var html = File.ReadAllText(Path.Combine(folder, "index.html"))
                .Replace("</body>", "<script src='/bridge.js'></script></body>", StringComparison.Ordinal);
            var bridge = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "PdfCraftBridge.js"));
            var assets = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .ToDictionary(p => "/" + Path.GetRelativePath(folder, p).Replace(Path.DirectorySeparatorChar, '/'), p => p);
            core.WebResourceRequested += (s, e) => Serve(e, html, bridge, assets);
            core.NavigationCompleted += (_, e) =>
            {
                if (!e.IsSuccess) Status.Text = $"Falha ao carregar a interface local ({e.WebErrorStatus}).";
            };
            core.WebMessageReceived += OnMessage;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.NavigationStarting += (_, e) =>
            {
                if (_started || !Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || uri.Host != Host)
                    e.Cancel = true;
                else _started = true;
            };
            core.ProcessFailed += (_, e) => Status.Text = $"O PdfCraft foi interrompido ({e.ProcessFailedKind}).";
            core.Navigate($"https://{Host}/index.html" + (_testControls ? "?control" : ""));
        }
        catch (Exception ex) { if (!_closed) Status.Text = $"Não foi possível abrir o PdfCraft. {ex.Message}"; }
    }

    private static string? SelectBrowser(string assets)
    {
        var runtime = Path.Combine(Path.GetDirectoryName(assets)!, "webview2",
            "Microsoft.WebView2.FixedVersionRuntime.158.0.4370.33.x64");
        if (!File.Exists(Path.Combine(runtime, "msedgewebview2.exe"))) return null;
        try
        {
            var system = CoreWebView2Environment.GetAvailableBrowserVersionString();
            if (CoreWebView2Environment.CompareBrowserVersions(system, "158.0.4370.33") >= 0) return null;
        }
        catch (WebView2RuntimeNotFoundException) { }

        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            var directory = new DirectoryInfo(runtime);
            var acl = directory.GetAccessControl();
            var read = System.Security.AccessControl.FileSystemRights.ReadAndExecute;
            var inherit = System.Security.AccessControl.InheritanceFlags.ContainerInherit |
                System.Security.AccessControl.InheritanceFlags.ObjectInherit;
            foreach (string sid in new[] { "S-1-15-2-1", "S-1-15-2-2" })
                acl.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                    new System.Security.Principal.SecurityIdentifier(sid), read, inherit,
                    System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
            directory.SetAccessControl(acl);
        }
        return runtime;
    }

    private static string FindAssets()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var folder = Path.Combine(dir.FullName, "native", Release);
            if (File.Exists(Path.Combine(folder, "index.html"))) return folder;
        }
        throw new FileNotFoundException("Distribuição local do PdfCraft ausente.");
    }

    private async void Serve(CoreWebView2WebResourceRequestedEventArgs e, string html, byte[] bridge, IReadOnlyDictionary<string, string> assets)
    {
        var uri = new Uri(e.Request.Uri);
        var env = Browser.CoreWebView2.Environment;
        if (uri.Scheme is "blob" or "data" or "about") return;
        var deferral = e.GetDeferral();
        try
        {
            if (uri.Scheme != "https" || uri.Host != Host)
                Respond(403, null);
            else if (uri.AbsolutePath == "/index.html")
                Respond(200, new MemoryStream(Encoding.UTF8.GetBytes(html)), "text/html; charset=utf-8");
            else if (uri.AbsolutePath == "/bridge.js")
                Respond(200, new MemoryStream(bridge), "text/javascript");
            else if (uri.AbsolutePath == "/session/document" && e.Request.Method == "GET")
            {
                if (_source is null) Respond(204, null);
                else if (new FileInfo(_source).Length > 512L * 1024 * 1024)
                {
                    Status.Text = "Este modo aceita arquivos de até 512 MB.";
                    Respond(413, null);
                }
                else
                {
                    _input?.Dispose();
                    _input = File.Open(_source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    Respond(200, _input, "application/pdf", "X-File-Name: " + Uri.EscapeDataString(Path.GetFileName(_documentPath!)) + "\r\n");
                }
            }
            else if (uri.AbsolutePath == "/session/save" && e.Request.Method == "POST")
            {
                if (_writing) { Respond(409, null); return; }
                _writing = true;
                try
                {
                    // Show the modal file picker after leaving WebView2's event callback.
                    await System.Windows.Threading.Dispatcher.Yield();
                    var name = System.Web.HttpUtility.ParseQueryString(uri.Query)["name"];
                    var suggested = Path.GetFileName(name ?? "documento.pdf");
                    var path = _pickOutput(suggested);
                    if (path is null) { Status.Text = "Salvamento cancelado. O documento continua aberto."; Respond(409, null); return; }
                    path = Path.GetFullPath(path);
                    if (_openPaths.Contains(path))
                    {
                        Status.Text = "Este arquivo está aberto no PDF Studio. Escolha outro nome para a cópia.";
                        Respond(409, null); return;
                    }
                    using var body = e.Request.Content ?? throw new IOException("O editor não entregou o arquivo.");
                    var temp = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.tmp");
                    try
                    {
                        await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            await body.CopyToAsync(file);
                            if (file.Length == 0) throw new IOException("O arquivo recebido está vazio.");
                        }
                        File.Move(temp, path, true);
                    }
                    finally { if (File.Exists(temp)) File.Delete(temp); }
                    if (Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase)) SavedPdf = path;
                    Status.Text = $"Salvo em {path}";
                    Respond(200, null);
                }
                finally { _writing = false; }
            }
            else if (e.Request.Method == "GET" && assets.TryGetValue(uri.AbsolutePath, out var path))
            {
                var type = Path.GetExtension(path) switch { ".js" => "text/javascript", ".wasm" => "application/wasm",
                    ".txt" or ".md" => "text/plain", _ => "application/octet-stream" };
                Respond(200, File.OpenRead(path), type);
            }
            else Respond(404, null);
        }
        catch (Exception ex)
        {
            Status.Text = ex.Message;
            Respond(500, null);
        }
        finally { deferral.Complete(); }

        void Respond(int status, Stream? body, string type = "text/plain", string extra = "") =>
            e.Response = env.CreateWebResourceResponse(body, status, status < 400 ? "OK" : "Error",
                $"Content-Type: {type}\r\nCache-Control: no-store\r\n{extra}");
    }

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!Uri.TryCreate(e.Source, UriKind.Absolute, out var source) || source.Host != Host) return;
        using var json = JsonDocument.Parse(e.WebMessageAsJson);
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var type)
            || !root.TryGetProperty("value", out var value)) return;
        switch (type.GetString())
        {
            case "ready": Status.Text = ""; break;
            case "dirty": _dirty = value.GetBoolean(); break;
            case "pending":
                _pending = value.GetInt32();
                Retry.Visibility = _pending == 0 ? Visibility.Collapsed : Visibility.Visible;
                break;
            case "error": Status.Text = value.GetString(); break;
        }
    }

    private string? PickOutput(string name)
    {
        var safe = string.Concat(name.Split(Path.GetInvalidFileNameChars()));
        if (string.IsNullOrWhiteSpace(safe)) safe = "documento.pdf";
        var picker = new SaveFileDialog { FileName = safe, OverwritePrompt = true };
        if (_documentPath is not null)
        {
            picker.InitialDirectory = Path.GetDirectoryName(_documentPath);
            if (string.Equals(safe, Path.GetFileName(_documentPath), StringComparison.OrdinalIgnoreCase))
                picker.FileName = Path.GetFileNameWithoutExtension(safe) + "-editado" + Path.GetExtension(safe);
        }
        return picker.ShowDialog(this) == true ? picker.FileName : null;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_writing) e.Cancel = true;
        else if ((_dirty || _pending != 0) && MessageBox.Show(this,
            "Há alterações sem salvar no PdfCraft. Descartar e voltar ao PDF Studio?",
            "Fechar PdfCraft", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            e.Cancel = true;
        base.OnClosing(e);
    }

    private void RetryClick(object sender, RoutedEventArgs e) => Browser.CoreWebView2?.PostWebMessageAsString("retry");
    private void ReturnClick(object sender, RoutedEventArgs e) => Close();
}
