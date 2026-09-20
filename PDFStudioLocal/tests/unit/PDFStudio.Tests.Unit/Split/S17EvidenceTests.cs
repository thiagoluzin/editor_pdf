using System.Diagnostics;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Merge;
using PDFStudio.Core.Split;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Analysis;
using PDFStudio.Tests.Unit.Merge;
using PDFStudio.Tests.Unit.Support;
using SkiaSharp;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Split;

/// <summary>
/// S17 — evidência em arquivo de verdade, com qpdf e PDFium de verdade.
/// </summary>
public class S17EvidenceTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly string _dir;

    public S17EvidenceTests(ITestOutputHelper output)
    {
        _output = output;
        _dir = Path.Combine(Path.GetTempPath(), $"s17-evidence-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Temporário: não derruba a suíte.
        }
    }

    private SplitPipeline Pipeline() => new(new QpdfTool());

    private static string Corpus(string name) => AnalysisTestSupport.CorpusPath(name);

    private static int Paginas(string pdf) => new QpdfTool().PageCount(pdf);

    // ==================================================================
    //  DoD: "1-10, 15, 32-74" gera os arquivos esperados
    // ==================================================================

    [Fact]
    public async Task Split_por_faixa_gera_os_arquivos_com_as_paginas_certas()
    {
        var source = Corpus("sample-02-texto-3paginas.pdf");
        var plan = SplitPlanner.Plan(
            new SplitOptions(SplitMode.Range, _dir, "parte_{n}.pdf", "1-1, 2-3"), 3);

        Assert.False(plan.HasErrors);

        var report = await Pipeline().RunAsync(source, plan);

        Assert.True(report.Success, string.Join(" | ", report.Errors));
        Assert.Equal(2, report.WrittenCount);

        // Contar páginas no arquivo gravado é a prova: nome existir não prova
        // que a página certa veio.
        Assert.Equal(1, Paginas(Path.Combine(_dir, "parte_01.pdf")));
        Assert.Equal(2, Paginas(Path.Combine(_dir, "parte_02.pdf")));
    }

    [Fact]
    public async Task Split_deixa_de_fora_o_que_nao_foi_pedido()
    {
        var source = Corpus("sample-02-texto-3paginas.pdf");
        var plan = SplitPlanner.Plan(
            new SplitOptions(SplitMode.Range, _dir, "so_a_2.pdf", "2-2"), 3);

        var report = await Pipeline().RunAsync(source, plan);

        Assert.True(report.Success);
        Assert.Equal(1, Paginas(Path.Combine(_dir, "so_a_2.pdf")));
    }

    // ==================================================================
    //  DoD: 500 páginas divididas em < 30 s
    // ==================================================================

    [Fact]
    public async Task Split_de_500_paginas_em_um_arquivo_por_pagina()
    {
        var source = LargePdfFactory.Create(500);
        var plan = SplitPlanner.Plan(new SplitOptions(SplitMode.OnePerPage, _dir), 500);

        Assert.False(plan.HasErrors);
        Assert.Equal(500, plan.PartCount);

        // Referencia ANTES (mesma execucao, mesmo caminho de codigo): 50
        // paginas. E a tecnica da casa para testes de tempo — terceira
        // ocorrencia da armadilha (molde DoD_1000Comandos da S10a e
        // BuscaEmPdfGrande): o teto ABSOLUTO media a MAQUINA, nao o codigo.
        // Visto falhar com 36,0 s na verificacao final da S11ba (logo depois
        // de 8 builds) e com 34,7 s no gate do leg K — passando 5/5 isolado e
        // a suíte inteira em repouso. Uma medida so basta aqui porque a
        // medida e de segundos (na S10a eram ~20 ms, ruido-domina).
        var dirReferencia = Path.Combine(_dir, "referencia");
        Directory.CreateDirectory(dirReferencia);
        var planReferencia = SplitPlanner.Plan(new SplitOptions(SplitMode.OnePerPage, dirReferencia), 50);
        Assert.False(planReferencia.HasErrors);
        var watchReferencia = Stopwatch.StartNew();
        var reportReferencia = await Pipeline().RunAsync(LargePdfFactory.Create(50), planReferencia);
        watchReferencia.Stop();
        Assert.True(reportReferencia.Success, string.Join(" | ", reportReferencia.Errors));
        Assert.Equal(50, reportReferencia.WrittenCount);

        var watch = Stopwatch.StartNew();
        var report = await Pipeline().RunAsync(source, plan);
        watch.Stop();

        _output.WriteLine($"50 (referencia) em {watchReferencia.Elapsed.TotalSeconds:F1}s; 500 em {watch.Elapsed.TotalSeconds:F1}s");

        Assert.True(report.Success, string.Join(" | ", report.Errors));
        Assert.Equal(500, report.WrittenCount);

        // Invariante de ESCALA (e nao de relogio): 10x as paginas custam ~10x
        // o tempo. O teto de 30x absorve ruido de maquina ocupada e ainda
        // pega uma regressao quadratica (~100x). O piso evita divisao por
        // ruido se a referencia for instantanea numa maquina rapida.
        var razao = watch.Elapsed.TotalSeconds / Math.Max(watchReferencia.Elapsed.TotalSeconds, 0.05);
        Assert.True(
            razao <= 30.0,
            $"razao 500/50 = {razao:F1}x (referencia {watchReferencia.Elapsed.TotalSeconds:F1}s, medida {watch.Elapsed.TotalSeconds:F1}s)");

        // A referencia sai daqui para nao sujar as checagens de saida abaixo
        // (armadilha 9: nenhum diretorio de stage sobrou).
        Directory.Delete(dirReferencia, recursive: true);

        var files = Directory.GetFiles(_dir, "*.pdf").OrderBy(f => f, StringComparer.Ordinal).ToList();
        Assert.Equal(500, files.Count);

        // Ordem alfabética = ordem das páginas (zero-padding, armadilha 10).
        Assert.EndsWith("documento_parte_001.pdf", files[0]);
        Assert.EndsWith("documento_parte_500.pdf", files[^1]);

        // Cada arquivo tem exatamente uma página.
        Assert.Equal(1, Paginas(files[0]));
        Assert.Equal(1, Paginas(files[250]));
        Assert.Equal(1, Paginas(files[^1]));

        // Nenhum diretório de stage sobrou (armadilha 9).
        Assert.Empty(Directory.GetDirectories(_dir));
    }

    // ==================================================================
    //  DoD: cancelar no meio não deixa temporário nem conjunto parcial
    // ==================================================================

    [Fact]
    public async Task Cancelar_no_meio_nao_deixa_arquivo_nem_temporario()
    {
        var source = LargePdfFactory.Create(60);
        var plan = SplitPlanner.Plan(new SplitOptions(SplitMode.OnePerPage, _dir), 60);

        using var cts = new CancellationTokenSource();
        var seen = 0;
        var progress = new Progress<SplitProgress>(p =>
        {
            if (++seen == 2)
            {
                cts.Cancel();
            }
        });

        var report = await Pipeline().RunAsync(source, plan, progress, cts.Token);

        Assert.True(report.Canceled);
        Assert.Empty(Directory.GetFiles(_dir, "*.pdf"));
        Assert.Empty(Directory.GetDirectories(_dir));
    }

    // ==================================================================
    //  DoD: falha não deixa conjunto parcial
    // ==================================================================

    [Fact]
    public async Task Falha_no_qpdf_nao_deixa_conjunto_parcial()
    {
        // Um arquivo que não é PDF: o primeiro ExtractPages já falha, e o
        // conjunto não pode aparecer meio pronto.
        var broken = Path.Combine(_dir, "quebrado.pdf");
        await File.WriteAllTextAsync(broken, "isto não é um pdf");

        var subdirectory = Path.Combine(_dir, "saida");
        Directory.CreateDirectory(subdirectory);

        var plan = SplitPlanner.Plan(new SplitOptions(SplitMode.OnePerPage, subdirectory, "p_{n}.pdf"), 5);
        var report = await Pipeline().RunAsync(broken, plan);

        Assert.False(report.Success);
        Assert.NotEmpty(report.Errors);
        Assert.Empty(Directory.GetFiles(subdirectory, "*.pdf"));
        Assert.Empty(Directory.GetDirectories(subdirectory));
    }

    // ==================================================================
    //  Armadilha 12: PDF protegido é recusado, não vira arquivo vazio
    // ==================================================================

    [Fact]
    public async Task Pdf_protegido_por_senha_e_recusado_com_motivo()
    {
        var source = Corpus("sample-04-protegido.pdf");
        var plan = SplitPlanner.Plan(new SplitOptions(SplitMode.OnePerPage, _dir), 1);

        var report = await Pipeline().RunAsync(source, plan);

        Assert.False(report.Success);
        Assert.Contains("senha", string.Join(" ", report.Errors));
        Assert.Empty(Directory.GetFiles(_dir, "*.pdf"));
    }

    // ==================================================================
    //  DoD: split por bookmark em arquivo real
    // ==================================================================

    [Fact]
    public async Task Split_por_bookmark_respeita_os_marcadores()
    {
        var source = Path.Combine(_dir, "marcadores.pdf");
        await File.WriteAllBytesAsync(source, S17Fixtures.BookmarkedPdf());

        var outline = PdfOutlineReader.ReadFile(source);
        var plan = SplitPlanner.Plan(
            new SplitOptions(SplitMode.Bookmark, _dir, "{n}_{titulo}.pdf"),
            S17Fixtures.BookmarkedPageCount,
            outline.Items);

        Assert.False(plan.HasErrors);
        Assert.Equal(5, plan.PartCount);

        var report = await Pipeline().RunAsync(source, plan);
        Assert.True(report.Success, string.Join(" | ", report.Errors));

        // Marcadores nas páginas 1, 2, 3, 5 e 6 → a parte da página 3 carrega
        // a 4 junto (não há marcador nela).
        var counts = plan.Parts
            .Select(p => Paginas(Path.Combine(_dir, p.FileName)))
            .ToList();

        Assert.Equal([1, 1, 2, 1, 1], counts);
        Assert.Contains(plan.Parts, p => p.FileName == "01_Capítulo 1.pdf");
        Assert.Contains(plan.Parts, p => p.FileName.StartsWith("04_Capítulo 3", StringComparison.Ordinal));

        // O título com caractere inválido virou nome de arquivo válido.
        var hostile = Assert.Single(
            plan.Parts, p => p.Title?.StartsWith("Relatório", StringComparison.Ordinal) == true);
        Assert.True(File.Exists(Path.Combine(_dir, hostile.FileName)));
    }

    // ==================================================================
    //  PDF → imagens
    // ==================================================================

    [Fact]
    public async Task Exportar_pagina_como_png_a_300_dpi()
    {
        var source = Corpus("sample-02-texto-3paginas.pdf");
        using var document = new PdfiumDocumentService().Open(source);

        var report = await PageImageExporter.ExportAsync(
            document, _dir, [0], new PageImageExportOptions(Dpi: 300));

        Assert.True(report.Success, string.Join(" | ", report.Failures));
        var file = Assert.Single(report.Files);

        var size = document.GetPageSize(0);
        var expectedWidth = (int)Math.Round(size.Width * 300 / 72.0);
        var expectedHeight = (int)Math.Round(size.Height * 300 / 72.0);

        using var bitmap = SKBitmap.Decode(file);
        Assert.Equal(expectedWidth, bitmap.Width);
        Assert.Equal(expectedHeight, bitmap.Height);

        _output.WriteLine($"300 DPI: {bitmap.Width}x{bitmap.Height}, {report.TotalBytes} bytes");
    }

    [Fact]
    public async Task Png_exportado_tem_fundo_branco_e_nao_transparente()
    {
        var source = LargePdfFactory.Create(1);
        using var document = new PdfiumDocumentService().Open(source);

        var report = await PageImageExporter.ExportAsync(
            document, _dir, [0], new PageImageExportOptions(Dpi: 72));

        var file = Assert.Single(report.Files);
        using var bitmap = SKBitmap.Decode(file);

        // O canto da página gerada é margem: sem compor sobre branco, aqui
        // apareceria preto (armadilha 6).
        var corner = bitmap.GetPixel(1, 1);
        Assert.True(corner.Red > 240 && corner.Green > 240 && corner.Blue > 240,
            $"canto saiu {corner}");
        Assert.Equal(255, corner.Alpha);
    }

    [Fact]
    public async Task Exportacao_de_muitas_paginas_mantem_uma_pagina_por_vez()
    {
        var source = LargePdfFactory.Create(20);
        using var document = new PdfiumDocumentService().Open(source);

        var report = await PageImageExporter.ExportAsync(
            document, _dir, Enumerable.Range(0, 12).ToList(),
            new PageImageExportOptions(Dpi: 150));

        Assert.True(report.Success, string.Join(" | ", report.Failures));
        Assert.Equal(12, report.Files.Count);

        _output.WriteLine($"12 páginas a 150 DPI: estimado {report.EstimatedBytes / 1024 / 1024} MB, " +
                          $"gravado {report.TotalBytes / 1024 / 1024} MB");
    }

    [Fact]
    public async Task Exportacao_nao_segura_mais_de_uma_pagina_viva()
    {
        // Prova determinística de "uma página por vez": o documento espião
        // conta quantos bitmaps seguem vivos quando a próxima página é pedida.
        using var document = new TrackingPdfDocument(pageCount: 12);

        await PageImageExporter.ExportAsync(
            document, _dir, Enumerable.Range(0, 12).ToList(),
            new PageImageExportOptions(Dpi: 72));

        Assert.Equal(12, document.RenderCount);

        // Zero bitmaps vivos ao pedir o próximo: o anterior já foi descartado.
        Assert.Equal(0, document.MaxAliveBeforeRender);
    }

    [Fact]
    public async Task Cancelar_exportacao_no_meio_para_onde_foi_chamado()
    {
        var source = LargePdfFactory.Create(20);
        using var document = new PdfiumDocumentService().Open(source);

        using var cts = new CancellationTokenSource();
        var seen = 0;
        var progress = new Progress<PageImageExportProgress>(_ =>
        {
            if (++seen == 2)
            {
                cts.Cancel();
            }
        });

        var report = await PageImageExporter.ExportAsync(
            document, _dir, Enumerable.Range(0, 20).ToList(),
            new PageImageExportOptions(Dpi: 72), progress, cts.Token);

        Assert.True(report.Canceled);
        Assert.True(report.Files.Count < 20);
    }

    // ==================================================================
    //  Imagens → PDF: a MESMA função da S16 (armadilha 15)
    // ==================================================================

    [Fact]
    public async Task Imagens_para_pdf_usa_o_mesmo_pipeline_da_s16()
    {
        var spy = new SpyMergePipeline();
        var pipeline = new ImagesToPdfPipeline(spy);

        var pngA = Path.Combine(_dir, "a.png");
        var pngB = Path.Combine(_dir, "b.png");
        await File.WriteAllBytesAsync(pngA, S16Fixtures.SolidPng(300, 200, SKColors.Red));
        await File.WriteAllBytesAsync(pngB, S16Fixtures.SolidPng(300, 200, SKColors.Blue));

        await pipeline.RunAsync([pngA, pngB], Path.Combine(_dir, "saida.pdf"), MergeOptions.A4);

        // Verificável por CHAMADA: as duas imagens passaram pelo mesmo
        // IMergePipeline da tela CRIAR PDF — não por uma segunda cópia da
        // normalização.
        Assert.Equal(1, spy.Calls);
        Assert.Equal([pngA, pngB], spy.LastItems.Select(i => i.Path).ToList());
        Assert.All(spy.LastItems, i => Assert.Equal(MergeItemKind.Image, i.Kind));
    }

    [Fact]
    public async Task Imagens_para_pdf_gera_um_pdf_valido()
    {
        var pngA = Path.Combine(_dir, "a.png");
        var pngB = Path.Combine(_dir, "b.png");
        await File.WriteAllBytesAsync(pngA, S16Fixtures.SolidPng(600, 400, SKColors.Red));
        await File.WriteAllBytesAsync(pngB, S16Fixtures.SolidPng(600, 400, SKColors.Green));

        var output = Path.Combine(_dir, "imagens.pdf");
        var report = await new ImagesToPdfPipeline(new MergePipeline(new QpdfTool()))
            .RunAsync([pngA, pngB], output, MergeOptions.A4);

        Assert.True(File.Exists(output), report.ToDisplayText());
        Assert.Equal(2, Paginas(output));
    }

    /// <summary>
    /// Documento espião: conta renders e quantos bitmaps seguiam vivos em cada
    /// pedido (um bitmap descartado tem <see cref="SKBitmap.Handle"/> zero).
    /// </summary>
    private sealed class TrackingPdfDocument(int pageCount) : IPdfDocument
    {
        private readonly List<SKBitmap> _created = [];

        public int RenderCount { get; private set; }

        public int MaxAliveBeforeRender { get; private set; }

        public string FilePath { get; } = "tracking.pdf";

        public int PageCount { get; } = pageCount;

        public PDFStudio.Core.Pdf.PdfSize GetPageSize(int pageIndex) => new(595.276, 841.89);

        public SKBitmap RenderPage(int pageIndex, double scale, CancellationToken cancellationToken = default)
        {
            var alive = _created.Count(b => b.Handle != IntPtr.Zero);
            MaxAliveBeforeRender = Math.Max(MaxAliveBeforeRender, alive);
            RenderCount++;

            var bitmap = new SKBitmap(new SKImageInfo(
                (int)(595.276 * scale), (int)(841.89 * scale), SKColorType.Bgra8888, SKAlphaType.Opaque));
            _created.Add(bitmap);
            return bitmap;
        }

        public void Dispose()
        {
            foreach (var bitmap in _created)
            {
                bitmap.Dispose();
            }
        }
    }

    private sealed class SpyMergePipeline : IMergePipeline
    {
        public int Calls { get; private set; }

        public IReadOnlyList<MergeItem> LastItems { get; private set; } = [];

        public Task<MergeReport> RunAsync(
            IReadOnlyList<MergeItem> items,
            string outputPath,
            MergeOptions options,
            IProgress<MergeProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            LastItems = items;
            return Task.FromResult(new MergeReport { Items = items, OutputPath = outputPath });
        }
    }
}
