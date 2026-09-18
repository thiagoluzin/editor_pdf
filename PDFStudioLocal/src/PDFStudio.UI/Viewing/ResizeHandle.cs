using CommunityToolkit.Mvvm.ComponentModel;
using PDFStudio.Core.Editing;

namespace PDFStudio.UI.Viewing;

/// <summary>
/// Uma alca de redimensionamento desenhada sobre a imagem selecionada (S14c).
/// </summary>
/// <remarks>
/// <para>
/// <b>Em pixels de dispositivo, e nao em pontos.</b> A alca e uma affordance de
/// tela: ela tem o mesmo tamanho em qualquer zoom, e por isso nao pode ser
/// derivada do tamanho da imagem em pontos. Quem converte e o
/// <c>PdfViewerViewModel</c>, com a mesma geometria que desenha o poligono.
/// </para>
/// <para>
/// <b>So existe para a imagem selecionada.</b> A colecao da pagina fica vazia
/// quando nada esta selecionado — as outras paginas nao pagam nada por ela
/// (armadilha nº 6 da S09: a colecao existe para todas, o preenchimento e sob
/// demanda).
/// </para>
/// </remarks>
public sealed partial class ResizeHandle : ObservableObject
{
    private double _x;
    private double _y;

    /// <summary>Canto a que esta alca corresponde.</summary>
    public required ImageResizeHandle Corner { get; init; }

    /// <summary>Lado da alca, em pixels de dispositivo.</summary>
    /// <remarks>
    /// <b>Nao acompanha o zoom.</b> Uma alca que encolhesse com a pagina ficaria
    /// impossivel de acertar a 25%; uma que crescesse ocuparia a imagem inteira a
    /// 400%. O alvo tem de ser constante na tela.
    /// </remarks>
    public double Size { get; init; } = 8.0;

    /// <summary>Coordenada X do <b>centro</b> da alca, em pixels de dispositivo.</summary>
    public double X
    {
        get => _x;
        set
        {
            if (SetProperty(ref _x, value))
            {
                OnPropertyChanged(nameof(Left));
            }
        }
    }

    /// <summary>Coordenada Y do <b>centro</b> da alca, em pixels de dispositivo.</summary>
    public double Y
    {
        get => _y;
        set
        {
            if (SetProperty(ref _y, value))
            {
                OnPropertyChanged(nameof(Top));
            }
        }
    }

    /// <summary>
    /// Canto superior esquerdo do quadrado da alca, para o <c>Canvas</c> do WPF.
    /// </summary>
    /// <remarks>
    /// <b>O modelo guarda o centro e o XAML recebe o canto.</b> Guardar o canto
    /// seria mais direto para desenhar e errado para acertar: o teste de "o
    /// ponteiro pegou a alca" compara com o centro. Duas convencoes para a mesma
    /// alca divergiriam no dia em que o tamanho mudasse — e o clique erraria a
    /// alca que esta na tela.
    /// </remarks>
    public double Left => X - (Size / 2);

    /// <summary>Canto superior da alca, para o <c>Canvas</c> do WPF.</summary>
    public double Top => Y - (Size / 2);
}
