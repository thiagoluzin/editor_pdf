using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using PDFStudio.Core.Ai;
using PDFStudio.Core.Pdf;
using SkiaSharp;

namespace PDFStudio.Core.Printing;

public sealed record SystemPrinterInfo(
    string Name,
    string PortOrServer,
    bool IsVirtualPdfPrinter,
    bool IsDefault);

public sealed record PdfPrinterQueueConfig(
    string PrinterName,
    string SpoolDirectory,
    string OutputDirectory,
    bool DeleteProcessedSpoolFiles = false,
    bool AutoConvertEnabled = true);

public sealed record SpoolConversionResult(
    string SourceFile,
    string OutputPdf,
    string ConversionEngine,
    bool Success,
    string Message);

/// <summary>
/// Serviço local de impressora PDF virtual: lista impressoras instaladas via Windows Spooler (winspool.drv),
/// gera script PowerShell para porta/fila local "PDF Studio Local PDF Printer" e converte trabalhos
/// PostScript (.ps/.eps/.prn), imagem e texto da fila de spool em PDFs.
/// </summary>
public static class VirtualPdfPrinterService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private const uint PrinterEnumLocal = 0x00000002;
    private const uint PrinterEnumConnections = 0x00000004;

    public static string DefaultConfigPath()
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(baseDir, "PDFStudioLocal", "virtual-pdf-printer.json");
    }

    public static PdfPrinterQueueConfig DefaultConfig()
    {
        var baseDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PDFStudioLocal",
            "PdfPrinter");
        return new PdfPrinterQueueConfig(
            "PDF Studio Local PDF Printer",
            Path.Combine(baseDir, "Spool"),
            Path.Combine(baseDir, "Saida"));
    }

    public static PdfPrinterQueueConfig LoadConfig(string? configPath = null)
    {
        var path = string.IsNullOrWhiteSpace(configPath) ? DefaultConfigPath() : Path.GetFullPath(configPath);
        if (!File.Exists(path))
            return DefaultConfig();

        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            return JsonSerializer.Deserialize<PdfPrinterQueueConfig>(json, JsonOptions) ?? DefaultConfig();
        }
        catch
        {
            return DefaultConfig();
        }
    }

    public static void SaveConfig(PdfPrinterQueueConfig config, string? configPath = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        var path = string.IsNullOrWhiteSpace(configPath) ? DefaultConfigPath() : Path.GetFullPath(configPath);
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        Directory.CreateDirectory(config.SpoolDirectory);
        Directory.CreateDirectory(config.OutputDirectory);
        File.WriteAllText(path, JsonSerializer.Serialize(config, JsonOptions), Encoding.UTF8);
    }

    public static IReadOnlyList<SystemPrinterInfo> ListInstalledPrinters()
    {
        if (!OperatingSystem.IsWindows())
            return [];

        try
        {
            var defaultName = TryGetDefaultPrinterName();
            uint flags = PrinterEnumLocal | PrinterEnumConnections;
            EnumPrintersW(flags, null, 4, nint.Zero, 0, out uint needed, out _);
            if (needed == 0)
                return [];

            nint buffer = Marshal.AllocHGlobal((int)needed);
            try
            {
                if (!EnumPrintersW(flags, null, 4, buffer, needed, out _, out uint count) || count == 0)
                    return [];

                int stride = Marshal.SizeOf<PrinterInfo4>();
                var list = new List<SystemPrinterInfo>((int)count);
                for (int i = 0; i < count; i++)
                {
                    var item = Marshal.PtrToStructure<PrinterInfo4>(buffer + (i * stride));
                    var name = Marshal.PtrToStringUni(item.pPrinterName) ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var server = Marshal.PtrToStringUni(item.pServerName) ?? "Local";
                    bool isVirtual = name.Contains("PDF", StringComparison.OrdinalIgnoreCase) ||
                                     name.Contains("Ghostscript", StringComparison.OrdinalIgnoreCase) ||
                                     name.Contains("XPS", StringComparison.OrdinalIgnoreCase);
                    bool isDef = !string.IsNullOrEmpty(defaultName) &&
                                 string.Equals(name, defaultName, StringComparison.OrdinalIgnoreCase);
                    list.Add(new SystemPrinterInfo(name, string.IsNullOrWhiteSpace(server) ? "Local" : server, isVirtual, isDef));
                }
                return list;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch
        {
            return [];
        }
    }

    public static async Task<SpoolConversionResult> PrintExternalFileToPdfAsync(
        string inputFilePath,
        string outputPdfPath,
        CancellationToken ct = default)
    {
        var fullInput = Path.GetFullPath(inputFilePath);
        var fullOutput = Path.GetFullPath(outputPdfPath);
        if (!File.Exists(fullInput))
            throw new FileNotFoundException("Arquivo de entrada para impressão não encontrado.", fullInput);

        var outDir = Path.GetDirectoryName(fullOutput);
        if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);

        var ext = Path.GetExtension(fullInput).ToLowerInvariant();
        var tmpOut = fullOutput + $".{Guid.NewGuid():N}.tmp.pdf";
        try
        {
            string engine;
            if (ext is ".ps" or ".eps" or ".prn")
            {
                engine = "Ghostscript (PostScript -> PDF)";
                await GhostscriptRunner.RunAsync(
                    Path.GetDirectoryName(fullInput)!,
                    ["-sDEVICE=pdfwrite", $"-sOutputFile={tmpOut}", fullInput],
                    ct).ConfigureAwait(false);
            }
            else if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp" or ".gif")
            {
                engine = "SkiaSharp (Imagem -> PDF)";
                RenderImageToPdf(fullInput, tmpOut);
            }
            else if (ext is ".txt" or ".log" or ".csv" or ".md" or ".json" or ".xml")
            {
                engine = "SkiaSharp (Texto -> PDF)";
                RenderTextToPdf(File.ReadAllText(fullInput, Encoding.UTF8), Path.GetFileName(fullInput), tmpOut);
            }
            else if (ext == ".pdf")
            {
                engine = "Cópia PDF validada";
                File.Copy(fullInput, tmpOut, overwrite: true);
            }
            else
            {
                throw new NotSupportedException($"Formato '{ext}' não suportado pelo spooler PDF local. Imprima em PostScript (.ps/.prn), PDF, imagem ou texto.");
            }

            if (!File.Exists(tmpOut) || new FileInfo(tmpOut).Length == 0)
                throw new IOException("A conversão de impressão não gerou o PDF de saída.");

            File.Move(tmpOut, fullOutput, overwrite: true);
            return new SpoolConversionResult(fullInput, fullOutput, engine, true, "PDF gerado com sucesso pela impressora local.");
        }
        finally
        {
            if (File.Exists(tmpOut))
            {
                try { File.Delete(tmpOut); } catch { }
            }
        }
    }

    public static async Task<IReadOnlyList<SpoolConversionResult>> ProcessSpoolFolderAsync(
        PdfPrinterQueueConfig config,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        Directory.CreateDirectory(config.SpoolDirectory);
        Directory.CreateDirectory(config.OutputDirectory);

        var supportedExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".ps", ".eps", ".prn", ".pdf", ".png", ".jpg", ".jpeg", ".bmp", ".webp", ".txt", ".log", ".csv", ".md"
        };

        var files = Directory.EnumerateFiles(config.SpoolDirectory)
            .Where(f => supportedExts.Contains(Path.GetExtension(f)))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var results = new List<SpoolConversionResult>(files.Length);
        var processedDir = Path.Combine(config.SpoolDirectory, "_processados");

        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            var baseName = Path.GetFileNameWithoutExtension(file);
            var outPdf = Path.Combine(config.OutputDirectory, baseName + ".pdf");
            int suffix = 1;
            while (File.Exists(outPdf))
                outPdf = Path.Combine(config.OutputDirectory, $"{baseName}_{suffix++}.pdf");

            try
            {
                var res = await PrintExternalFileToPdfAsync(file, outPdf, ct).ConfigureAwait(false);
                results.Add(res);
                if (config.DeleteProcessedSpoolFiles)
                {
                    File.Delete(file);
                }
                else
                {
                    Directory.CreateDirectory(processedDir);
                    File.Move(file, Path.Combine(processedDir, Path.GetFileName(file)), overwrite: true);
                }
            }
            catch (Exception ex)
            {
                results.Add(new SpoolConversionResult(file, outPdf, "Spool", false, ex.Message));
            }
        }

        return results;
    }

    public static string BuildWindowsPrintPortScript(PdfPrinterQueueConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var spoolFile = Path.Combine(config.SpoolDirectory, "spool_job.ps");
        return $$"""
            # Script PowerShell para registrar a fila/porta PostScript local do PDF Studio Local (executar como Administrador)
            $portName = "{{spoolFile.Replace("\"", "`\"")}}"
            $printerName = "{{config.PrinterName.Replace("\"", "`\"")}}"
            New-Item -ItemType Directory -Force -Path "{{config.SpoolDirectory.Replace("\"", "`\"")}}" | Out-Null
            New-Item -ItemType Directory -Force -Path "{{config.OutputDirectory.Replace("\"", "`\"")}}" | Out-Null
            if (-not (Get-PrinterPort -Name $portName -ErrorAction SilentlyContinue)) {
                Add-PrinterPort -Name $portName
            }
            if (-not (Get-Printer -Name $printerName -ErrorAction SilentlyContinue)) {
                Add-Printer -Name $printerName -DriverName "Microsoft PS Class Driver" -PortName $portName
            }
            Write-Output "Impressora '$printerName' pronta com saída monitorada em '{{config.OutputDirectory}}'."
            """;
    }

    private static void RenderImageToPdf(string imagePath, string outputPdf)
    {
        var imageBytes = File.ReadAllBytes(imagePath);
        using var bmp = SKBitmap.Decode(imageBytes)
            ?? throw new InvalidDataException($"Não foi possível decodificar a imagem '{imagePath}'.");
        using var img = SKImage.FromBitmap(bmp);
        using var fs = File.Create(outputPdf);
        using var doc = SKDocument.CreatePdf(fs);
        using var canvas = doc.BeginPage(Math.Max(72, bmp.Width), Math.Max(72, bmp.Height));
        canvas.Clear(SKColors.White);
        canvas.DrawImage(img, new SKRect(0, 0, bmp.Width, bmp.Height), new SKSamplingOptions(SKFilterMode.Linear));
        doc.EndPage();
        doc.Close();
    }

    private static void RenderTextToPdf(string text, string headerTitle, string outputPdf)
    {
        using var fs = File.Create(outputPdf);
        using var doc = SKDocument.CreatePdf(fs);
        using var titleFont = new SKFont { Size = 14 };
        using var bodyFont = new SKFont { Size = 10.5f };
        using var paint = new SKPaint { Color = new SKColor(15, 23, 42), IsAntialias = true };
        using var muted = new SKPaint { Color = new SKColor(100, 116, 139), IsAntialias = true };

        var wrappedLines = new List<string>();
        foreach (var rawLine in (text ?? string.Empty).Replace("\r\n", "\n").Split('\n'))
        {
            if (string.IsNullOrEmpty(rawLine))
            {
                wrappedLines.Add(string.Empty);
                continue;
            }
            wrappedLines.AddRange(DocumentTranslator.WrapLines(rawLine, bodyFont, 510f));
        }

        if (wrappedLines.Count == 0)
            wrappedLines.Add(" ");

        const int linesPerPage = 46;
        for (int offset = 0, pageNo = 1; offset < wrappedLines.Count; offset += linesPerPage, pageNo++)
        {
            using var canvas = doc.BeginPage(595, 842);
            canvas.Clear(SKColors.White);
            canvas.DrawText($"{headerTitle} — Página {pageNo}", 42, 42, SKTextAlign.Left, titleFont, muted);
            float y = 72;
            foreach (var line in wrappedLines.Skip(offset).Take(linesPerPage))
            {
                canvas.DrawText(line, 42, y, SKTextAlign.Left, bodyFont, paint);
                y += 15.5f;
            }
            doc.EndPage();
        }
        doc.Close();
    }

    private static string? TryGetDefaultPrinterName()
    {
        int size = 0;
        GetDefaultPrinterW(null, ref size);
        if (size <= 0) return null;
        var sb = new StringBuilder(size);
        return GetDefaultPrinterW(sb, ref size) ? sb.ToString() : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PrinterInfo4
    {
        public nint pPrinterName;
        public nint pServerName;
        public uint Attributes;
    }

    [DllImport("winspool.drv", EntryPoint = "EnumPrintersW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool EnumPrintersW(
        uint flags,
        string? name,
        uint level,
        nint pPrinterEnum,
        uint cbBuf,
        out uint pcbNeeded,
        out uint pcReturned);

    [DllImport("winspool.drv", EntryPoint = "GetDefaultPrinterW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetDefaultPrinterW(StringBuilder? pszBuffer, ref int pcchBuffer);
}
