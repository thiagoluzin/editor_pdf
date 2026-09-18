using OpenCvSharp;
using PDFStudio.DocumentModel;

namespace PDFStudio.ScannedEdit;

/// <summary>
/// Uma região de texto editável numa página escaneada (S20).
/// </summary>
/// <param name="Text">O objeto que o OCR reconheceu ali.</param>
/// <param name="Polygon">
/// Contorno da região, em <b>pixels do bitmap</b>. É o quadrilátero do OCR, não o
/// retângulo envolvente: num scan torto a linha está inclinada, e apagar o
/// retângulo envolvente apagaria pedaços das linhas de cima e de baixo.
/// </param>
/// <param name="Bounds">Retângulo envolvente, em pixels (para relatório e recorte).</param>
/// <param name="Capability">
/// Sempre <see cref="EditCapability.Ocr"/> para região editável: não há operador
/// de texto para mexer, o texto é <b>tinta</b> dentro de uma imagem.
/// </param>
/// <param name="Confidence">Confiança do OCR naquela linha, propagada para a interface.</param>
/// <param name="Warning">O que pode dar errado nesta região, ou <c>null</c>.</param>
/// <remarks>
/// <b>Por que a região carrega a confiança.</b> O resultado desta edição não é
/// texto de verdade, é <i>desenho</i> de texto por cima de uma foto. Quando o
/// OCR leu a linha com 0,60, o que o usuário vai apagar e o que ele pensa que
/// está apagando já não coincidem — e ele precisa saber disso <b>antes</b> de
/// confirmar, não depois de salvar.
/// </remarks>
public sealed record ScannedEditRegion(
    OCRObject Text,
    ImageObject Image,
    Point[] Polygon,
    Rect Bounds,
    EditCapability Capability,
    double Confidence,
    string? Warning)
{
    /// <summary>Verdadeiro quando a região pode ser editada.</summary>
    public bool IsEditable => Capability == EditCapability.Ocr;

    /// <summary>Texto reconhecido, para exibição.</summary>
    public string CurrentText => Text.Text;
}

/// <summary>O que dá para editar numa página, e por quê (S20).</summary>
/// <param name="Kind">Classificação da página (S08).</param>
/// <param name="SupportsRegionEditing">Falso em página que não é SCANNED nem MIXED.</param>
/// <param name="Reason">Motivo legível, sempre preenchido.</param>
/// <param name="Regions">Regiões editáveis, na ordem de leitura do OCR.</param>
public sealed record ScannedPagePlan(
    PageKind Kind,
    bool SupportsRegionEditing,
    string Reason,
    IReadOnlyList<ScannedEditRegion> Regions);
