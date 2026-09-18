using PDFStudio.DocumentModel;

namespace PDFStudio.Tests.Unit.Analysis;

/// <summary>
/// Armadilha nº 10 da S09: <b>a cor pode nao ser RGB</b>.
/// </summary>
/// <remarks>
/// <para>
/// O que foi <b>medido</b> no PdfPig (0.1.16), e que este arquivo fixa:
/// </para>
/// <list type="bullet">
/// <item>Existem 5 implementacoes de <c>IColor</c>: <c>GrayColor</c>,
/// <c>RGBColor</c>, <c>CMYKColor</c>, <c>TilingPatternColor</c> e
/// <c>ShadingPatternColor</c> — as duas ultimas derivam de <c>PatternColor</c>.</item>
/// <item>Em <c>PatternColor</c>, <c>ToRGBValues()</c> <b>lanca</b>
/// <c>InvalidOperationException</c> ("Cannot call ToRGBValues in a Pattern
/// color"). Nao devolve um valor errado: nao devolve valor nenhum.</item>
/// <item><c>/Separation</c> e <c>/ICCBased</c> <b>sao</b> resolvidos pelo PdfPig
/// (tint transform e espaco alternativo) e chegam como <c>RGBColor</c>.</item>
/// </list>
/// <para>
/// Consequencia antes da correcao: a excecao subia ate o <c>try</c> do
/// <c>BuildPage</c> e a <b>pagina inteira</b> era descartada com
/// <c>AnalysisFailed</c>. Um titulo com preenchimento de padrao apagava todo o
/// texto, as imagens e os paths da pagina.
/// </para>
/// </remarks>
public sealed class UnresolvedColorTests
{
    private const string Sample = "hard-17-cor-nao-resolvida.pdf";

    /// <summary>
    /// <b>O teste de regressao.</b> A pagina com padrao tem que chegar inteira:
    /// sem ela, a correcao poderia "resolver" o problema simplesmente
    /// engolindo a pagina.
    /// </summary>
    [Fact]
    public void Hard17_PaginaChegaInteira_ComPadraoNoTextoEPath()
    {
        var page = AnalysisTestSupport.Analyze(Sample).Pages[0];

        Assert.False(page.AnalysisFailed);
        Assert.Equal(5, page.TextObjects.Count);

        // O retangulo decorativo preenchido pelo mesmo padrao: e o outro
        // chamador de ToModelColor (BuildVectorPaths), que tambem lancava.
        Assert.Single(page.VectorPaths);
        Assert.True(page.VectorPaths[0].IsFilled);
    }

    /// <summary>O padrao de tiling (<c>PatternType 1</c>) nao tem RGB: fica marcado.</summary>
    [Fact]
    public void Hard17_PadraoDeTiling_MarcadoComoCorNaoResolvida()
    {
        var text = AnalysisTestSupport.TextContaining(Sample, "Padrao de tiling");

        Assert.True(text.FillColorUnresolved);
        Assert.NotNull(text.FillColorOperator);
        Assert.Contains("/Pattern cs", text.FillColorOperator!, StringComparison.Ordinal);
        Assert.Contains("/P1 scn", text.FillColorOperator!, StringComparison.Ordinal);
    }

    /// <summary>O padrao de sombreamento (<c>PatternType 2</c>) tambem nao tem RGB.</summary>
    [Fact]
    public void Hard17_PadraoDeDegrade_MarcadoComoCorNaoResolvida()
    {
        var text = AnalysisTestSupport.TextContaining(Sample, "Padrao de degrade");

        Assert.True(text.FillColorUnresolved);
        Assert.Contains("/P2 scn", text.FillColorOperator!, StringComparison.Ordinal);
    }

    /// <summary>
    /// Controle: <c>/Separation</c> <b>e</b> resolvido pelo PdfPig (tint
    /// transform para DeviceRGB). Marcar isto como "nao resolvida" seria tao
    /// errado quanto inventar RGB para o padrao.
    /// </summary>
    [Fact]
    public void Hard17_Separacao_NaoEhMarcadaComoNaoResolvida()
    {
        var text = AnalysisTestSupport.TextContaining(Sample, "Separacao resolvida");

        Assert.False(text.FillColorUnresolved);
        Assert.Equal(ModelColor.FromGray(0.35), text.FillColor);
    }

    /// <summary>
    /// Controle: cor DeviceRGB normal continua resolvida — e o <c>Q</c>
    /// restaurou o espaco de cor, entao este texto <b>nao</b> herda o padrao do
    /// bloco anterior. Cor e espaco de cor sao estado grafico (ISO 32000-1
    /// Tabela 52).
    /// </summary>
    [Fact]
    public void Hard17_RgbDepoisDoQ_NaoHerdaOPadrao()
    {
        var text = AnalysisTestSupport.TextContaining(Sample, "Depois do Q volta ao RGB");

        Assert.False(text.FillColorUnresolved);
        Assert.Equal(ModelColor.FromRgb(0.20, 0.35, 0.90), text.FillColor);
        Assert.DoesNotContain("scn", text.FillColorOperator ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>
    /// O texto do operador mostrado no painel e o do <b>arquivo</b>, nao uma
    /// reconstrucao.
    /// </summary>
    /// <remarks>
    /// A amostra escreve <c>0.20 0.35 0.90 rg</c> de proposito: o
    /// <c>NumericToken</c> do PdfPig normaliza a grafia (<c>0.20</c> vira
    /// <c>0.2</c>, medido), entao uma reconstrucao a partir dos tokens daria
    /// <c>0.2 0.35 0.9 rg</c> e <b>falharia</b> aqui. O corte dos bytes do
    /// stream e o que faz a assercao passar.
    /// </remarks>
    [Fact]
    public void Hard17_OperadorDeCor_EhOByteExatoDoArquivo()
    {
        var text = AnalysisTestSupport.TextContaining(Sample, "Depois do Q volta ao RGB");

        Assert.Equal("0.20 0.35 0.90 rg", text.FillColorOperator);
    }

    /// <summary>
    /// O operador mostrado tem que existir de verdade no stream — senao o painel
    /// estaria exibindo um texto que o arquivo nao contem.
    /// </summary>
    [Fact]
    public void Hard17_OperadorDeCor_AparecNoStreamDecodificado()
    {
        var text = AnalysisTestSupport.TextContaining(Sample, "Padrao de tiling");
        var stream = AnalysisTestSupport.DecodePageContentStream(Sample, 0);
        var content = System.Text.Encoding.Latin1.GetString(stream);

        Assert.Contains(text.FillColorOperator!, content, StringComparison.Ordinal);
    }

    /// <summary>
    /// Um aviso por objeto com cor nao resolvida — e nenhum para os controles.
    /// </summary>
    [Fact]
    public void Hard17_DiagnosticoDeCorNaoResolvida_ApenasNosDoisPadroes()
    {
        var page = AnalysisTestSupport.Analyze(Sample).Pages[0];
        var warnings = page.Diagnostics
            .Where(d => d.Code == AnalysisCodes.UnresolvedColor)
            .ToList();

        Assert.Equal(2, warnings.Count);
        Assert.All(warnings, w => Assert.Equal(DiagnosticSeverity.Warning, w.Severity));

        // O contexto tem que nomear o tipo do PdfPig: e o que explica o motivo.
        Assert.Contains(warnings, w => w.Context?.Contains("TilingPatternColor", StringComparison.Ordinal) == true);
        Assert.Contains(warnings, w => w.Context?.Contains("ShadingPatternColor", StringComparison.Ordinal) == true);
    }

    /// <summary>
    /// Invariante no corpus inteiro, nas duas direcoes: so um <c>scn</c> de
    /// padrao produz cor nao resolvida, e todo padrao produz cor nao resolvida.
    /// </summary>
    /// <remarks>
    /// A direcao "so padrao" e a que impede o inspetor de marcar como nao
    /// resolvida uma cor que ele simplesmente nao soube ler.
    /// </remarks>
    [Fact]
    public void Corpus_Inteiro_CorNaoResolvidaSoVemDePadrao()
    {
        var problems = new List<string>();
        var checkedObjects = 0;
        var unresolvedSeen = 0;

        foreach (var path in AnalysisTestSupport.CorpusFiles)
        {
            var model = AnalysisTestSupport.Analyze(Path.GetFileName(path));
            if (model.IsEncrypted)
            {
                continue;
            }

            foreach (var text in model.Pages.SelectMany(p => p.TextObjects))
            {
                checkedObjects++;
                var op = text.FillColorOperator ?? string.Empty;

                if (text.FillColorUnresolved)
                {
                    unresolvedSeen++;
                }

                if (text.FillColorUnresolved && !op.Contains("scn", StringComparison.Ordinal))
                {
                    problems.Add($"marcado sem scn: {text.Id} \"{text.OriginalText}\" op=\"{op}\"");
                }

                if (op.Contains("/Pattern cs", StringComparison.Ordinal) && !text.FillColorUnresolved)
                {
                    problems.Add($"padrao nao marcado: {text.Id} \"{text.OriginalText}\" op=\"{op}\"");
                }
            }
        }

        Assert.Empty(problems);

        // Sem isto o invariante poderia estar passando por vacuidade: se nenhum
        // objeto do corpus tivesse padrao, "so padrao e nao resolvido" seria
        // verdade trivialmente.
        Assert.True(
            unresolvedSeen >= 2,
            $"o corpus nao exercita a armadilha: {unresolvedSeen} objeto(s) com cor nao resolvida");
        Assert.True(
            checkedObjects >= AnalysisTestSupport.CorpusFiles.Count,
            $"corpus pequeno demais: {checkedObjects} objeto(s) em {AnalysisTestSupport.CorpusFiles.Count} arquivo(s)");
    }

    /// <summary>
    /// Nenhuma pagina do corpus pode falhar por causa de cor. Antes da correcao,
    /// <c>hard-17</c> inteira era descartada.
    /// </summary>
    [Fact]
    public void Corpus_Inteiro_NenhumaPaginaFalhaPorCausaDeCor()
    {
        var failures = new List<string>();

        foreach (var path in AnalysisTestSupport.CorpusFiles)
        {
            var fileName = Path.GetFileName(path);
            var model = AnalysisTestSupport.Analyze(fileName);
            if (model.IsEncrypted)
            {
                continue;
            }

            foreach (var page in model.Pages)
            {
                if (page.AnalysisFailed)
                {
                    failures.Add($"{fileName} p{page.PageIndex}");
                }
            }
        }

        Assert.Empty(failures);
    }

    /// <summary>
    /// Distingue "tratamos a cor" de "engolimos a excecao".
    /// </summary>
    /// <remarks>
    /// Se a guarda de <c>TryToModelColor</c> nao existisse, o resultado tambem
    /// seria uma pagina sem erro visivel — mas com um diagnostico
    /// <c>ObjectFailed</c> carregando a mensagem do PdfPig. Procurar essa
    /// mensagem e o que prova que a excecao deixou de ser lancada, em vez de
    /// apenas capturada mais acima.
    /// </remarks>
    [Fact]
    public void Corpus_Inteiro_NenhumaExcecaoDeCorViraObjetoIsolado()
    {
        var leaked = new List<string>();

        foreach (var path in AnalysisTestSupport.CorpusFiles)
        {
            var fileName = Path.GetFileName(path);
            var model = AnalysisTestSupport.Analyze(fileName);

            foreach (var page in model.Pages)
            {
                foreach (var diagnostic in page.Diagnostics)
                {
                    if (diagnostic.Code == AnalysisCodes.ObjectFailed
                        && (diagnostic.Context?.Contains("ToRGBValues", StringComparison.Ordinal) == true
                            || diagnostic.Message.Contains("ToRGBValues", StringComparison.Ordinal)))
                    {
                        leaked.Add($"{fileName} p{page.PageIndex}: {diagnostic.Message} ({diagnostic.Context})");
                    }
                }
            }
        }

        Assert.Empty(leaked);
    }
}
