using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using PDFStudio.Core.Editing;

namespace PDFStudio.UI.Viewing;

public sealed record PendingTextDraft(int PageIndex, string Text, string? ObjectId, string? OriginalText,
    bool Paragraph, string[]? StyledValues, bool AllowLayoutChange, double X, double Y, double Width, double Height,
    PDFStudio.Core.Editing.TextInsertionDraft? Insertion);

/// <summary>
/// Caixa de texto flutuante usada para editar um <c>TextObject</c> no lugar
/// (S11, tarefa 3).
/// </summary>
/// <remarks>
/// <para>
/// <b>E uma caixa de edicao, nao e o texto renderizado.</b> A pagina vem do
/// PDFium, que desenha o arquivo como ele esta em disco. Commitar troca o
/// <c>CurrentText</c> do modelo e empilha o comando de undo, mas <b>nao</b>
/// redesenha a pagina — o bitmap continua mostrando o texto antigo ate o
/// <b>Salvar</b>, que grava o delta e <b>reabre</b> o arquivo
/// (<c>MainViewModel.WriteAndReloadAsync</c> → <c>OpenFileAsync</c>, S12b),
/// reanalisando o PDF e re-renderizando a pagina com a edicao ja dentro. Isso e
/// esperado e precisa estar visivel para o usuario (a barra de status avisa),
/// senao parece que a edicao nao funcionou.
/// </para>
/// <para>
/// <b>Corrigido na S11c.</b> Este comentario dizia "enquanto a S12 nao existir"
/// e descrevia o estado de antes da S12b — a partir dali o bitmap passa a
/// mostrar a edicao no Salvar. Comentario que mente e armadilha para a proxima
/// janela: ele faz alguem "consertar" um comportamento que ja esta certo.
/// </para>
/// <para>
/// A posicao e o retangulo envolvente dos quatro cantos do quadrilatero,
/// calculado por <c>TextObjectHitTester.DeviceCorners</c> — a <b>mesma</b>
/// conversao que desenha o poligono do overlay. Usar outra formula aqui daria
/// uma caixa desalinhada do realce: e a armadilha nº 1 da S09 de novo.
/// </para>
/// </remarks>
public sealed partial class InlineTextEdit : ObservableObject
{
    public IReadOnlyList<PDFStudio.DocumentModel.TextObject>? ParagraphLines { get; init; }
    public bool IsMixedStyleLine { get; init; }
    public IReadOnlySet<PDFStudio.DocumentModel.TextObject>? StyledRowStarts { get; init; }
    public string[]? StyledValues { get; private set; }
    internal void SetStyledValues(string[] values)
    {
        StyledValues = values;
        SetProperty(ref _text, string.Join(Environment.NewLine, values), nameof(Text));
    }
    public bool AllowLayoutChange { get; set; }
    private string _text = string.Empty;
    private string? _warning;

    /// <summary>Id do objeto em edicao (<c>p0/t3</c>).</summary>
    public required string ObjectId { get; init; }

    /// <summary>Pagina do objeto.</summary>
    public required int PageIndex { get; init; }

    /// <summary>Posicao e tamanho em pixels de dispositivo.</summary>
    public required double X { get; init; }

    public required double Y { get; init; }

    public required double Width { get; init; }

    public required double Height { get; init; }

    // Coordinates above are measured in the page image at the moment editing starts.
    public double OpeningZoom { get; init; } = 1;
    internal Rect PageRect => new(X / OpeningZoom, Y / OpeningZoom, Width / OpeningZoom, Height / OpeningZoom);

    /// <summary>
    /// Rotacao em graus no espaco exibido. O WPF gira no sentido horario e o
    /// Y cresce para baixo, entao o angulo do PDF entra negado.
    /// </summary>
    public required double RotationDegrees { get; init; }

    /// <summary>Familia instalada usada para aproximar a fonte do PDF.</summary>
    public required string FontFamily { get; init; }

    /// <summary>Corpo da fonte em pixels (pontos x escala do zoom).</summary>
    public required double FontSizePx { get; init; }

    public required bool IsBold { get; init; }

    public required bool IsItalic { get; init; }

    /// <summary>Cor aproximada do texto.</summary>
    public required Color Foreground { get; init; }

    /// <summary>Nivel que o motor calculou para o texto atual.</summary>
    public required TextEditLevel Level { get; init; }

    /// <summary>Texto em edicao. Comeca igual ao corrente do objeto.</summary>
    public string Text
    {
        get => _text;
        set { StyledValues = null; SetProperty(ref _text, value); }
    }

    /// <summary>
    /// Aviso do motor (ex.: "nao cabe", "glifo faltando"). Preenchido no
    /// commit quando o plano nao pode ser aplicado.
    /// </summary>
    public string? Warning
    {
        get => _warning;
        set => SetProperty(ref _warning, value);
    }

    /// <summary>
    /// Angulo para o <c>RotateTransform</c> do WPF: o mesmo
    /// <see cref="RotationDegrees"/> com o sinal trocado.
    /// </summary>
    /// <remarks>
    /// O angulo do PDF e anti-horario com Y para cima; o WPF gira no sentido
    /// horario com Y para baixo. Negar e a conversao inteira — nao ha seno,
    /// cosseno ou matriz aqui.
    /// </remarks>
    public double WpfRotationAngle => -RotationDegrees;

    /// <summary>Converte a cor do modelo para um brush do WPF.</summary>
    public Brush ForegroundBrush => new SolidColorBrush(Foreground);

    public FontWeight Weight => IsBold ? FontWeights.Bold : FontWeights.Regular;

    public FontStyle Style => IsItalic ? FontStyles.Italic : FontStyles.Normal;
}
