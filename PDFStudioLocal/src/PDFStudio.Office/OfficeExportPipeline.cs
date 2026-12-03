using PDFStudio.Analysis;
using PDFStudio.Layout;
using PDFStudio.Rendering;

namespace PDFStudio.Office;

/// <summary>A quem a exportacao se destina.</summary>
public enum OfficeExportFormat
{
    /// <summary>DOCX: paragrafos, tabelas e imagens editaveis no Word.</summary>
    Word,

    /// <summary>XLSX: as tabelas detectadas no PDF, com celula tipada.</summary>
    Excel,

    /// <summary>PPTX: cada pagina do PDF vira um slide.</summary>
    PowerPoint,
}

/// <summary>O que a exportacao produziu.</summary>
/// <remarks>
/// <b><see cref="Success"/> falso nao e excecao.</b> As recusas que o motor ja
/// conhece — "sem tabela detectada, nenhum XLSX foi gerado" — chegam aqui como
/// resultado, com o motivo em <see cref="Refusal"/>. Quem chama mostra o motivo;
/// transformar isso em excecao obrigaria a janela a traduzir mensagem de novo.
/// </remarks>
/// <param name="Format">Formato pedido.</param>
/// <param name="Success">Arquivo gravado em disco.</param>
/// <param name="OutputPath">Caminho do arquivo gravado, quando houve.</param>
/// <param name="ReportPath">Relatorio de confianca ao lado do arquivo, quando houve.</param>
/// <param name="Refusal">Motivo da recusa, quando nada foi gravado.</param>
/// <param name="Warnings">Avisos do motor (pagina que caiu para imagem, etc.).</param>
/// <param name="FidelityPageCount">Paginas exportadas como imagem da pagina inteira.</param>
/// <param name="TableCount">Tabelas reconhecidas (Excel).</param>
/// <param name="SheetCount">Planilhas gravadas (Excel).</param>
/// <param name="SlideCount">Slides gravados (PowerPoint).</param>
public sealed record OfficeExportResult(
    OfficeExportFormat Format,
    bool Success,
    string? OutputPath,
    string? ReportPath,
    string? Refusal,
    IReadOnlyList<string> Warnings,
    int FidelityPageCount,
    int TableCount,
    int SheetCount,
    int SlideCount);

/// <summary>
/// Contrato da exportacao PDF -> Office usada pela janela.
/// </summary>
/// <remarks>
/// Existe para que a janela peca "exporte este arquivo para Word" sem conhecer
/// analisador, motor de layout, PDFium nem o SDK do Office — a mesma divisao do
/// <c>ICompressionService</c> da S24.
/// </remarks>
public interface IOfficeExportPipeline
{
    /// <summary>Le o PDF, monta o layout e grava o arquivo do formato pedido.</summary>
    /// <param name="pdfPath">PDF de origem (o arquivo em disco, nao a tela).</param>
    /// <param name="format">Formato de destino.</param>
    /// <param name="outputPath">Caminho do arquivo a gravar.</param>
    /// <param name="mode">
    /// Modo de escrita. O padrao e <see cref="ExportMode.Fidelity"/>: no Word,
    /// rasteriza somente paginas arriscadas; no PowerPoint, cada pagina vira
    /// imagem com a proporcao preservada. Editavel gera objetos Office.
    /// </param>
    /// <param name="cancellationToken">Cancelamento cooperativo.</param>
    OfficeExportResult Export(
        string pdfPath,
        OfficeExportFormat format,
        string outputPath,
        ExportMode? mode = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// A fiacao que faltava entre o motor e a janela: <b>PDF em disco vira DOCX,
/// XLSX ou PPTX numa chamada</b>.
/// </summary>
/// <remarks>
/// <para>
/// <b>O que esta classe compoe, e nada mais.</b> Analisar e
/// <see cref="IPdfAnalyzer"/>; virar layout e <see cref="LayoutEngine"/>; gravar
/// e <see cref="WordExporter"/>, <see cref="ExcelExporter"/> ou
/// <see cref="PowerPointExporter"/>. Nenhuma decisao de layout, de estilo ou de
/// formato mora aqui — as tres pecas ja tem teste proprio, e reimplementar
/// qualquer uma delas criaria uma segunda regra que diverge da primeira.
/// </para>
/// <para>
/// <b>Por que no projeto Office, e nao no App.</b> A composicao e a unica parte
/// da exportacao que nao tinha teste nenhum: morando aqui, ela e coberta pela
/// suite (o projeto de testes nao referencia o App, de proposito). O App fica
/// com o que so ele sabe fazer — dialogo de destino, barra de status e aviso.
/// </para>
/// <para>
/// <b>O PDFium so abre quando ha o que rasterizar.</b> Abrir o documento nativo
/// custa um handle e uma copia; num PDF digital o relatorio nao marca pagina
/// nenhuma para imagem e a fonte de render nem e criada. Quando a abertura falha
/// (DLL ausente, memoria), a exportacao <b>nao</b> morre: o modo Fidelidade
/// degrada para texto, o exportador registra o aviso e o motivo da abertura
/// entra na lista junto.
/// </para>
/// </remarks>
public sealed class OfficeExportPipeline : IOfficeExportPipeline
{
    private readonly IPdfAnalyzer _analyzer;
    private readonly IPdfDocumentService _documents;

    /// <param name="analyzer">Analisador do PDF. Padrao: <see cref="PdfAnalyzer"/>.</param>
    /// <param name="documents">
    /// Abre o PDF pelo PDFium para o modo Fidelidade. Padrao:
    /// <see cref="PdfiumDocumentService"/>.
    /// </param>
    public OfficeExportPipeline(IPdfAnalyzer? analyzer = null, IPdfDocumentService? documents = null)
    {
        _analyzer = analyzer ?? new PdfAnalyzer();
        _documents = documents ?? new PdfiumDocumentService();
    }

    /// <inheritdoc />
    public OfficeExportResult Export(
        string pdfPath,
        OfficeExportFormat format,
        string outputPath,
        ExportMode? mode = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        cancellationToken.ThrowIfCancellationRequested();

        // O arquivo em disco e a fonte da verdade: edicoes nao salvas nao estao
        // nele, e exportar o que esta na tela seria gravar um estado que so
        // existe na memoria desta sessao.
        var settings = mode ?? ExportMode.Fidelity;
        var layout = new LayoutEngine(new LayoutOptions { UseOcrText = settings == ExportMode.Editable || format == OfficeExportFormat.Excel })
            .Build(_analyzer.Analyze(pdfPath, cancellationToken));

        var avisosDeAbertura = new List<string>();
        var renderAllPages = format == OfficeExportFormat.PowerPoint && settings == ExportMode.Fidelity;
        using var paginas = format != OfficeExportFormat.Excel && settings == ExportMode.Fidelity
            ? OpenPageSource(layout, pdfPath, avisosDeAbertura, renderAllPages)
            : null;

        string destination = Path.GetFullPath(outputPath);
        if (string.Equals(destination, Path.GetFullPath(pdfPath), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um destino diferente do PDF de origem.");
        string folder = Path.GetDirectoryName(destination)!;
        var stage = Directory.CreateDirectory(Path.Combine(folder, ".pdfstudio-office-" + Guid.NewGuid().ToString("N")));
        string name = Path.GetFileName(destination);
        string staged = Path.Combine(stage.FullName, name);
        bool keepBackup = false;
        try
        {
            var result = format switch
            {
                OfficeExportFormat.Word => ExportWord(layout, staged, settings, paginas, avisosDeAbertura, cancellationToken),
                OfficeExportFormat.Excel => ExportExcel(layout, staged, avisosDeAbertura, cancellationToken),
                OfficeExportFormat.PowerPoint => ExportPowerPoint(layout, staged, settings, paginas, avisosDeAbertura, cancellationToken),
                _ => throw new ArgumentOutOfRangeException(nameof(format), format, "formato de exportacao desconhecido."),
            };
            if (!result.Success) return result;
            string? report = result.ReportPath is null ? null : Path.GetFileName(result.ReportPath);
            PDFStudio.Core.StagedFilePublication.Publish(stage.FullName, folder, report is null ? [name] : new[] { name, report },
                true, cancellationToken, ref keepBackup);
            return result with { OutputPath = outputPath, ReportPath = report is null ? null : Path.Combine(Path.GetDirectoryName(outputPath) ?? "", report) };
        }
        finally { if (!keepBackup) stage.Delete(true); }
    }

    private static OfficeExportResult ExportWord(
        LayoutDocument layout,
        string outputPath,
        ExportMode mode,
        PageSource? paginas,
        List<string> avisosDeAbertura,
        CancellationToken cancellationToken)
    {
        // O relatorio ao lado do DOCX fica ligado: o DoD da Fase 6 pede o
        // relatorio de confianca, e um relatorio que so existe na memoria some
        // quando a janela fecha.
        var resultado = new WordExporter(paginas?.Source).Export(
            layout,
            outputPath,
            new WordExportOptions { Mode = mode },
            cancellationToken);

        return new OfficeExportResult(
            OfficeExportFormat.Word,
            Success: true,
            resultado.OutputPath,
            resultado.ReportPath,
            Refusal: null,
            [.. avisosDeAbertura, .. resultado.Report.Warnings],
            resultado.Report.PagesInFidelityMode,
            TableCount: 0,
            SheetCount: 0,
            SlideCount: 0);
    }

    private static OfficeExportResult ExportExcel(
        LayoutDocument layout,
        string outputPath,
        List<string> avisosDeAbertura,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Cultura pt-BR de proposito: e a moeda e a data que o PDF brasileiro
        // traz, e o numero continua numero (o formato nao vira texto).
        var resultado = new ExcelExporter().Export(layout, outputPath);

        // Sem tabela o exportador NAO grava arquivo e devolve o motivo: isso e
        // recusa, nao aviso. Com arquivo gravado, o mesmo texto (quando existe)
        // vira aviso ao lado do resultado.
        var avisos = avisosDeAbertura;
        if (resultado.Success && resultado.Warning is { Length: > 0 } aviso)
        {
            avisos = [.. avisosDeAbertura, aviso];
        }

        return new OfficeExportResult(
            OfficeExportFormat.Excel,
            resultado.Success,
            resultado.Path,
            ReportPath: null,
            resultado.Success ? null : resultado.Warning,
            avisos,
            FidelityPageCount: 0,
            resultado.TableCount,
            resultado.SheetCount,
            SlideCount: 0);
    }

    private static OfficeExportResult ExportPowerPoint(
        LayoutDocument layout,
        string outputPath,
        ExportMode mode,
        PageSource? paginas,
        List<string> avisosDeAbertura,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var resultado = new PowerPointExporter(paginas?.Source).Export(
            layout,
            outputPath,
            new PowerPointExportOptions { Mode = mode });

        return new OfficeExportResult(
            OfficeExportFormat.PowerPoint,
            resultado.Success,
            resultado.Path,
            resultado.ReportPath,
            resultado.Success ? null : "nenhum slide foi gerado.",
            [.. avisosDeAbertura, .. resultado.Warnings],
            FidelityPageCount: resultado.FidelityPageCount,
            TableCount: 0,
            SheetCount: 0,
            resultado.SlideCount);
    }

    /// <summary>
    /// Abre a fonte de imagem para paginas arriscadas do Word ou para todas
    /// as paginas do PowerPoint em modo Fidelidade.
    /// </summary>
    /// <returns>O dono do documento aberto, ou nulo quando nao ha o que rasterizar.</returns>
    private PageSource? OpenPageSource(LayoutDocument layout, string pdfPath, List<string> avisos, bool renderAllPages)
    {
        if (!renderAllPages && layout.Report.FidelityPages.Count == 0)
        {
            return null;
        }

        try
        {
            return new PageSource(_documents.Open(pdfPath));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Nao engolir: o motivo vai junto do relatorio. A exportacao segue em
            // texto (o exportador avisa sozinho que nao havia fonte de render).
            avisos.Add(
                $"{(renderAllPages ? layout.Pages.Count : layout.Report.FidelityPages.Count)} pagina(s) precisariam de imagem, mas o PDF nao " +
                $"pode ser aberto para rasterizar ({ex.Message}); elas vao como texto.");
            return null;
        }
    }

    /// <summary>
    /// Dono do documento nativo: o exportador so enxerga a
    /// <see cref="IPageImageSource"/>, e o <c>using</c> da exportacao e o que
    /// fecha o handle.
    /// </summary>
    private sealed class PageSource : IDisposable
    {
        private readonly IPdfDocument _document;

        public PageSource(IPdfDocument document)
        {
            _document = document;
            Source = new PdfiumPageImageSource(document);
        }

        public IPageImageSource Source { get; }

        public void Dispose() => _document.Dispose();
    }
}
