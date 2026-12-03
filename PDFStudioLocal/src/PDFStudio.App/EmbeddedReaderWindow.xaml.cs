using System.IO;
using System.Windows;
using System.Windows.Threading;
using PDFStudio.Core.Pdf;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;

namespace PDFStudio.App;

internal partial class EmbeddedReaderWindow : Window
{
    private List<(string Path, string Name)> _ancestry;
    private readonly CancellationTokenSource _cancel = new();
    private readonly List<string> _temporaryFiles = [];
    private Task _navigation = Task.CompletedTask;
    private PdfViewerViewModel? _viewer;

    internal EmbeddedReaderWindow(string source, string title, EmbeddedPdfLink link)
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .92);
        _ancestry = [(source, title)];
        Loaded += (_, _) => FollowEmbedded(this, link);
        Closed += (_, _) => _cancel.Cancel();
    }

    internal async Task RunAsync()
    {
        try { ShowDialog(); }
        finally
        {
            _cancel.Cancel();
            await _navigation;
            DataContext = null;
            if (_viewer != null) await _viewer.DisposeAsync();
            foreach (var file in _temporaryFiles) File.Delete(file);
            _cancel.Dispose();
        }
    }

    private void PreviousPage(object sender, RoutedEventArgs e) => _viewer?.GoToPage(_viewer.CurrentPage - 1);
    private void NextPage(object sender, RoutedEventArgs e) => _viewer?.GoToPage(_viewer.CurrentPage + 1);
    internal void FollowEmbedded(object? sender, EmbeddedPdfLink link)
    {
        if (_navigation.IsCompleted && !_cancel.IsCancellationRequested) _navigation = NavigateAsync(link);
    }

    private async Task NavigateAsync(EmbeddedPdfLink link)
    {
        PdfViewerViewModel? next = null;
        Reader.IsEnabled = false;
        try
        {
            var chain = _ancestry.ToList();
            if (link.ExternalFile is { } external)
            {
                var pick = new Microsoft.Win32.OpenFileDialog { Title = $"Escolha o PDF que contém o destino · {external}", Filter = "Arquivo PDF|*.pdf" };
                if (pick.ShowDialog(this) != true) return;
                chain = [(pick.FileName, Path.GetFileName(pick.FileName))];
            }
            Status.Text = "Abrindo destino…";
            var token = _cancel.Token;
            foreach (var step in link.Steps)
            {
                token.ThrowIfCancellationRequested();
                if (step.Parent)
                {
                    if (chain.Count == 1) throw new InvalidDataException("Abra o PDF a partir do documento que o contém para seguir este link.");
                    chain.RemoveAt(chain.Count - 1);
                    continue;
                }
                string source = chain[^1].Path;
                var file = Path.Combine(Path.GetTempPath(), $"pdfstudio-anexo-{Guid.NewGuid():N}.pdf");
                _temporaryFiles.Add(file);
                var name = await Task.Run(async () =>
                {
                    int? page = step.Page;
                    if (step.PageName is { } pageName)
                    {
                        using var container = new PdfiumDocumentService().Open(source);
                        page = FindNamed(container, pageName, token).Page - 1;
                    }
                    return await EmbeddedPdfLink.ExtractChildAsync(source, step, page, file, token);
                }, token);
                chain.Add((file, name));
            }
            var target = chain[^1];
            var doc = await Task.Run(() => new PdfiumDocumentService().Open(target.Path), token);
            next = new PdfViewerViewModel(doc, new PageRenderService(doc));
            await next.OpenAsync(token);
            PdfNamedDestination? named = link.NamedDestination is { } label ? FindNamed(doc, label, token) : null;
            if (named == null && (link.Page is not { } p || (uint)p >= doc.PageCount))
                throw new InvalidDataException("A página indicada no link não existe no PDF de destino.");
            token.ThrowIfCancellationRequested();
            var previous = _viewer;
            DataContext = next;
            await Dispatcher.Yield(DispatcherPriority.Loaded);
            if (named != null)
            {
                if (!await next.GoToNamedDestinationAsync(named)) throw new InvalidDataException("Destino nomeado indisponível.");
            }
            else next.FollowBookmarkPage(link.Page!.Value, link.View);
            _viewer = next;
            next = null;
            _ancestry = chain;
            Title = target.Name;
            Status.Text = "";
            if (previous != null) await previous.DisposeAsync();
        }
        catch (OperationCanceledException) when (_cancel.IsCancellationRequested) { }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally
        {
            if (next != null) { DataContext = _viewer; await next.DisposeAsync(); }
            for (int i = _temporaryFiles.Count - 1; i >= 0; i--)
            {
                string file = _temporaryFiles[i];
                if (_ancestry.Any(entry => entry.Path == file)) continue;
                try { File.Delete(file); _temporaryFiles.RemoveAt(i); }
                catch (IOException) { /* Retry after the reader closes. */ }
            }
            Reader.IsEnabled = true;
        }
    }

    private static PdfNamedDestination FindNamed(IPdfDocument doc, string name, CancellationToken token) =>
        doc.NamedDestinations(token).FirstOrDefault(n => n.Name == name) ?? throw new InvalidDataException($"Destino não encontrado: {name}.");
}
