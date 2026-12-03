using System.Windows;

namespace PDFStudio.UI.Viewing;

public partial class ScannedLineWindow : Window
{
    private readonly ScannedRegionPanelViewModel _regions;
    private readonly (string Text, string Family, string Size, string Color) _initial;
    private bool _accepted;
    private bool _closed;

    public ScannedLineWindow(ScannedRegionPanelViewModel regions)
    {
        _regions = regions;
        _initial = (regions.NovoTexto, regions.FontFamily, regions.TamanhoFonte, regions.CorHex);
        InitializeComponent();
        DataContext = regions;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .90);
        MinWidth = Math.Min(360, Width);
        MinHeight = Math.Min(340, Height);
        Loaded += (_, _) => { ContentEditor.Focus(); ContentEditor.SelectAll(); };
    }

    private async void Accept(object sender, RoutedEventArgs e)
    {
        AcceptEdit.IsEnabled = false;
        try
        {
            if (!_regions.AplicarCommand.CanExecute(null)) await _regions.PreverCommand.ExecuteAsync(null);
            if (_closed || !_regions.AplicarCommand.CanExecute(null)) return;
            _regions.AplicarCommand.Execute(null);
            _accepted = true;
            DialogResult = true;
        }
        finally { AcceptEdit.IsEnabled = true; }
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        if (!_accepted)
        {
            _regions.NovoTexto = _initial.Text;
            _regions.FontFamily = _initial.Family;
            _regions.TamanhoFonte = _initial.Size;
            _regions.CorHex = _initial.Color;
        }
        base.OnClosed(e);
    }
}
