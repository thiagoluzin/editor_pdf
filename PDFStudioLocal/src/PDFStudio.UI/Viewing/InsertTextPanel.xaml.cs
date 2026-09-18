using System.Windows.Controls;

namespace PDFStudio.UI.Viewing;

/// <summary>
/// Painel do bloco de texto novo: a caixa arrastada, o texto e o estilo (S11d).
/// </summary>
/// <remarks>
/// <b>Sem logica no code-behind.</b> Todos os campos vem do
/// <see cref="TextInsertionPanelViewModel"/>, que por sua vez so guarda o que o
/// usuario escolheu e delega a decisao ao <c>TextInsertionPlanner</c>, no Core.
/// A projecao mora la porque o projeto de teste de unidade nao referencia
/// <c>PDFStudio.UI</c>: uma regra escrita aqui nasceria sem teste.
/// </remarks>
public partial class InsertTextPanel : UserControl
{
    public InsertTextPanel()
    {
        InitializeComponent();
    }
}
