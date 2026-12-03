using System.Windows;
using PDFStudio.DocumentModel;
using PDFStudio.UI.Compression;

namespace PDFStudio.App;

/// <summary>
/// Janela do diálogo de compressão (S24).
/// </summary>
/// <remarks>
/// <b>Por que o alvo chega por método e não pelo construtor.</b> A janela é
/// resolvida pelo container de DI, e o documento a comprimir só existe depois —
/// é o que está aberto na janela principal. Passar o alvo pelo construtor
/// obrigaria a registrar uma fábrica inteira só para carregar dois parâmetros.
/// <para>
/// A estimativa começa no <c>Loaded</c>, e não no construtor: ela abre o arquivo
/// e mede os streams, e num PDF grande isso leva segundos.
/// </para>
/// </remarks>
public partial class CompressionWindow : Window
{
    private string? _sourcePath;
    private string? _filePath;
    private IReadOnlyList<PageModel>? _paginas;
    private bool _closed;
    public Task Initialization { get; private set; } = Task.CompletedTask;

    public CompressionWindow(CompressionViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .95);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .92);

        ViewModel = viewModel;
        DataContext = viewModel;
        viewModel.FecharRequested += OnFecharRequested;
    }

    public CompressionViewModel ViewModel { get; }

    /// <summary>Diz qual documento comprimir.</summary>
    public void Inicializar(string sourcePath, string filePath, IReadOnlyList<PageModel> paginas)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(paginas);

        _sourcePath = sourcePath;
        _filePath = filePath;
        _paginas = paginas;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;

        if (_closed) return;
        try
        {
            if (_sourcePath is { } sourcePath && _filePath is { } filePath && _paginas is { } paginas)
            {
                Initialization = ViewModel.InicializarAsync(sourcePath, filePath, paginas);
                await Initialization;
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Falha ao carregar a janela de compressão.");
            if (!_closed) MessageBox.Show(this, $"Não foi possível carregar a compressão:\n{ex.Message}",
                "FolioForge", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnFecharRequested(object? sender, EventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        ViewModel.FecharRequested -= OnFecharRequested;
        ViewModel.Dispose();
        base.OnClosed(e);
    }
}
