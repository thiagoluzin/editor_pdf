using System.IO;
using System.Windows;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.Core.Split;

namespace PDFStudio.App.ViewModels;

public sealed partial class MainViewModel
{
    internal Task InsertDraggedPagesAsync(MainViewModel source, IReadOnlyList<int> pages, int targetPage, bool before,
        PDFStudio.Core.Merge.IMergePipeline converters)
    {
        if (source == this || source.IsBusy || source.Thumbnails is not { } sourcePanel) return Task.CompletedTask;
        return WithCurrentRevisionAsync("Copiar páginas entre documentos", async (path, viewer) =>
        {
            if (source.Thumbnails != sourcePanel || source.IsBusy) return;
            var directory = Directory.CreateTempSubdirectory("pdfstudio-arrasto-");
            try
            {
                var copy = Path.Combine(directory.FullName, "seleção.pdf");
                await source.ExtractSelectedPagesAsync(pages, copy, false, false);
                if (!File.Exists(copy)) { StatusText = "Não foi possível extrair a seleção do outro documento."; return; }
                if (source.Thumbnails == sourcePanel) source.StatusText = "Seleção de páginas extraída.";
                await InsertIntoRevisionAsync(path, viewer, [copy], converters, before, targetPage);
            }
            finally { directory.Delete(true); }
        });
    }

    internal async Task CopySelectedPagesAsync(IReadOnlyList<int> selection, bool cut, Action<IDataObject> publish)
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-paginas-copiadas-");
        try
        {
            await ExtractSelectedPagesAsync(selection, Path.Combine(folder.FullName, "paginas.pdf"), false, cut, path =>
            {
                var bytes = File.ReadAllBytes(path);
                var data = new DataObject();
                data.SetData("Portable Document Format", new MemoryStream(bytes, false), false);
                data.SetData("application/pdf", new MemoryStream(bytes, false), false);
                publish(data);
            });
        }
        finally { folder.Delete(true); }
    }

    internal Task ExtractSelectedPagesAsync(IReadOnlyList<int> selection, string destination, bool separate, bool remove,
        Action<string>? copyToClipboard = null) =>
        WithCurrentRevisionAsync("Extrair páginas", async (source, viewer) =>
        {
            if (_pages is not { } sequence || _stack is not { } stack) return;
            var pages = selection.Distinct().Order().ToArray();
            int total = sequence.VisibleCount;
            if (pages.Length == 0 || pages[0] < 1 || pages[^1] > total) { StatusText = "Seleção de páginas inválida."; return; }
            if (remove && pages.Length == total) { StatusText = "O documento precisa manter pelo menos uma página."; return; }
            var visible = sequence.Visible;
            var ids = pages.Select(n => visible[n - 1].Id).ToArray();
            long version = stack.CurrentVersion;
            string directory = Path.GetDirectoryName(Path.GetFullPath(destination))!;
            string name = Path.GetFileNameWithoutExtension(destination);
            var parts = separate && pages.Length > 1
                ? pages.Select((number, i) => new SplitPart(i + 1, [number], $"{name} (página {number}).pdf", null)).ToArray()
                : [new SplitPart(1, pages, name + ".pdf", null)];
            var plan = new SplitPlan(SplitMode.Range, new SplitOptions(SplitMode.Range, directory), parts, [], [], []);
            var report = await new SplitPipeline(new QpdfTool()).RunAsync(source, plan);
            if (!report.Success) { StatusText = report.Errors.FirstOrDefault() ?? "Extração cancelada."; return; }
            if (copyToClipboard is null) StatusText = $"{report.WrittenCount} arquivo(s) gravado(s) em {directory}.";
            else
            {
                try { copyToClipboard(destination); }
                catch (Exception ex)
                {
                    StatusText = "Não foi possível copiar as páginas. A seleção continua no documento.";
                    throw new InvalidOperationException(StatusText, ex);
                }
                StatusText = $"{pages.Length} página(s) copiada(s) para a área de transferência.";
            }
            if (!remove) return;
            if (_viewer != viewer || _stack != stack || version != stack.CurrentVersion)
            {
                StatusText += " O documento mudou durante a extração. As páginas continuam nele.";
                return;
            }
            stack.Push(new DeletePageCommand(sequence, ids));
            StatusText += " Páginas removidas do documento. Use Desfazer para recuperá-las.";
        });
}
