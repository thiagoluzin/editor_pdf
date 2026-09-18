using PDFStudio.Analysis;
using PDFStudio.Layout;
using PDFStudio.Tests.Unit.Analysis;

namespace PDFStudio.Tests.Unit.Layout;

/// <summary>
/// S21 — o texto que o motor reconstroi do <b>corpus real</b> nao tem espaco
/// onde nao pode haver.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que esta varredura existe.</b> O <c>LineBuilder</c> insere o espaco que
/// o produtor implicou mas nao escreveu, e a decisao e geometrica: a lacuna entre
/// a <b>tinta</b> do objeto anterior e a do seguinte passa de <c>0,28 x corpo</c>.
/// Como a caixa do modelo e a tinta (medido: <c>:</c> e <c>.</c> medem 1,56 pt,
/// <c>a</c> mede 5,57 pt), um caractere de tinta estreita isolado num objeto
/// proprio deixaria uma lacuna grande o bastante para virar espaco. O corpus nao
/// tem esse caso — e este teste e o que garante que continua nao tendo.
/// </para>
/// <para>
/// <b>A lista de padroes e de impossibilidades da lingua, nao de estilo.</b>
/// <c>"palavra ."</c>, <c>"palavra ,"</c> e <c>"palavra :"</c> nao existem em
/// portugues; se aparecerem, o motor inventou um espaco. O hifen fica
/// <b>fora</b>: <c>"Parte A - primeiro stream"</c> e legitimo e aparece 9 vezes
/// no corpus.
/// </para>
/// </remarks>
public sealed class S21CorpusTextTests
{
    /// <summary>Sequencias que nao podem existir numa linha reconstruida.</summary>
    private static readonly string[] Impossiveis = [" :", " .", " ,", " ;", " !", " ?", " )", "( "];

    [Fact]
    public void Corpus_TextoReconstruido_NaoTemEspacoAntesDePontuacao()
    {
        var linhas = TodasAsLinhas();
        var achados = new List<string>();

        foreach (var (arquivo, texto) in linhas)
        {
            foreach (var padrao in Impossiveis)
            {
                if (texto.Contains(padrao, StringComparison.Ordinal))
                {
                    achados.Add($"{arquivo}: [{padrao}] -> \"{texto}\"");
                    break;
                }
            }
        }

        Assert.Empty(achados);
    }

    /// <summary>
    /// Guarda de vacuidade: prova que a varredura acima mediu alguma coisa.
    /// </summary>
    /// <remarks>
    /// Sem isto, um corpus que deixasse de ser lido (caminho errado, analise
    /// falhando em silencio) faria o teste acima passar com zero linhas — verde
    /// sem ter medido nada, que e o pior resultado possivel.
    /// </remarks>
    [Fact]
    public void Corpus_FoiLidoDeVerdade()
    {
        var linhas = TodasAsLinhas();

        Assert.True(linhas.Count >= 100, $"apenas {linhas.Count} linhas reconstruidas no corpus");
        Assert.True(linhas.Select(l => l.Arquivo).Distinct().Count() >= 20,
            "o corpus tem de contribuir com pelo menos 20 arquivos");
    }

    /// <summary>
    /// O caso que a regra de espaco mais arrisca: pontuacao no meio da linha,
    /// vinda de um produtor que quebra o texto em muitos objetos.
    /// </summary>
    [Fact]
    public void Chromium_LinhaComDoisPontos_NaoGanhaEspacoAntes()
    {
        var linhas = TodasAsLinhas()
            .Where(l => l.Arquivo == "real-01-chromium.pdf" && l.Texto.Contains(':', StringComparison.Ordinal))
            .ToList();

        Assert.NotEmpty(linhas);
        Assert.All(linhas, l => Assert.DoesNotContain(" :", l.Texto, StringComparison.Ordinal));
    }

    private static List<(string Arquivo, string Texto)> TodasAsLinhas()
    {
        var resultado = new List<(string, string)>();

        foreach (var caminho in AnalysisTestSupport.CorpusFiles)
        {
            var arquivo = Path.GetFileName(caminho);
            var modelo = new PdfAnalyzer().Analyze(caminho);

            foreach (var page in modelo.Pages)
            {
                foreach (var linha in LineBuilder.Build(page, LayoutOptions.Default))
                {
                    resultado.Add((arquivo, linha.Text));
                }
            }
        }

        return resultado;
    }
}
