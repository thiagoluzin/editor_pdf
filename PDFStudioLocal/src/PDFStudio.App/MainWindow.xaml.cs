using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.App.ViewModels;
using PDFStudio.Imaging;

namespace PDFStudio.App;

/// <summary>
/// Janela principal (shell). Nao tem logica: apenas liga os comandos do
/// <see cref="MainViewModel"/> aos controles.
/// </summary>
public partial class MainWindow : Window
{
    private readonly IServiceProvider _services;
    private bool _closeApproved;
    private bool _closePending;

    public MainWindow(MainViewModel viewModel, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(services);

        _services = services;

        InitializeComponent();
        DataContext = viewModel;
        viewModel.FocusSearchRequested += OnFocusSearchRequested;
        viewModel.OpenCreatePdfRequested += OnOpenCreatePdfRequested;
        viewModel.OpenBatchRequested += OnOpenBatchRequested;
        viewModel.OpenCompressionRequested += OnOpenCompressionRequested;
        viewModel.OpenSplitRequested += OnOpenSplitRequested;
        viewModel.OpenProtectPdfRequested += OnOpenProtectPdfRequested;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsCommandPaletteOpen) && ViewModel?.IsCommandPaletteOpen == true)
        {
            Dispatcher.BeginInvoke(() =>
            {
                CommandPaletteBox.Focus();
                CommandPaletteBox.SelectAll();
            });
        }
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    private void OnCapabilitiesClick(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        "PDF Studio Local — versão 2.0 (Estilo Adobe Acrobat Pro DC + Fase 4)\n\n" +
        "• Interface estilo Adobe Acrobat Pro DC: Barra superior PDF | Início | Ferramentas | Abas, Central de Ferramentas categorizada, Barra Contextual, Painel Esquerdo (Miniaturas/Marcadores/Comentários) e Painel Direito de Ferramentas.\n" +
        "• Sessão viva com prévia imediata no canvas, Desfazer/Refazer contínuo após Ctrl+S e crash recovery SQLite WAL.\n" +
        "• Anotações (/Annots): Destacar, Sublinhar, Tachado, Nota Adesiva, Carimbos (APROVADO/CONFIDENCIAL/RASCUNHO), Retângulos, Marcadores (/Outlines), Cabeçalho/Rodapé, Marca d'Água, Numeração Bates e Recortar Página (/CropBox).\n" +
        "• Edição avançada: parágrafos multi-linha (Unir/Dividir), subsetting TrueType, clique direto em regiões escaneadas (ClearScan), Split View, Paleta de Comandos (Ctrl+K), Modo Escuro Inteligente, Impressão (Ctrl+P) e Zoom até 800%.\n" +
        "• Ferramentas completas: Dividir, Criar/Juntar, Proteger AES-256, Remover senha, Comprimir (PDF 1.5+ /ObjStm), Exportar Word/Excel/PPTX e Lote.",
        "Capacidades e limitações", MessageBoxButton.OK, MessageBoxImage.Information);

    private void OnExitClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    /// <summary>Ctrl+F: foca a caixa de busca e seleciona o que ja estava la.</summary>
    private void OnFocusSearchRequested(object? sender, EventArgs e)
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    /// <summary>Item de menu: abre o painel de pre-processamento (T7).</summary>
    private void OnOpenPreprocessClick(object sender, RoutedEventArgs e)
    {
        OnOpenPreprocessRequested(sender, e);
    }

    /// <summary>
    /// S20b (T7): abre o painel de pre-processamento da S18 (modal, como os
    /// outros dialogos). Ao fechar, o perfil escolhido vira o
    /// pre-processamento do OCR da pagina — a amarracao do T7.
    /// </summary>
    private void OnOpenPreprocessRequested(object? sender, EventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        var window = new ImagePreprocessWindow { Owner = this };
        window.ShowDialog();
        ViewModel.DefinirPreprocessamento(
            window.ViewModel.SelectedProfile is { } escolha
                ? PreprocessOptions.FromProfile(escolha.Value)
                : null);
    }

    /// <summary>
    /// S16: abre a janela CRIAR PDF. E transient no DI — cada abertura recebe um
    /// <c>CreatePdfViewModel</c> fresco; fechar a janela o descarta (OnClosed).
    /// </summary>
    private void OnOpenCreatePdfRequested(object? sender, EventArgs e)
    {
        var window = _services.GetRequiredService<CreatePdfWindow>();
        window.Owner = this;
        window.ShowDialog();
    }

    /// <summary>
    /// S26: abre a janela de processamento em lote. Também transient no DI —
    /// cada abertura recebe um <c>BatchViewModel</c> fresco, e fechar a janela
    /// cancela o lote em andamento (OnClosed).
    /// </summary>
    private void OnOpenBatchRequested(object? sender, EventArgs e)
    {
        var window = _services.GetRequiredService<BatchWindow>();
        window.Owner = this;
        window.ShowDialog();
    }

    /// <summary>
    /// S24: abre o diálogo de compressão do documento que está aberto.
    /// </summary>
    /// <remarks>
    /// Ao contrário das outras janelas, esta precisa do <b>alvo</b>: o caminho do
    /// arquivo e o modelo analisado. O alvo chega por método (e não pelo
    /// construtor) porque a janela é resolvida pelo DI, e o documento só existe
    /// depois. Sem alvo não há o que abrir — o <c>CanExecute</c> do comando já
    /// barra o caso, e o teste aqui é a rede de segurança.
    /// </remarks>
    private void OnOpenCompressionRequested(object? sender, EventArgs e)
    {
        if (ViewModel?.AlvoDeCompressao is not { } alvo)
        {
            return;
        }

        var window = _services.GetRequiredService<CompressionWindow>();
        window.Inicializar(alvo.SourcePath, alvo.FilePath, alvo.Modelo.Pages);
        window.Owner = this;
        window.ShowDialog();
    }

    private void OnOpenSplitRequested(object? sender, EventArgs e)
    {
        var window = _services.GetRequiredService<SplitWindow>();
        var viewer = ViewModel?.Viewer;
        window.Inicializar(
            viewer?.SourcePath,
            viewer?.FilePath,
            ViewModel?.HasUnsavedEdits == true);
        window.Owner = this;
        window.ShowDialog();
    }

    private void OnOpenProtectPdfRequested(object? sender, bool protectMode)
    {
        var window = _services.GetRequiredService<ProtectPdfWindow>();
        var viewer = ViewModel?.Viewer;
        window.Inicializar(
            viewer?.SourcePath,
            protectMode,
            ViewModel?.HasUnsavedEdits == true);
        window.Owner = this;
        window.ShowDialog();
    }

    protected override async void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closeApproved || ViewModel is null) return;
        e.Cancel = true;
        if (_closePending || ViewModel.IsBusy) return;
        _closePending = true;
        try
        {
            if (await ViewModel.ConfirmPendingEditsAsync())
            {
                await ViewModel.DisposeAsync();
                _closeApproved = true;
                // Even a completed confirmation task must let OnClosing return first.
                _ = Dispatcher.BeginInvoke(new Action(Close));
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Falha ao encerrar a janela principal.");
            MessageBox.Show(this, $"Não foi possível concluir o encerramento:\n{ex.Message}",
                "PDF Studio Local", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _closePending = false; }
    }

    protected override void OnClosed(EventArgs e)
    {
        if (ViewModel is not null)
        {
            ViewModel.FocusSearchRequested -= OnFocusSearchRequested;
            ViewModel.OpenCreatePdfRequested -= OnOpenCreatePdfRequested;
            ViewModel.OpenBatchRequested -= OnOpenBatchRequested;
            ViewModel.OpenCompressionRequested -= OnOpenCompressionRequested;
            ViewModel.OpenSplitRequested -= OnOpenSplitRequested;
            ViewModel.OpenProtectPdfRequested -= OnOpenProtectPdfRequested;
            ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        ViewModel?.Dispose();
        base.OnClosed(e);
    }
}
