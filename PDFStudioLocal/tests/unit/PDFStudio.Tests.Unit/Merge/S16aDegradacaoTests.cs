using PDFStudio.Core.Editing;
using PDFStudio.Core.Merge;
using PDFStudio.Tests.Unit.Analysis;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Merge;

/// <summary>
/// S16a — degradação honesta: sem conversor (ou com ele quebrado), o merge
/// continua e o relatório diz <b>quais</b> itens ficaram de fora e <b>por quê</b>.
/// </summary>
/// <remarks>
/// <para>
/// Estes testes usam conversores <b>falsos</b> e por isso rodam em qualquer
/// máquina — inclusive numa sem LibreOffice, que é exatamente o caso que a
/// segunda linha do DoD descreve. A contrapartida é que eles provam a fiação do
/// pipeline, não a conversão: a conversão de verdade é
/// <c>S16aOfficeTests</c>, que exige o LibreOffice instalado.
/// </para>
/// <para>
/// <b>Sem conversor não é erro de configuração, é estado da máquina.</b> O
/// usuário que nunca instalou o LibreOffice precisa de um merge que funcione
/// com PDF, imagem e TXT, mais uma linha dizendo o que ficou de fora — não de
/// um lote inteiro abortado por causa de um arquivo.
/// </para>
/// </remarks>
public class S16aDegradacaoTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), $"s16a-deg-{Guid.NewGuid():N}")).FullName;

    // ==================================================================
    //  DoD 2: sem LibreOffice o lote segue e o relatório é claro
    //
    //  Os Office daqui são ARQUIVOS QUAISQUER com a extensão certa: o conversor
    //  é falso, então ninguém lê o conteúdo. O que se mede é o caminho do
    //  pipeline, e ele depende da extensão, não dos bytes.
    // ==================================================================

    [Fact]
    public async Task Sem_conversor_o_office_fica_de_fora_com_motivo_e_o_lote_segue()
    {
        var itens = new[]
        {
            new MergeItem { Path = CopiarPdfDoCorpus("real-02-word.pdf"), Kind = MergeItemKind.Pdf },
            new MergeItem { Path = Criar("nota.docx"), Kind = MergeItemKind.Office },
        };

        var saida = Path.Combine(_dir, "sem-office.pdf");
        var relatorio = await new MergePipeline(new FakeQpdf())
            .RunAsync(itens, saida, MergeOptions.A4);

        output.WriteLine(relatorio.ToDisplayText());

        // O lote NÃO abortou: o PDF de saída existe e o item PDF entrou.
        Assert.True(File.Exists(saida));
        Assert.False(itens[0].Failed);

        // O Office ficou de fora, COM motivo — e o motivo aponta a saída.
        Assert.True(itens[1].Failed);
        Assert.NotNull(itens[1].FailureReason);
        Assert.Contains("conversor", itens[1].FailureReason, StringComparison.Ordinal);
        Assert.Contains("docs/INSTALACAO.md", itens[1].FailureReason, StringComparison.Ordinal);

        // O relatório mostra isso: de nada adianta o motivo existir no objeto e
        // não chegar na tela.
        var texto = relatorio.ToDisplayText();
        Assert.Contains("nota.docx", texto, StringComparison.Ordinal);
        Assert.Contains("não entraram", texto, StringComparison.Ordinal);
        Assert.Single(relatorio.Failed);
    }

    [Fact]
    public async Task Conversor_indisponivel_diz_que_o_libreoffice_nao_esta_instalado()
    {
        var itens = new[] { new MergeItem { Path = Criar("nota.docx"), Kind = MergeItemKind.Office } };

        var relatorio = await new MergePipeline(new FakeQpdf(), new ConversorFalso(disponivel: false))
            .RunAsync(itens, Path.Combine(_dir, "vazio.pdf"), MergeOptions.A4);

        output.WriteLine(relatorio.ToDisplayText());

        // A mensagem distingue "não configurado" (teste acima) de "instalado em
        // lugar nenhum" (este): são dois estados diferentes da máquina.
        Assert.NotNull(itens[0].FailureReason);
        Assert.Contains("LibreOffice", itens[0].FailureReason, StringComparison.Ordinal);
        Assert.Contains("não está instalado", itens[0].FailureReason, StringComparison.Ordinal);

        // Nada entrou: não se grava um PDF de zero páginas.
        Assert.Null(relatorio.OutputPath);
    }

    [Fact]
    public async Task Formato_nao_validado_e_recusado_sem_invocar_o_conversor()
    {
        var itens = new[] { new MergeItem { Path = Criar("antigo.doc"), Kind = MergeItemKind.Office } };
        var conversor = new ConversorFalso();

        var relatorio = await new MergePipeline(new FakeQpdf(), conversor)
            .RunAsync(itens, Path.Combine(_dir, "x.pdf"), MergeOptions.A4);

        output.WriteLine(relatorio.ToDisplayText());

        // Recusou ANTES de abrir processo: um subprocesso por arquivo que nunca
        // vai converter é o custo que esta checagem evita.
        Assert.Equal(0, conversor.Chamadas);

        Assert.NotNull(itens[0].FailureReason);
        Assert.Contains(".doc", itens[0].FailureReason, StringComparison.Ordinal);
        Assert.Contains("não foi validado", itens[0].FailureReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Timeout_de_um_item_nao_aborta_o_lote()
    {
        var itens = new[]
        {
            new MergeItem { Path = Criar("a.docx"), Kind = MergeItemKind.Office },
            new MergeItem { Path = CopiarPdfDoCorpus("real-02-word.pdf"), Kind = MergeItemKind.Pdf },
            new MergeItem { Path = Criar("b.docx"), Kind = MergeItemKind.Office },
        };

        var conversor = new ConversorFalso(converter: (_, _) =>
            throw new TimeoutException("o LibreOffice excedeu 3s e foi encerrado"));

        var saida = Path.Combine(_dir, "parcial.pdf");
        var relatorio = await new MergePipeline(new FakeQpdf(), conversor)
            .RunAsync(itens, saida, MergeOptions.A4);

        output.WriteLine(relatorio.ToDisplayText());

        // Os DOIS office falharam, cada um com o seu motivo...
        Assert.Equal(2, relatorio.Failed.Count);
        Assert.All(relatorio.Failed, item =>
            Assert.Contains("excedeu", item.FailureReason!, StringComparison.Ordinal));

        // ...e o lote seguiu: o PDF entrou e a saída existe.
        Assert.False(itens[1].Failed);
        Assert.True(File.Exists(saida));
        Assert.Equal(2, conversor.Chamadas);
    }

    [Fact]
    public async Task Conversor_que_converte_faz_o_office_entrar_no_merge()
    {
        var itens = new[] { new MergeItem { Path = Criar("nota.docx"), Kind = MergeItemKind.Office } };

        var conversor = new ConversorFalso(converter: (_, destino) =>
        {
            File.Copy(AnalysisTestSupport.CorpusPath("real-02-word.pdf"), destino, overwrite: true);
            return ExternalConversionResult.Ok(destino);
        });

        var saida = Path.Combine(_dir, "com-office.pdf");
        var relatorio = await new MergePipeline(new FakeQpdf(), conversor)
            .RunAsync(itens, saida, MergeOptions.A4);

        output.WriteLine(relatorio.ToDisplayText());

        Assert.False(relatorio.HasFailures);
        Assert.True(File.Exists(saida));
        Assert.Equal(1, relatorio.PageCount);

        // O item Office passa pelo mesmo caminho dos demais normalizadores:
        // ganha caminho intermediário e contagem de páginas.
        Assert.NotNull(itens[0].NormalizedPath);
        Assert.Equal(1, itens[0].PageCount);
    }

    // ==================================================================
    //  Apoio
    // ==================================================================

    private string Criar(string nome)
    {
        var caminho = Path.Combine(_dir, nome);
        File.WriteAllText(caminho, "conteudo irrelevante: o conversor e falso");
        return caminho;
    }

    private string CopiarPdfDoCorpus(string nome)
    {
        var destino = Path.Combine(_dir, nome);
        File.Copy(AnalysisTestSupport.CorpusPath(nome), destino, overwrite: true);
        return destino;
    }

    /// <summary>
    /// Conversor de mentira: conta chamadas e devolve o que o teste mandar.
    /// </summary>
    private sealed class ConversorFalso : IExternalConverter
    {
        private readonly Func<string, string, ExternalConversionResult>? _converter;

        public ConversorFalso(
            bool disponivel = true,
            IReadOnlySet<string>? extensoes = null,
            Func<string, string, ExternalConversionResult>? converter = null)
        {
            Disponivel = disponivel;
            Extensoes = extensoes
                ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".docx", ".xlsx", ".pptx" };
            _converter = converter;
        }

        private bool Disponivel { get; }

        public int Chamadas { get; private set; }

        private IReadOnlySet<string> Extensoes { get; }

        public bool IsAvailable => Disponivel;

        public string? ExecutablePath => Disponivel ? "fake" : null;

        public string? Version => Disponivel ? "0.0-fake" : null;

        public IReadOnlySet<string> SupportedExtensions => Extensoes;

        public ExternalConversionResult ConvertToPdf(
            string sourcePath, string outputPath, CancellationToken cancellationToken = default)
        {
            Chamadas++;
            return _converter is not null
                ? _converter(sourcePath, outputPath)
                : ExternalConversionResult.Ok(outputPath);
        }
    }

    /// <summary>
    /// qpdf de mentira: o merge precisa que o arquivo de saída <b>exista</b>,
    /// porque o pipeline faz o <c>File.Move</c> do temporário para o destino.
    /// </summary>
    private sealed class FakeQpdf : IQpdfTool
    {
        public bool IsAvailable => true;

        public string? ExecutablePath => "fake";

        public int PageCount(string pdfPath) => 1;

        public QpdfResult ExtractPages(
            string sourcePdf, string outputPdf, IReadOnlyList<int> oneBasedPageNumbers) =>
            throw new NotSupportedException("o merge nao extrai paginas");

        public QpdfResult SplitPages(string sourcePdf, string outputPattern, int pagesPerFile) =>
            throw new NotSupportedException("o merge nao divide");

        public QpdfResult Merge(
            IReadOnlyList<string> inputPdfs, string outputPdf, CancellationToken cancellationToken = default)
        {
            File.WriteAllText(outputPdf, "%PDF-1.7 falso");
            return new QpdfResult(0, string.Empty, string.Empty, "fake");
        }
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
}
