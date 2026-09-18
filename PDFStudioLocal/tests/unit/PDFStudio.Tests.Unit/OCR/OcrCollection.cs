using Xunit;

namespace PDFStudio.Tests.Unit.OCR;

/// <summary>
/// Agrupa os testes de OCR numa unica colecao, serializada.
/// </summary>
/// <remarks>
/// <b>Por que serializar.</b> O OCR e o unico teste da suíte que usa CPU de
/// verdade por muitos segundos. Solto em varias colecoes paralelas, ele toma
/// nucleos que um teste de <b>orcamento de tempo</b> de outra sessao precisa:
/// <c>SearchIndexTests.BuscaEmPdfGrande_DeveCompletarRapido</c> faz 9 s isolado
/// e passava de 30 s — o orcamento dele — com o OCR rodando junto, sem que
/// houvesse defeito algum em nenhum dos dois lados.
/// </remarks>
/// <para>
/// <b>Por que nao aliviar o orcamento do outro teste.</b> Aquele numero e uma
/// definicao de pronto da S06 ("300 mil termos em menos de 30 s"). Afrouxa-lo
/// para caber no OCR esconderia uma regressao de desempenho real da busca. O
/// custo tem de ficar com quem chegou depois.
/// </para>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class OcrCollection
{
    public const string Name = "OCR (S19)";
}
