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
    private string? _origem;
    private IReadOnlyList<PageModel>? _paginas;

    public CompressionWindow(CompressionViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        InitializeComponent();

        ViewModel = viewModel;
        DataContext = viewModel;
        viewModel.FecharRequested += OnFecharRequested;
    }

    public CompressionViewModel ViewModel { get; }

    /// <summary>Diz qual documento comprimir.</summary>
    public void Inicializar(string origem, IReadOnlyList<PageModel> paginas)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(origem);
        ArgumentNullException.ThrowIfNull(paginas);

        _origem = origem;
        _paginas = paginas;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;

        if (_origem is { } origem && _paginas is { } paginas)
        {
            await ViewModel.InicializarAsync(origem, paginas);
        }
    }

    private void OnFecharRequested(object? sender, EventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        ViewModel.FecharRequested -= OnFecharRequested;
        ViewModel.Dispose();
        base.OnClosed(e);
    }
}
