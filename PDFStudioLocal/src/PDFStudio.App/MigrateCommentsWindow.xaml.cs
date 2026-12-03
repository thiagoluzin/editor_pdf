using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using PDFStudio.Analysis;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;

namespace PDFStudio.App;

internal partial class MigrateCommentsWindow : Window
{
    internal sealed record Choice(int Page, string Caption);
    internal sealed class Row(CommentPageMatch match, Choice[] choices) : ObservableObject
    {
        public int Page => match.SourcePage;
        public string Caption => $"Página antiga {Page} · {match.Comments} comentário(s)";
        public string Excerpt => match.Excerpt;
        private int? _target = match.SuggestedPage;
        public int? Target { get => _target; set { if (SetProperty(ref _target,value)) Offset = null; } }
        private ModelPoint? _offset;
        public ModelPoint? Offset { get => _offset; set { if (SetProperty(ref _offset,value)) OnPropertyChanged(nameof(HasOffset)); } }
        public bool HasOffset => Offset is not null;
        public Choice[] Choices => choices;
    }
    private readonly Row[] _rows;
    private readonly ReviewMigration _plan;
    internal IReadOnlyDictionary<int,CommentDestination>? Mapping { get; private set; }
    internal MigrateCommentsWindow(ReviewMigration plan)
    {
        InitializeComponent();
        _plan = plan;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .95);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .95);
        Choice[] choices = [new(0, "Ignorar esta página"), .. Enumerable.Range(1,plan.TargetPageCount)
            .Select(page => new Choice(page, $"Página revisada {page}   {plan.TargetExcerpt(page)}"))];
        Rows.ItemsSource = _rows = plan.Pages.Select(match => new Row(match,choices)).ToArray();
    }
    private void Accept(object sender, RoutedEventArgs e)
    {
        if (_rows.FirstOrDefault(row => row.Target is null) is { } missing)
        {
            Rows.ScrollIntoView(missing);
            Feedback.Text = $"Escolha o destino da página antiga {missing.Page}.";
            return;
        }
        if (_rows.All(row => row.Target == 0)) { Feedback.Text = "Escolha pelo menos uma página para transferir."; return; }
        Mapping = _rows.ToDictionary(row => row.Page, row => new CommentDestination(row.Target!.Value,row.Offset));
        DialogResult = true;
    }

    private void ResetAlignment(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Row row }) row.Offset = null;
    }

    private async void Align(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: Row row }) return;
        if (row.Target is not > 0) { Feedback.Text = "Escolha a página de destino antes de alinhar."; return; }
        IsEnabled = false;
        try
        {
            var old = await PickPoint(true,row.Page);
            if (old is not null && await PickPoint(false,row.Target.Value) is { } revised)
            {
                row.Offset = new(revised.X-old.Value.X,revised.Y-old.Value.Y);
                Feedback.Text = $"A página antiga {row.Page} será alinhada pelos pontos escolhidos.";
            }
        }
        catch (Exception ex) { Feedback.Text = ex.Message; }
        finally { IsEnabled = true; }
    }

    private async Task<ModelPoint?> PickPoint(bool previous, int page)
    {
        var frame = await Task.Run(() =>
        {
            using var pdf = new PdfiumDocumentService().Open(previous ? _plan.PreviousFile : _plan.RevisedFile);
            var size = pdf.GetPageSize(page-1);
            using var image = pdf.RenderPage(page-1,Math.Min(2,1600/Math.Max(size.Width,size.Height)));
            return SkiaBitmapConverter.ToBitmapSource(image);
        });
        if (!IsVisible) return null;
        var window = new ScreenRegionWindow(frame) { Owner = this };
        window.ConfigureAlignmentPoint(previous ? $"Ponto na página antiga {page}" : $"Mesmo ponto na página revisada {page}");
        return window.ShowDialog() == true && window.AlignmentPoint is { } point
            ? _plan.PagePoint(previous,page,point.X,point.Y) : null;
    }
}
