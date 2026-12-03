using System.Globalization;
using System.IO;
using System.Windows;
using PDFStudio.Core.Forms;
using PDFStudio.Core.JavaScript;

namespace PDFStudio.App;

public partial class JavaScriptDebuggerWindow : Window
{
    private readonly string _source;
    private readonly string? _folderJsPath;
    private readonly PdfJavaScriptEngine _engine = new();
    private readonly PdfJavaScriptContext _context = new();

    internal PdfJavaScriptContext CurrentContext => _context;

    internal JavaScriptDebuggerWindow(string source, string? folderJsPath = null)
    {
        InitializeComponent();
        _source = source;
        _folderJsPath = folderJsPath;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * 0.94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * 0.90);

        LoadDocumentContext();
        ScriptEditor.Text = "console.println('Documento carregado: ' + this.numPages + ' página(s).');";
    }

    private void LoadDocumentContext()
    {
        try
        {
            var fields = AcroFormEngine.ReadFields(_source);
            foreach (var f in fields)
            {
                if (!string.IsNullOrWhiteSpace(f.Name) && !_context.Fields.ContainsKey(f.Name))
                {
                    _context.Fields[f.Name] = f.Value ?? string.Empty;
                    _context.FieldReadOnly[f.Name] = f.IsReadOnly;
                }
            }
            if (fields.Count > 0)
                _context.NumPages = fields.Max(f => f.PageIndex) + 1;
        }
        catch
        {
        }

        if (!string.IsNullOrEmpty(_folderJsPath) || Directory.Exists(FolderLevelJavaScriptLoader.DefaultFolderPath))
            FolderLevelJavaScriptLoader.ExecuteFolderScripts(_engine, _context, _folderJsPath);

        RefreshViews();
    }

    private void RunClick(object sender, RoutedEventArgs e) => ExecuteCurrentScript(startLine: 1, ignoreBreakpoints: false);

    private void ContinueClick(object sender, RoutedEventArgs e)
    {
        int resumeLine = _context.PausedLine ?? 1;
        ExecuteCurrentScript(startLine: resumeLine, ignoreBreakpoints: true);
    }

    internal void ExecuteCurrentScript(int startLine = 1, bool ignoreBreakpoints = false)
    {
        _context.Breakpoints.Clear();
        if (int.TryParse(BreakpointLineBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int bp) && bp > 0)
            _context.Breakpoints.Add(bp);

        var result = _engine.Execute(ScriptEditor.Text ?? string.Empty, _context, startLine, ignoreBreakpoints);
        StepContinueButton.IsEnabled = result.HitBreakpoint;

        if (!result.Success)
            StatusText.Text = $"Erro na linha {result.ErrorLine}: {result.ErrorMessage}";
        else if (result.HitBreakpoint)
            StatusText.Text = $"Pausado no breakpoint da linha {result.BreakpointLine}. Clique em Continuar para prosseguir.";
        else
            StatusText.Text = $"Execução concluída ({result.Trace.Count} passo(s)).";

        RefreshViews();
    }

    private void ClearConsoleClick(object sender, RoutedEventArgs e)
    {
        _context.ConsoleLines.Clear();
        _context.Alerts.Clear();
        _context.Trace.Clear();
        RefreshViews();
        StatusText.Text = "Console limpo.";
    }

    private void RefreshViews()
    {
        var lines = new List<string>(_context.ConsoleLines);
        foreach (var alert in _context.Alerts)
            lines.Add($"[ALERTA] {alert}");
        ConsoleOutput.Text = string.Join(Environment.NewLine, lines);

        FieldsList.ItemsSource = _context.Fields
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => $"{kv.Key} = {kv.Value}")
            .ToArray();

        TraceList.ItemsSource = _context.Trace
            .Select(t => t.ResultPreview is null
                ? $"L{t.Line}: {t.Statement}"
                : $"L{t.Line}: {t.Statement}  =>  {t.ResultPreview}")
            .ToArray();
    }
}
