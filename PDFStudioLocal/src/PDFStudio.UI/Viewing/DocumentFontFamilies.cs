using System.IO;
using System.Text;
using System.Windows.Media;
using PDFStudio.Analysis;
using PDFStudio.DocumentModel;

namespace PDFStudio.UI.Viewing;

internal sealed class DocumentFontFamilies : IDisposable
{
    private readonly Dictionary<(string, long, int, string?), Task<FontFamily?>> _loaded = [];
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "pdfstudio-fonts-" + Guid.NewGuid().ToString("N"));
    private bool _disposed;
    private readonly Dictionary<(string, long, int, string?), string?> _originals = [];

    public string? OriginalFontFile(string source, TextObject text)
    {
        if (text.Font is not { EmbeddedFileKey: "FontFile2", EmbeddedStreamNumber: > 0 } font) return null;
        lock (_originals)
        {
            if (_disposed) return null;
            var key = (source, font.EmbeddedStreamNumber, font.EmbeddedStreamGeneration, font.Reference);
            if (_originals.TryGetValue(key, out var file)) return file;
            try
            {
                if (PdfEmbeddedTypeface.Read(source, font) is { } bytes &&
                    (font.Encoding != "Identity-H" || PdfEmbeddedTypeface.Read(source, font, forTyping: true) is { } typing &&
                     bytes.AsSpan().SequenceEqual(typing)))
                {
                    Directory.CreateDirectory(_directory);
                    file = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".ttf");
                    File.WriteAllBytes(file, bytes);
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                Serilog.Log.Debug(ex, "Fonte original indisponível para a composição.");
                file = null;
            }
            return _originals[key] = file;
        }
    }

    public async Task<FontFamily?> FindAsync(string source, TextObject text)
    {
        if (_disposed || text.CurrentFontFamily is not null || text.Font is not { EmbeddedStreamNumber: > 0 } font) return null;
        var key = (source, font.EmbeddedStreamNumber, font.EmbeddedStreamGeneration, font.Reference);
        if (!_loaded.TryGetValue(key, out var task))
            _loaded[key] = task = Task.Run(() => Load(source, font));
        var family = await task;
        if (_disposed || family is null) return null;
        // Some PDF subsets only have a CID map. Feeding ordinary Unicode to such
        // a font displays missing glyphs even though the PDF itself renders correctly.
        try
        {
            return family.GetTypefaces().Any(t => t.TryGetGlyphTypeface(out var face) &&
                text.CurrentText.EnumerateRunes().All(r => Rune.IsWhiteSpace(r) ||
                    face.CharacterToGlyphMap.TryGetValue(r.Value, out ushort glyph) && glyph != 0)) ? family : null;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            Serilog.Log.Debug(ex, "Mapa de caracteres indisponível para {Fonte}.", font.BaseFont);
            return null;
        }
    }

    private FontFamily? Load(string source, FontInfo font)
    {
        try
        {
            var bytes = PdfEmbeddedTypeface.Read(source, font, forTyping: true);
            if (bytes is null) return null;
            var folder = Directory.CreateDirectory(Path.Combine(_directory, Guid.NewGuid().ToString("N"))).FullName;
            File.WriteAllBytes(Path.Combine(folder, bytes.AsSpan(0, 4).SequenceEqual("OTTO"u8) ? "original.otf" : "original.ttf"), bytes);
            return Fonts.GetFontFamilies(new Uri(folder + Path.DirectorySeparatorChar)).FirstOrDefault();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Serilog.Log.Debug(ex, "Não foi possível carregar a fonte de digitação {Fonte}.", font.BaseFont);
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var readers = _loaded.Values.ToArray();
        _loaded.Clear();
        _ = Task.WhenAll(readers).ContinueWith(_ =>
        {
            try { if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true); }
            catch (IOException ex) { Serilog.Log.Debug(ex, "A pasta das fontes em uso não pôde ser liberada."); }
            catch (UnauthorizedAccessException ex) { Serilog.Log.Debug(ex, "A pasta das fontes em uso não pôde ser liberada."); }
        }, TaskScheduler.Default);
    }
}
