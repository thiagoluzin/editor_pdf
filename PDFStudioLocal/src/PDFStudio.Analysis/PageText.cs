using PDFStudio.Core.Pdf;

namespace PDFStudio.Analysis;

/// <summary>
/// Uma palavra no texto extraido de uma pagina, com seu retangulo de origem.
/// </summary>
/// <remarks>
/// O retangulo esta em <b>pontos PDF do MediaBox, sem rotacao</b>: origem no
/// canto inferior-esquerdo, eixo Y para cima. Quem converte para pixels e a
/// <see cref="PageGeometry"/>, que aplica a rotacao uma unica vez.
/// </remarks>
public readonly record struct WordBox(string Text, PdfRect Bounds);

/// <summary>Texto de uma pagina, ja na forma que o viewer consome.</summary>
/// <remarks>
/// <para>
/// As palavras vem no espaco do <b>MediaBox sem rotacao</b>. A pagina pode
/// estar rotacionada no PDF (<c>/Rotate 90</c>, por exemplo): nesse caso
/// <see cref="Rotation"/> diz quanto, e <see cref="PageWidthPt"/> /
/// <see cref="PageHeightPt"/> dao o MediaBox — nao o tamanho exibido.
/// </para>
/// <para>
/// Descrever o espaco junto com os dados evita a pergunta "esta caixa ja vem
/// girada?". Foi exatamente essa duvida que produziu o destaque fora do lugar
/// na primeira versao da S06.
/// </para>
/// </remarks>
public sealed class PageText
{
    public PageText(
        int pageIndex,
        IReadOnlyList<WordBox> words,
        double pageWidthPt = 0,
        double pageHeightPt = 0,
        int rotation = 0)
    {
        PageIndex = pageIndex;
        Words = words;
        PageWidthPt = pageWidthPt;
        PageHeightPt = pageHeightPt;
        Rotation = Normalize(rotation);
    }

    public int PageIndex { get; }

    public IReadOnlyList<WordBox> Words { get; }

    /// <summary>Largura do MediaBox em pontos (sem rotacao).</summary>
    public double PageWidthPt { get; }

    /// <summary>Altura do MediaBox em pontos (sem rotacao).</summary>
    public double PageHeightPt { get; }

    /// <summary>Rotacao da pagina: 0, 90, 180 ou 270.</summary>
    public int Rotation { get; }

    /// <summary>
    /// Verdadeiro quando o extrator informou o MediaBox; falso para paginas
    /// sem texto, onde nao ha o que converter.
    /// </summary>
    public bool HasGeometry => PageWidthPt > 0 && PageHeightPt > 0;

    private static int Normalize(int rotation)
    {
        var normalized = ((rotation % 360) + 360) % 360;
        return normalized is 0 or 90 or 180 or 270 ? normalized : 0;
    }
}

/// <summary>
/// Fonte de texto por pagina usada pela UI (selecao e destaque de busca).
/// </summary>
/// <remarks>
/// Existe como contrato separado do <see cref="IPageTextExtractor"/> porque a
/// UI nao quer saber se o texto veio do PdfPig, de um cache ou de um indice —
/// ela quer as palavras de uma pagina, com retangulos, no espaco do MediaBox.
/// </remarks>
public interface IPageTextProvider
{
    /// <summary>Palavras da pagina, em ordem de leitura.</summary>
    PageText GetPageText(int pageIndex);

    /// <summary>Total de paginas do documento.</summary>
    int PageCount { get; }
}

/// <summary>Servico de extracao de texto, contrato unico da aplicacao.</summary>
public interface IPageTextExtractor
{
    /// <summary>
    /// Extrai palavras da pagina, ja no formato do viewer.
    /// </summary>
    PageText Extract(int pageIndex);

    /// <summary>Numero de paginas do documento.</summary>
    int PageCount { get; }

    /// <summary>Rotacao de uma pagina em graus (0, 90, 180, 270).</summary>
    int GetPageRotation(int pageIndex);
}
