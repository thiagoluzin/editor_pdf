namespace PDFStudio.Layout;

/// <summary>
/// Os limiares da leitura de layout, em um lugar so.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que tudo aqui e por que tudo tem nome.</b> Nenhum destes numeros e
/// arbitrario: cada um nasceu de uma medicao no corpus, e o comentario diz qual.
/// Um limiar sem procedencia e indistinguivel de um chute, e a proxima sessao
/// nao sabe se pode mexer.
/// </para>
/// <para>
/// <b>Todo limiar em fracao do corpo, nao em pontos.</b> Um documento de 8 pt e
/// um de 20 pt tem a mesma estrutura; um limiar fixo em pontos acerta um e erra
/// o outro.
/// </para>
/// </remarks>
public sealed record LayoutOptions
{
    /// <summary>Use the searchable OCR layer as editable text instead of the scanned page image.</summary>
    public bool UseOcrText { get; init; }
    /// <summary>
    /// Tolerancia de linha de base, em pontos, para considerar dois objetos como
    /// parte da <b>mesma linha</b>.
    /// </summary>
    /// <remarks>
    /// Medido em <c>real-02-word.pdf</c>: o titulo sai em cinco objetos e as
    /// linhas de base coincidem exatamente (<c>752,2</c>); o Chromium emite um
    /// objeto por glifo com a mesma linha de base. Ja duas linhas de corpo
    /// vizinhas distam no minimo o corpo (<c>16 pt</c> em <c>real-01</c>).
    /// <c>0,6 pt</c> separa os dois casos com folga dos dois lados.
    /// </remarks>
    public double BaselineTolerancePt { get; init; } = 0.6;

    /// <summary>
    /// Distancia horizontal entre dois objetos, em fracao do corpo, a partir da
    /// qual o layout insere um <b>espaco</b> no texto.
    /// </summary>
    /// <remarks>
    /// O espaco do proprio PDF ja vem dentro do objeto (<c>Tj</c> com
    /// <c>" "</c>) ou de um objeto que so tem espaco; esta regra cobre a
    /// separacao que o produtor fez por <c>Td</c>/<c>TJ</c>. Medido em
    /// <c>real-02</c>: a lacuna entre <c>Item</c> e <c>Qtd</c> (colunas da
    /// tabela) e de <c>117 pt</c>, enquanto entre trechos do mesmo texto nao
    /// passa de <c>1,5 pt</c> — um espaco de corpo 12 vale <c>3 pt</c>, entao
    /// <c>0,28</c> fica bem entre os dois.
    /// </remarks>
    public double SpaceGapFactor { get; init; } = 0.28;

    /// <summary>
    /// Lacuna entre objetos, em fracao do corpo, a partir da qual a linha e
    /// <b>dividida em celulas</b> para efeito de tabela.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>O menor valor do corpus, e nao o maior.</b> Uma planilha exportada tem
    /// colunas estreitas: medido em <c>real-03-excel.pdf</c>, a lacuna entre
    /// <c>1</c> e <c>Produto numero 1</c> e de <c>5,3 pt</c> para corpo 11 —
    /// <c>0,48 x corpo</c>. Com <c>1,5</c> (o valor que a primeira versao usava)
    /// essas duas celulas viravam uma so e a tabela saia com metade das colunas.
    /// O limiar tem de caber <b>abaixo</b> da menor lacuna real.
    /// </para>
    /// <para>
    /// <b>Quem impede o falso positivo nao e este numero, sao as guardas da
    /// tabela.</b> Um limiar baixo divide texto justificado em celulas por
    /// palavra — e e por isso que a deteccao exige tres linhas, coluna
    /// preenchida em quase todas elas e poucas palavras por celula. Medido:
    /// <c>real-01-chromium.pdf</c> tem um paragrafo justificado de duas linhas
    /// que o limiar baixo divide em 11 celulas e que as guardas recusam.
    /// </para>
    /// </remarks>
    public double CellGapFactor { get; init; } = 0.45;

    /// <summary>
    /// Corredor minimo entre colunas, em fracao do corpo.
    /// </summary>
    /// <remarks>
    /// Um corredor tipografico tem de <c>0,25</c> a <c>0,5</c> polegada
    /// (<c>18</c> a <c>36 pt</c>). <c>1,5 x corpo</c> da <c>18 pt</c> para corpo
    /// 12 — o piso da faixa. Abaixo disso o que existe e espaco entre palavras,
    /// nao entre colunas.
    /// </remarks>
    public double MinGutterFactor { get; init; } = 1.5;

    /// <summary>Quantas linhas inteiras cada lado do corredor precisa ter.</summary>
    public int MinLinesPerColumn { get; init; } = 3;

    /// <summary>
    /// Tolerancia, em pontos, para dizer que muitas linhas <b>comecam no mesmo x</b>
    /// — a ancora que distingue "segunda coluna" de "linha curta".
    /// </summary>
    /// <remarks>
    /// Medido em <c>real-03-excel.pdf</c>: as colunas da tabela alinham em
    /// <c>0,8 pt</c> de variacao ao longo de 13 linhas; em <c>real-02</c>, as
    /// tres linhas da tabela alinham em <c>0,9 pt</c>. Ja o x inicial de linhas
    /// de um paragrafo justificado varia com a palavra. <c>3 pt</c> fica acima
    /// do ruido medido e abaixo da largura de um caractere de corpo 11
    /// (<c>~6 pt</c>).
    /// </remarks>
    public double AnchorTolerancePt { get; init; } = 3.0;

    /// <summary>
    /// Espaco vertical entre linhas consecutivas, em fracao da altura da linha,
    /// ate o qual elas continuam <b>no mesmo paragrafo</b>.
    /// </summary>
    /// <remarks>
    /// Medido em <c>real-02</c>: dentro do paragrafo as linhas distam
    /// <c>16 pt</c> (1,33 x corpo 12); entre paragrafos, <c>24 pt</c> (2,0 x).
    /// <c>1,6</c> cai exatamente entre os dois.
    /// </remarks>
    public double ParagraphGapFactor { get; init; } = 1.6;

    /// <summary>Diferenca de recuo, em pontos, tolerada dentro do mesmo paragrafo.</summary>
    public double IndentTolerancePt { get; init; } = 2.0;

    /// <summary>
    /// Fracao da largura util que a ultima linha de um paragrafo pode ocupar sem
    /// que ele seja considerado "nao quebrado".
    /// </summary>
    /// <remarks>
    /// <para>
    /// E o sinal classico de fim de paragrafo: uma linha que <b>nao</b> chega ao
    /// fim da coluna terminou porque o autor quis. <c>0,85</c> tolera a folga de
    /// um espaco final e de uma palavra que nao caberia.
    /// </para>
    /// <para>
    /// <b>Por que em fracao, e nao em pontos.</b> A versao anterior comparava a
    /// folga com um limite em pontos (<c>max(corpo, 2)</c> — 12 pt para corpo
    /// 12) e partia paragrafo de texto <b>alinhado a esquerda</b>: numa linha
    /// quebrada a folga ate a margem e a largura da palavra que nao coube, e
    /// <c>24,5 pt</c> e uma palavra perfeitamente normal. Medido em
    /// <c>real-04-word-2paginas.pdf</c>: 3 dos 16 paragrafos do Word saiam
    /// partidos em dois, sempre no ponto em que a folga passava de 12 pt
    /// (<c>13,6</c> e <c>24,5</c>). Em fracao, o limiar acompanha o corpo e a
    /// largura da coluna.
    /// </para>
    /// </remarks>
    public double WrappedLineFillRatio { get; init; } = 0.85;

    /// <summary>
    /// Corpo minimo de um titulo, como multiplicador do corpo do texto corrente.
    /// </summary>
    /// <remarks>
    /// Medido em <c>real-01-chromium.pdf</c>: titulo <c>26,66 pt</c>, secoes
    /// <c>18,66 pt</c>, corpo <c>16 pt</c> — a secao e <c>1,17 x</c> o corpo.
    /// <c>1,15</c> pega a secao e nao pega o corpo.
    /// </remarks>
    public double HeadingSizeFactor { get; init; } = 1.15;

    /// <summary>Corpo maximo do texto de corpo, em fracao do maior corpo da pagina.</summary>
    /// <remarks>
    /// O corpo do documento e estimado pela <b>moda</b> dos tamanhos ponderada
    /// pelo numero de caracteres: e o tamanho que ocupa mais papel, nao o que
    /// aparece mais vezes (uma nota de rodape de 8 pt tem mais objetos que o
    /// titulo de 20 pt, mas ocupa menos texto).
    /// </remarks>
    public double BodySizeQuantile { get; init; } = 0.5;

    /// <summary>
    /// Fracao da altura da pagina (com piso em <see cref="HeaderBandMinPt"/>)
    /// que conta como faixa de cabecalho/rodape.
    /// </summary>
    /// <remarks>
    /// <b>O piso de 1 polegada e o que separa "cabecalho" de "titulo".</b> Medido
    /// em <c>real-02-word.pdf</c>: o titulo esta em <c>y=752</c> numa pagina de
    /// <c>842 pt</c> — 90 pt do topo. Com faixa de 10 % (<c>84 pt</c>) ele ficaria
    /// de fora; com o piso de 1 polegada (<c>72 pt</c>) tambem. Ja o cabecalho de
    /// uma pagina A4 com margem de 1 polegada fica a <c>36..54 pt</c> do topo.
    /// </remarks>
    public double HeaderBandFraction { get; init; } = 0.10;

    /// <summary>Piso, em pontos, da faixa de cabecalho/rodape (1 polegada).</summary>
    public double HeaderBandMinPt { get; init; } = 72;

    /// <summary>Quantas paginas precisam repetir a linha para ela ser cabecalho/rodape.</summary>
    public int HeaderMinPages { get; init; } = 2;

    /// <summary>Distancia vertical maxima entre a imagem e a legenda, em fracao do corpo.</summary>
    public double CaptionGapFactor { get; init; } = 1.6;

    /// <summary>
    /// Confianca minima para um objeto contar como "texto confiavel".
    /// </summary>
    /// <remarks>
    /// Mesmo limiar de <c>TextObject.IsReliable</c>: abaixo dele o texto pode ser
    /// lixo de CID sem <c>/ToUnicode</c> (medido em <c>hard-04</c>), e exportar
    /// isso como texto e pior que exportar a pagina como imagem.
    /// </remarks>
    public double MinReliableConfidence { get; init; } = 0.999;

    /// <summary>Modo de exportacao.</summary>
    public ExportMode Mode { get; init; } = ExportMode.Editable;

    /// <summary>Opcoes padrao.</summary>
    public static LayoutOptions Default { get; } = new();
}
