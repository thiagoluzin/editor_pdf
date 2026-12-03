namespace PDFStudio.Core.Pdf;

public static class ColorSeparations
{
    public static Task RenderPageAsync(string pdf, string folder, int page, double longestSidePoints, CancellationToken token,
        bool overprint = true)
    {
        if (page < 1) throw new ArgumentOutOfRangeException(nameof(page));
        if (!double.IsFinite(longestSidePoints) || longestSidePoints <= 0) throw new InvalidDataException("Dimensão de página inválida.");
        var dpi = Math.Min(120, 72 * 1400 / longestSidePoints).ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
        return GhostscriptRunner.RunAsync(folder, ["-sDEVICE=tiffsep", overprint ? "-dOverprint=/enable" : "-dOverprint=/disable", "-dUseCropBox", "-r" + dpi,
            $"-dFirstPage={page}", $"-dLastPage={page}", "-sOutputFile=prova.tif", "-f", Path.GetFullPath(pdf)], token);
    }

    public static IReadOnlyList<int> Resolutions { get; } = Array.AsReadOnly(new[] { 150, 300, 600 });

    public static async Task<string> ExportAsync(string pdf, string parent, string documentName, int dpi,
        CancellationToken cancellationToken = default)
    {
        if (!Resolutions.Contains(dpi)) throw new ArgumentOutOfRangeException(nameof(dpi));
        var root = new DirectoryInfo(parent);
        if (!root.Exists) throw new DirectoryNotFoundException(root.FullName);
        var input = Path.GetFullPath(pdf);
        var stage = root.CreateSubdirectory(".pdfstudio-" + Guid.NewGuid().ToString("N"));
        try
        {
            await GhostscriptRunner.RunAsync(stage.FullName, ["-sDEVICE=tiffsep", $"-r{dpi}",
                "-sOutputFile=pagina-%04d.tif", "-f", input], cancellationToken).ConfigureAwait(false);
            if (!File.Exists(Path.Combine(stage.FullName, "pagina-0001.tif")))
                throw new IOException("Nenhuma chapa foi gravada.");
            var name = "Separações - " + Path.GetFileNameWithoutExtension(documentName);
            for (var n = 1; ; n++)
            {
                var dest = Path.Combine(root.FullName, n == 1 ? name : $"{name} ({n})");
                try { Directory.Move(stage.FullName, dest); return dest; }
                catch (IOException) when (Directory.Exists(dest) || File.Exists(dest)) { }
            }
        }
        finally
        {
            if (Directory.Exists(stage.FullName)) Directory.Delete(stage.FullName, recursive: true);
        }
    }
}
