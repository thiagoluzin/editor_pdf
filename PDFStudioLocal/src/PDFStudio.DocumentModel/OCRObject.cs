using System.Globalization;

namespace PDFStudio.DocumentModel;

/// <summary>
/// Uma linha de texto reconhecida por OCR sobre a imagem de uma pagina
/// escaneada ou fotografada (S19).
/// </summary>
/// <remarks>
/// <para>
/// <b>Espaco de coordenadas — leia antes de usar.</b> Ao contrario de
/// <see cref="TextObject"/>, que vive no espaco exibido da pagina (pontos PDF,
/// Y para cima), os campos de geometria daqui estao no <b>espaco do bitmap que
/// foi reconhecido</b>: pixels, origem no canto <b>superior-esquerdo</b>, Y para
/// <b>baixo</b>. E o espaco em que o reconhecedor trabalha e em que o DoD
/// "caixas alinhadas com erro &lt; 3 px" e medido. <see cref="ModelBounds"/> foi
/// deixado de fora de proposito: ele carrega a convencao Y-para-cima, e reusa-lo
/// aqui trocaria silenciosamente em cima/baixo.
/// </para>
/// <para>
/// <b>Conversao para pontos.</b> Quem grava a camada pesquisavel converte com a
/// escala do render (pontos por pixel) e inverte o Y contra a altura da pagina.
/// Essa conversao <b>nao</b> mora aqui porque o objeto nao sabe a que escala a
/// pagina foi renderizada.
/// </para>
/// <para>
/// <b>Granularidade.</b> Um objeto por <b>linha</b> detectada, nao por palavra:
/// e a unidade que o detector (DBNet) entrega e a que o reconhecedor le de uma
/// vez. Palavras podem ser recuperadas de <see cref="Text"/> por quem precisar.
/// </para>
/// </remarks>
public sealed class OCRObject
{
    /// <summary>Identificador estavel dentro da pagina (<c>p0/o12</c>).</summary>
    public required string Id { get; init; }

    /// <summary>Indice da pagina (base zero).</summary>
    public required int PageIndex { get; init; }

    /// <summary>Texto reconhecido.</summary>
    public string Text { get; init; } = string.Empty;

    /// <summary>
    /// Confianca do reconhecimento, de 0 a 1: a media das probabilidades dos
    /// caracteres mantidos apos o colapso do CTC.
    /// </summary>
    /// <remarks>
    /// Zero quando a linha nao produziu caractere nenhum (so branco do CTC) —
    /// nao e "reconheceu com certeza zero por acaso", e "nao reconheceu nada".
    /// </remarks>
    public double Confidence { get; init; }

    /// <summary>Borda esquerda da caixa, em pixels do bitmap.</summary>
    public double X { get; init; }

    /// <summary>Borda <b>superior</b> da caixa, em pixels (Y para baixo).</summary>
    public double Y { get; init; }

    /// <summary>Largura da caixa, em pixels.</summary>
    public double Width { get; init; }

    /// <summary>Altura da caixa, em pixels.</summary>
    public double Height { get; init; }

    /// <summary>
    /// Rotacao da linha em <b>graus</b>, positiva no sentido horario na tela.
    /// Zero para texto horizontal.
    /// </summary>
    public double Angle { get; init; }

    /// <summary>
    /// Ordenada da <b>linha de base</b> (onde as letras assentam), em pixels,
    /// Y para baixo.
    /// </summary>
    /// <remarks>
    /// Estimada a partir da caixa: a base fica a ~80% da altura da caixa porque
    /// a caixa do detector inclui ascendentes e descendentes. E uma estimativa
    /// geometrica, nao medida na tinta — servir para posicionar o texto
    /// invisivel dentro da caixa, nao para tipografia fina.
    /// </remarks>
    public double Baseline { get; init; }

    /// <summary>
    /// Os quatro cantos da linha, em pixels (Y para baixo), em ordem de
    /// contorno: superior-esquerdo, superior-direito, inferior-direito,
    /// inferior-esquerdo.
    /// </summary>
    /// <remarks>
    /// Necessario porque uma linha inclinada nao e descrita por
    /// <see cref="X"/>/<see cref="Y"/>/<see cref="Width"/>/<see cref="Height"/>:
    /// esses campos sao o AABB do quadrilatero.
    /// </remarks>
    public OcrQuad Quad { get; init; }

    /// <summary>Familia tipografica estimada; <c>null</c> quando nao ha estimativa.</summary>
    /// <remarks>
    /// O OCR nao recupera a fonte. O que da para estimar, pela geometria da
    /// tinta, e o <b>grupo</b> (serifada, sem-serifa, monoespacada) e o peso.
    /// </remarks>
    public string? FontEstimate { get; init; }

    /// <summary>Corpo estimado em <b>pixels</b> (altura da caixa do x-height + ascendente).</summary>
    /// <remarks>
    /// Em pixels porque e medido no bitmap; converter para pontos exige a escala
    /// do render, que este objeto nao tem.
    /// </remarks>
    public double FontSizeEstimate { get; init; }

    /// <summary>Cor dominante da tinta (a mais escura da regiao).</summary>
    public ModelColor Color { get; init; } = ModelColor.Black;

    /// <summary>Cor dominante do fundo (a mais clara da regiao).</summary>
    public ModelColor BackgroundColor { get; init; } = ModelColor.White;

    /// <summary>Indice da linha dentro do paragrafo (base zero).</summary>
    public int Line { get; init; }

    /// <summary>Indice do paragrafo na pagina (base zero).</summary>
    public int Paragraph { get; init; }

    /// <summary>
    /// Celula de tabela no formato <c>l{c}c{c}</c> quando a linha foi atribuida
    /// a uma grade detectada; <c>null</c> caso contrario.
    /// </summary>
    /// <remarks>
    /// Deteccao de tabela completa e a S22. Aqui o campo existe para o modelo
    /// ja carregar a informacao e a atribuicao ser feita pela projecao das
    /// linhas numa grade, quando houver.
    /// </remarks>
    public string? TableCell { get; init; }

    /// <summary>Verdadeiro quando o reconhecimento produziu algum caractere.</summary>
    public bool HasText => !string.IsNullOrEmpty(Text);

    public override string ToString() =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{Id} \"{(Text.Length <= 32 ? Text : Text[..32] + "...")}\" {Confidence:0.00} " +
            $"@({X:0.#},{Y:0.#}) {Width:0.#}x{Height:0.#}");
}

/// <summary>
/// Quadrilatero de uma linha reconhecida, em <b>pixels do bitmap</b> (Y para
/// baixo), com os cantos em ordem horaria a partir do superior-esquerdo.
/// </summary>
/// <remarks>
/// Nao e <see cref="ModelQuad"/>: aquele tem a convencao Y-para-cima de pontos
/// PDF. Reaproveita-lo aqui trocaria silenciosamente em cima/baixo, e a armadilha
/// de inverter Y ja custou uma sessao neste projeto.
/// </remarks>
public readonly record struct OcrQuad(
    OcrPoint TopLeft,
    OcrPoint TopRight,
    OcrPoint BottomRight,
    OcrPoint BottomLeft)
{
    public static OcrQuad Empty => new(default, default, default, default);

    /// <summary>Altura da linha perpendicular à direção de leitura, em pixels.</summary>
    public double LineHeight
    {
        get
        {
            double x = TopRight.X - TopLeft.X, y = TopRight.Y - TopLeft.Y;
            double length = Math.Sqrt(x * x + y * y);
            return length == 0 ? 0 :
                Math.Abs(x * (BottomLeft.Y - TopLeft.Y) - y * (BottomLeft.X - TopLeft.X)) / length;
        }
    }

    /// <summary>Menor retangulo alinhado aos eixos que contem os quatro cantos.</summary>
    public (double X, double Y, double Width, double Height) Bounds
    {
        get
        {
            var left = Math.Min(Math.Min(TopLeft.X, TopRight.X), Math.Min(BottomRight.X, BottomLeft.X));
            var right = Math.Max(Math.Max(TopLeft.X, TopRight.X), Math.Max(BottomRight.X, BottomLeft.X));
            var top = Math.Min(Math.Min(TopLeft.Y, TopRight.Y), Math.Min(BottomRight.Y, BottomLeft.Y));
            var bottom = Math.Max(Math.Max(TopLeft.Y, TopRight.Y), Math.Max(BottomRight.Y, BottomLeft.Y));
            return (left, top, right - left, bottom - top);
        }
    }
}

/// <summary>Ponto em pixels de bitmap, origem no canto superior-esquerdo, Y para baixo.</summary>
public readonly record struct OcrPoint(double X, double Y);
