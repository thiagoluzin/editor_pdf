using System.Windows.Controls;

namespace PDFStudio.UI.Viewing;

/// <summary>
/// Painel de propriedades do objeto selecionado (S09, tarefa 3).
/// </summary>
/// <remarks>
/// Sem logica no code-behind: os campos vem de
/// <see cref="PdfViewerViewModel.Description"/>, que e um
/// <c>TextObjectDescription</c> montado no modelo. Manter a projecao la e o que
/// permite testar as regras de cor nao resolvida (armadilha nº 10) e de estado de
/// fonte (armadilha nº 11) sem subir WPF.
/// </remarks>
public partial class ObjectInspectorPanel : UserControl
{
    public ObjectInspectorPanel()
    {
        InitializeComponent();
    }
}
