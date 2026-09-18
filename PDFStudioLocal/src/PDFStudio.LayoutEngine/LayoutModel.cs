using PDFStudio.DocumentModel;

namespace PDFStudio.Layout;

/// <summary>O que um bloco de layout representa no documento exportado.</summary>
public enum LayoutBlockKind
{
    /// <summary>Paragrafo de corpo.</summary>
    Paragraph,

    /// <summary>Titulo (1..6), com <see cref="LayoutBlock.NestingLevel"/> preenchido.</summary>
    Heading,

    /// <summary>Tabela: virou <c>w:tbl</c> no DOCX, nunca imagem.</summary>
    Table,

    /// <summary>Imagem embutida.</summary>
    Image,

    /// <summary>Linha de cabecalho de pagina (faixa superior repetida).</summary>
    Header,

    /// <summary>Linha de rodape de pagina (faixa inferior repetida).</summary>
    Footer,
}

/// <summary>Modo de exportacao.</summary>
public enum ExportMode
{    /// <summary>
    /// Tudo vira texto, tabela e imagem. O DOCX e editavel de verdade.
    /// </summary>
    Editable,

    /// <summary>
    /// Paginas de baixa confianca entram como <b>imagem da pagina inteira</b> em
    /// vez de texto, para nao trocar fidelidade visual por texto errado.
    /// </summary>
    Fidelity,
}

/// <summary>Alinhamento horizontal de um bloco, deduzido das caixas das linhas.</summary>
public enum LayoutAlignment
{
    /// <summary>Nao foi possivel decidir — o exportador usa o padrao do estilo.</summary>
    Unknown,

    Left,

    Center,

    Right,
}

/// <summary>Estilo de um trecho de texto, ja traduzido para o vocabulario do Word.</summary>
/// <param name="FontFamily">Familia para o <c>w:rFonts</c>; nulo = a do estilo.</param>
/// <param name="FontSizePt">Corpo em pontos (o DOCX grava em meio-ponto).</param>
/// <param name="Bold">Negrito.</param>
/// <param name="Italic">Italico.</param>
/// <param name="Color">Cor de preenchimento do texto.</param>
/// <param name="Monospaced">
/// Verdadeiro quando a fonte e monoespacejada — o exportador preserva a familia
/// em vez de trocar por uma proporcional.
/// </param>
public sealed record LayoutTextStyle(
    string? FontFamily,
    double FontSizePt,
    bool Bold,
    bool Italic,
    ModelColor Color,
    bool Monospaced = false)
{
    /// <summary>Estilo de seguranca, para quando nada foi resolvido.</summary>
    public static LayoutTextStyle Fallback { get; } =
        new(null, 12, false, false, ModelColor.Black);

    /// <summary>Chave de agrupamento: dois trechos com a mesma chave sao "o mesmo estilo".</summary>
    public string Key =>
        $"{FontFamily ?? "(padrao)"}|{FontSizePt:0.##}|{(Bold ? "B" : "-")}{(Italic ? "I" : "-")}|{Color.R:X2}{Color.G:X2}{Color.B:X2}";
}

/// <summary>
/// Um trecho contiguo de texto com estilo proprio dentro de uma linha.
/// </summary>
/// <param name="Text">O texto, ja com o espaco de separacao que o layout exige.</param>
/// <param name="Style">Estilo do trecho.</param>
/// <param name="SourceId">Id do objeto do modelo que originou o trecho (<c>p0/t7</c>).</param>
/// <param name="Box">
/// Caixa do trecho no espaco da pagina. Vazia para o espaco sintetico que o
/// layout insere entre dois objetos — ele nao existe no arquivo e nao tem caixa.
/// </param>
public sealed record LayoutSpan(
    string Text,
    LayoutTextStyle Style,
    string? SourceId = null,
    ModelBounds Box = default);

/// <summary>
/// Uma linha visual: o resultado de juntar <b>todos</b> os objetos de texto que
/// compartilham a mesma linha de base.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que a linha nao existe no modelo.</b> <see cref="TextObject"/> tem
/// granularidade de operador de content stream (<c>Tj</c>/<c>TJ</c>), e o
/// produtor escolhe essa granularidade: o Word quebra um titulo em cinco objetos
/// (um por troca de fonte) e o Chromium emite <b>um objeto por glifo</b> — 31
/// objetos para o titulo de <c>real-01-chromium.pdf</c>. Exportar objeto por
/// objeto daria um paragrafo por letra.
/// </para>
/// <para>
/// A juncao e por <b>linha de base</b> (<c>TransformMatrix</c> aplicada a origem
/// do espaco de texto), nao por "mesma altura de caixa": a caixa do AABB de um
/// hifen ou de um espaco tem altura diferente da do resto da linha, e agrupar
/// por caixa quebraria a linha ao meio.
/// </para>
/// </remarks>
public sealed class LayoutLine
{
    public required int PageIndex { get; init; }

    /// <summary>Ordenada da linha de base, no espaco exibido da pagina (pontos, Y para cima).</summary>
    public required double BaselineY { get; init; }

    /// <summary>Caixa que envolve a linha inteira.</summary>
    public required ModelBounds Box { get; init; }

    /// <summary>Trechos da linha, em ordem de leitura.</summary>
    public required IReadOnlyList<LayoutSpan> Spans { get; init; }

    /// <summary>Ids dos objetos do modelo que formaram esta linha.</summary>
    public IReadOnlyList<string> SourceIds { get; init; } = [];

    /// <summary>Menor confianca entre os objetos da linha (0..1).</summary>
    public double Confidence { get; init; } = 1.0;

    /// <summary>Corpo dominante da linha, em pontos.</summary>
    public double FontSizePt { get; init; } = 12;

    /// <summary>Estilo do trecho que ocupa a maior parte da linha.</summary>
    public LayoutTextStyle DominantStyle { get; init; } = LayoutTextStyle.Fallback;

    /// <summary>Texto da linha, com os espacos que a separacao dos objetos exigiu.</summary>
    public string Text => string.Concat(Spans.Select(s => s.Text));

    /// <summary>Quantas palavras o texto tem.</summary>
    public int WordCount =>
        Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;

    /// <summary>Verdadeiro quando a linha so tem espacos (nao vira paragrafo).</summary>
    public bool IsBlank => Text.Trim().Length == 0;

    public override string ToString() =>
        $"y={BaselineY:0.#} x=[{Box.Left:0.#}..{Box.Right:0.#}] {FontSizePt:0.##}pt \"{Text}\"";
}

/// <summary>Uma celula de tabela: os trechos de uma coluna em uma linha.</summary>
public sealed record LayoutTableCell(IReadOnlyList<LayoutSpan> Spans)
{
    public string Text => string.Concat(Spans.Select(s => s.Text));
}

/// <summary>Uma linha de tabela.</summary>
public sealed record LayoutTableRow(IReadOnlyList<LayoutTableCell> Cells)
{
    public int CellCount => Cells.Count;
}

/// <summary>Tabela detectada: linhas com celulas alinhadas em colunas.</summary>
public sealed record LayoutTable(
    IReadOnlyList<LayoutTableRow> Rows,
    IReadOnlyList<double> ColumnLefts)
{
    public int ColumnCount => ColumnLefts.Count;

    public int RowCount => Rows.Count;
}

/// <summary>Imagem pronta para embutir no DOCX.</summary>
/// <param name="Source">O objeto do modelo que descreve a imagem na pagina.</param>
/// <param name="Bytes">Bytes do arquivo de imagem (PNG ou JPEG).</param>
/// <param name="Extension">Extensao sem ponto (<c>png</c>, <c>jpeg</c>).</param>
/// <param name="WidthPt">Largura que a imagem ocupa na pagina, em pontos.</param>
/// <param name="HeightPt">Altura que a imagem ocupa na pagina, em pontos.</param>
/// <param name="Warning">Motivo quando a extracao foi degradada; nulo no caminho normal.</param>
public sealed record LayoutImage(
    ImageObject Source,
    byte[] Bytes,
    string Extension,
    double WidthPt,
    double HeightPt,
    string? Warning = null);

/// <summary>Um bloco do documento exportado.</summary>
public sealed class LayoutBlock
{
    public required LayoutBlockKind Kind { get; init; }

    public required int PageIndex { get; init; }

    /// <summary>Caixa do bloco no espaco exibido da pagina.</summary>
    public ModelBounds Box { get; init; }

    /// <summary>Trechos do bloco (paragrafo, titulo, cabecalho, rodape).</summary>
    public IReadOnlyList<LayoutSpan> Spans { get; init; } = [];

    /// <summary>Nivel do titulo (1..6); zero quando nao e titulo.</summary>
    public int NestingLevel { get; init; }

    /// <summary>Tabela, quando <see cref="Kind"/> e <see cref="LayoutBlockKind.Table"/>.</summary>
    public LayoutTable? Table { get; init; }

    /// <summary>Imagem, quando <see cref="Kind"/> e <see cref="LayoutBlockKind.Image"/>.</summary>
    public LayoutImage? Image { get; init; }

    /// <summary>Legenda detectada logo abaixo de uma imagem.</summary>
    public string? Caption { get; init; }

    /// <summary>Alinhamento deduzido das caixas das linhas do bloco.</summary>
    public LayoutAlignment Alignment { get; init; } = LayoutAlignment.Unknown;

    /// <summary>Menor confianca entre os objetos do bloco.</summary>
    public double Confidence { get; init; } = 1.0;

    /// <summary>Texto do bloco.</summary>
    public string Text => string.Concat(Spans.Select(s => s.Text));

    public override string ToString() =>
        Kind switch
        {
            LayoutBlockKind.Table => $"TABELA {Table?.RowCount}x{Table?.ColumnCount}",
            LayoutBlockKind.Image => $"IMAGEM {Image?.WidthPt:0.#}x{Image?.HeightPt:0.#}pt",
            LayoutBlockKind.Heading => $"H{NestingLevel} \"{Text}\"",
            _ => $"{Kind} \"{Text}\"",
        };
}

/// <summary>
/// Uma coluna de leitura da pagina.
/// </summary>
/// <remarks>
/// Pagina de uma coluna tem exatamente uma <see cref="LayoutColumn"/>; a pagina
/// multicoluna tem N, em ordem da esquerda para a direita. E a coluna que define
/// a <b>ordem de leitura</b>: sem ela, uma pagina de duas colunas sai com as
/// linhas intercaladas (a linha 1 da esquerda, a linha 1 da direita, a linha 2
/// da esquerda...), que e exatamente o "texto embolado" que o DoD proibe.
/// </remarks>
public sealed class LayoutColumn
{
    public required int Index { get; init; }

    /// <summary>Faixa horizontal da coluna, em pontos.</summary>
    public required ModelBounds Box { get; init; }

    /// <summary>Blocos da coluna, em ordem de leitura.</summary>
    public required IReadOnlyList<LayoutBlock> Blocks { get; init; }

    public override string ToString() =>
        $"coluna {Index} x=[{Box.Left:0.#}..{Box.Right:0.#}] {Blocks.Count} bloco(s)";
}

/// <summary>Uma pagina pronta para exportar.</summary>
public sealed class LayoutPage
{
    public required int PageIndex { get; init; }

    public required double WidthPt { get; init; }

    public required double HeightPt { get; init; }

    /// <summary><c>/Rotate</c> declarado no arquivo (0, 90, 180, 270).</summary>
    public int Rotation { get; init; }

    /// <summary>Colunas em ordem de leitura.</summary>
    public required IReadOnlyList<LayoutColumn> Columns { get; init; }

    /// <summary>Blocos de cabecalho da pagina, em ordem de leitura.</summary>
    public IReadOnlyList<LayoutBlock> Headers { get; init; } = [];

    /// <summary>Blocos de rodape da pagina, em ordem de leitura.</summary>
    public IReadOnlyList<LayoutBlock> Footers { get; init; } = [];

    /// <summary>Todos os blocos da pagina, cabecalho e rodape por ultimo.</summary>
    public IEnumerable<LayoutBlock> AllBlocks =>
        Columns.SelectMany(c => c.Blocks).Concat(Headers).Concat(Footers);

    public override string ToString() =>
        $"pagina {PageIndex} {WidthPt:0.#}x{HeightPt:0.#} {Columns.Count} coluna(s), " +
        $"{AllBlocks.Count()} bloco(s)";
}

/// <summary>Relatorio de confianca da exportacao.</summary>
public sealed record LayoutReport
{
    public int PageCount { get; init; }

    public int ParagraphCount { get; init; }

    public int HeadingCount { get; init; }

    public int TableCount { get; init; }

    public int TableRowCount { get; init; }

    public int ImageCount { get; init; }

    public int HeaderCount { get; init; }

    public int FooterCount { get; init; }

    /// <summary>Blocos cujo texto veio de objeto com confianca abaixo do limiar.</summary>
    public int LowConfidenceBlockCount { get; init; }

    /// <summary>Paginas que contem algum bloco de baixa confianca.</summary>
    public IReadOnlyList<int> LowConfidencePages { get; init; } = [];

    /// <summary>
    /// Paginas que <b>nao</b> podem sair como texto sem risco (scan, analise
    /// falha, texto de baixa confianca).
    /// </summary>
    /// <remarks>
    /// <b>Previsao do motor, nao do exportador.</b> O motor e quem tem o modelo
    /// do PDF e o classificador da S08; o exportador so decide se ha como
    /// rasterizar. Ter a lista aqui e o que permite ao modo Editavel relatar o
    /// risco sem depender de o usuario ter escolhido Fidelidade.
    /// </remarks>
    public IReadOnlyList<int> FidelityPages { get; init; } = [];

    /// <summary>Quantas paginas o exportador realmente gravou como imagem (modo Fidelidade).</summary>
    public int PagesInFidelityMode { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Relatorio em texto, pronto para gravar ao lado do DOCX.</summary>
    public string ToText()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("Relatorio de exportacao PDF -> DOCX");
        sb.AppendLine($"Paginas: {PageCount}");
        sb.AppendLine($"Paragrafos reconhecidos: {ParagraphCount}");
        sb.AppendLine($"Titulos: {HeadingCount}");
        sb.AppendLine($"Tabelas: {TableCount} ({TableRowCount} linha(s))");
        sb.AppendLine($"Imagens: {ImageCount}");
        sb.AppendLine($"Cabecalho: {HeaderCount} linha(s)");
        sb.AppendLine($"Rodape: {FooterCount} linha(s)");
        sb.AppendLine($"Blocos de baixa confianca: {LowConfidenceBlockCount}" +
                      (LowConfidencePages.Count > 0
                          ? $" (paginas {string.Join(", ", LowConfidencePages.Select(p => p + 1))})"
                          : string.Empty));
        sb.AppendLine($"Paginas gravadas como imagem (modo Fidelidade): {PagesInFidelityMode}");

        foreach (var aviso in Warnings)
        {
            sb.AppendLine($"AVISO: {aviso}");
        }

        return sb.ToString();
    }
}

/// <summary>Resultado da leitura: as paginas e o relatorio.</summary>
public sealed record LayoutDocument(IReadOnlyList<LayoutPage> Pages, LayoutReport Report)
{
    /// <summary>Todos os blocos de todas as paginas, em ordem.</summary>
    public IEnumerable<LayoutBlock> AllBlocks => Pages.SelectMany(p => p.AllBlocks);
}
