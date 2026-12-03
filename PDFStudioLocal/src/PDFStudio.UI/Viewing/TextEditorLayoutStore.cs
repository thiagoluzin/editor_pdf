using System.IO;
using System.Text.Json;
using System.Windows;
using PDFStudio.Core;

namespace PDFStudio.UI.Viewing;

internal sealed class TextEditorLayoutStore(string folder)
{
    internal static TextEditorLayoutStore Default { get; } = new(Path.Combine(AppPaths.LocalAppDataRoot, "text-editor"));
    internal bool ReadOpenExpanded() => Read("open-expanded") is [1];
    internal void WriteOpenExpanded(bool expanded) => Write("open-expanded", [expanded ? 1 : 0]);
    internal double ReadScale()
    {
        var values = Read("zoom");
        return values is [>= .75 and <= 3] ? values[0] : 1;
    }
    internal void WriteScale(double scale) => Write("zoom", [scale]);
    internal Size? ReadSize(bool expanded)
    {
        var values = Read(expanded ? "window" : "panel");
        if (values is not [var width, var height] || !double.IsFinite(width) || !double.IsFinite(height)) return null;
        if (width < (expanded ? 320 : 300) || height < (expanded ? 235 : 185)) return null;
        return new Size(width, height);
    }
    internal void WriteSize(bool expanded, Size size) => Write(expanded ? "window" : "panel", [size.Width, size.Height]);

    private double[]? Read(string name)
    {
        try { return JsonSerializer.Deserialize<double[]>(File.ReadAllBytes(Path.Combine(folder, name + ".json"))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private void Write(string name, double[] values)
    {
        var path = Path.Combine(folder, name + ".json");
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(folder);
            try
            {
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(values));
                File.Move(temp, path, true);
            }
            finally { File.Delete(temp); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Serilog.Log.Debug(ex, "Preferência de tamanho do editor de texto indisponível."); }
    }
}
