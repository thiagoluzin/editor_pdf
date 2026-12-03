using System.IO;
using System.Text;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PDFStudio.App.Services;
using PDFStudio.App.ViewModels;
using PDFStudio.Analysis;
using PDFStudio.Office;
using PDFStudio.Compression;
using PDFStudio.Core;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Merge;
using PDFStudio.Core.Split;
using PDFStudio.Rendering;
using PDFStudio.Security;
using PDFStudio.Storage;
using PDFStudio.UI.Batch;
using PDFStudio.UI.Compression;
using PDFStudio.UI.Merge;
using PDFStudio.UI.Split;
using PDFStudio.UI.Viewing;
using Serilog;

namespace PDFStudio.App;

/// <summary>
/// Bootstrap da aplicacao: logging local + host de DI.
/// Nenhuma logica de negocio aqui — apenas composicao.
/// </summary>
public partial class App : Application
{
    private IHost? _host;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        AppPaths.EnsureCreated();

        // Serilog somente em arquivo local. Sem sink de rede, sem telemetria.
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.File(
                Path.Combine(AppPaths.LogsDirectory, "pdfstudio-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                encoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
            .CreateLogger();

        Log.Information("FolioForge iniciando. Pasta de dados: {LocalAppDataRoot}", AppPaths.LocalAppDataRoot);

        try
        {
            _host = Host.CreateDefaultBuilder()
                .UseSerilog()
                .ConfigureServices(ConfigureServices)
                .Build();

            _host.Start();

            var mainWindow = _host.Services.GetRequiredService<MainWindow>();
            mainWindow.WindowState = WindowState.Maximized;
            mainWindow.Show();

            var recovery = new PublicationRecovery();
            var recovered = await Task.Run(recovery.RecoverAll);
            if (!mainWindow.IsVisible) return;
            var visible = recovered.Where(item => item.Status != PublicationRecoveryStatus.Active).ToArray();
            if (visible.Length > 0)
                new PublicationRecoveryWindow(recovery, visible) { Owner = mainWindow }.ShowDialog();

            await mainWindow.ReviewRecoverableDraftsAsync(true);
            if (!mainWindow.IsVisible) return;
            var viewModel = _host.Services.GetRequiredService<MainViewModel>();
            if (e.Args.Length == 0 && viewModel.Tabs.Count == 0 && viewModel.History?.Read() is { RestoreAtStartup: true } history)
                await viewModel.RestoreOpenTabsAsync(history);
            foreach (var path in e.Args.Where(File.Exists).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!mainWindow.IsVisible) return;
                await viewModel.OpenInNewTabAsync(path);
            }
        }
        catch (Exception ex)
        {
            // Falha na composicao: o log e a ultima saida antes de encerrar.
            Log.Fatal(ex, "Falha ao iniciar a aplicacao.");
            Log.CloseAndFlush();
            // A excecao de topo de XAML e generica ("iniciou uma excecao") — o
            // diagnostico mora na MAIS INTERNA (S26: o crash do icone dizia so
            // "Baml2006..." na caixa e "Nao e possivel localizar o recurso"
            // dentro). Mostrar a causa de verdade na primeira tela.
            var causa = ex.GetBaseException().Message;
            MessageBox.Show(
                $"Falha ao iniciar o FolioForge:\n\n{causa}",
                "FolioForge",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    /// <summary>
    /// Registro de servicos. Cada fase adiciona os seus; aqui ficam apenas
    /// os objetos do shell.
    /// </summary>
    internal static void ConfigureServices(HostBuilderContext context, IServiceCollection services)
    {
        services.AddSingleton<MainWindow>();
        services.AddSingleton<DocumentHistory>();
        services.AddSingleton<ShellAppearance>();

        // Uma instancia so, servindo as tres interfaces de dialogo: a de PDF
        // (abrir/salvar documento), a de imagem (abrir imagem/extrair) e a do
        // merge (S16 — selecao multi-arquivo e destino do PDF unificado).
        services.AddSingleton<FileDialogService>();
        services.AddSingleton<IFileDialogService>(sp => sp.GetRequiredService<FileDialogService>());
        services.AddSingleton<IImageFileDialogs>(sp => sp.GetRequiredService<FileDialogService>());
        services.AddSingleton<IMergeFileDialog>(sp => sp.GetRequiredService<FileDialogService>());
        services.AddSingleton<ISplitFileDialog>(sp => sp.GetRequiredService<FileDialogService>());

        // S25: o diálogo de senha. Única implementação, mas registrado pela
        // interface porque o segredo não pode virar dependência concreta do
        // ViewModel — o editor integrado mantém a criptografia durante a sessão.
        services.AddSingleton<IProtectedDocumentEditor, ProtectedDocumentEditor>();

        // S26: a tela Lote. O FileDialogService ja serve a UI; entra tambem
        // como IBatchFileDialog porque a caixa de escolha de PDF do lote tem
        // filtro proprio (so .pdf) — ver o comentario da interface.
        services.AddSingleton<IBatchFileDialog>(sp => sp.GetRequiredService<FileDialogService>());

        // S26: quem sabe proteger. Registrado por fabrica explicita em vez de
        // deixar o container adivinhar: o PdfProtector tem quatro parametros
        // opcionais e so um deles interessa aqui (o log de seguranca).
        services.AddSingleton<ISecurityAudit, SecurityAudit>();
        services.AddSingleton<IPdfProtector>(sp =>
            new PdfProtector(audit: sp.GetService<ISecurityAudit>()));
        services.AddSingleton<IPdfUnprotector>(sp =>
            new PdfUnprotector(audit: sp.GetService<ISecurityAudit>()));
        services.AddTransient<ProtectPdfViewModel>();
        services.AddTransient<ProtectPdfWindow>();

        services.AddSingleton<IBatchOperationFactory, BatchOperationFactory>();
        services.AddTransient<BatchViewModel>();
        services.AddTransient<BatchWindow>();

        // S24: o dialogo de compressao. O FileDialogService entra tambem como
        // ICompressionTargetPicker porque o destino da saida e escolhido no
        // "Salvar como" — com o nome sugerido vindo do motor
        // (CompressionOutput.SugerirCaminho), que nunca sugere o original.
        services.AddSingleton<ICompressionTargetPicker>(sp => sp.GetRequiredService<FileDialogService>());

        // Sem estado por solicitacao: o writer abre o proprio PdfDocument e o
        // medidor so le. Um por processo basta.
        services.AddSingleton<ICompressionWriter, CompressionWriter>();
        services.AddSingleton<IImageStreamSizer, PdfImageStreamSizer>();
        services.AddSingleton<ICompressionService, CompressionService>();
        services.AddTransient<CompressionViewModel>();
        services.AddTransient<CompressionWindow>();

        services.AddSingleton<IPdfDocumentService, PdfiumDocumentService>();
        services.AddSingleton<IPdfPrintService, PdfPrintService>();

        // Fase 6: a exportacao Office. Registrado por fabrica explicita pelos
        // mesmos dois motivos do compressor: o pipeline tem parametros opcionais
        // que o container resolveria sozinho (criando um SEGUNDO PdfiumDocumentService
        // fora do container) e o analisador e criado por dentro — quem chama nao
        // escolhe o motor. A instancia do `IPdfDocumentService` vem do container
        // para que o handle do PDFium seja o mesmo caminho de todo mundo.
        services.AddSingleton<IOfficeExportPipeline>(sp =>
            new OfficeExportPipeline(documents: sp.GetRequiredService<IPdfDocumentService>()));

        // S16: o merge e uma operacao de producao (qpdf subprocesso), sem
        // estado por solicitacao — singleton. O view-model da janela e
        // transient, e ganha um CreatePdfViewModel fresco a cada abertura.
        // A instancia concreta e registrada uma vez e servida pelas duas
        // costuras (merge/split/paginas e o preparo da copia editavel): sao o
        // mesmo executavel, resolvido do mesmo jeito, num subprocesso por
        // chamada.
        services.AddSingleton(_ => new QpdfTool());
        services.AddSingleton<IQpdfTool>(sp => sp.GetRequiredService<QpdfTool>());
        services.AddSingleton(_ => new SessionRecoveryStore());

        // S26b: o preparo da copia editavel — o mesmo qpdf, e nao um segundo
        // caminho de subprocesso. Registrado por fabrica explicita porque quem
        // chama nao escolhe o executavel (ele vem de native/qpdf/, resolvido
        // pelo proprio QpdfTool).
        services.AddSingleton<IEditableCopyTool>(sp => sp.GetRequiredService<QpdfTool>());
        services.AddSingleton<IEditableCopyPreparer>(sp =>
            new EditableCopyPreparer(sp.GetRequiredService<IEditableCopyTool>()));

        services.AddSingleton<IExternalConverter>(_ => new LibreOfficeConverter());
        services.AddSingleton<IMergePipeline>(sp => new MergePipeline(
            sp.GetRequiredService<IQpdfTool>(), sp.GetRequiredService<IExternalConverter>(), preserveStructure: true));
        services.AddTransient<CreatePdfViewModel>();
        services.AddTransient(sp => new CreatePdfWindow(sp.GetRequiredService<CreatePdfViewModel>(),
            Path.Combine(PDFStudio.Core.AppPaths.LocalAppDataRoot, "combine-view.json")));
        services.AddSingleton<ISplitPipeline>(sp => new SplitPipeline(sp.GetRequiredService<IQpdfTool>()));
        services.AddTransient<SplitViewModel>();
        services.AddTransient<SplitWindow>();

        // S27: triagem da recomendacao de OCR. Heuristica da S08 sempre; Jev
        // (System One, TypeSafe) opcional via TYPESAFE_API_KEY — sem chave, o
        // servico nunca toca na rede e o comportamento e identico ao anterior.
        services.AddSingleton<IPageTriageService>(
            _ => new PageTriageService(JevOptions.DoAmbiente()));

        services.AddSingleton<PageClipboardStore>();
        services.AddSingleton<MainViewModel>();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_host is not null)
        {
            _host.StopAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            _host.Dispose();
            _host = null;
        }

        Log.Information("FolioForge encerrando.");
        Log.CloseAndFlush();

        base.OnExit(e);
    }
}
