using System.Windows;

namespace PDFStudio.App;

/// <summary>
/// Diálogo de senha da S25.
/// </summary>
/// <remarks>
/// <b>A senha não mora aqui.</b> Ela é lida do <c>PasswordBox</c> uma única vez,
/// no clique de "Abrir", entregue ao chamador por <see cref="Senha"/> e o
/// controle é fechado. Não há campo, propriedade auto-implementada com
/// notificação, nem histórico: o que o code-behind guarda é só o resultado
/// <see cref="Confirmado"/>. É a mesma ideia do <c>SecurityEvent</c> no motor —
/// tornar o vazamento uma impossibilidade de construção, não uma disciplina.
/// </remarks>
public partial class PasswordWindow : Window
{
    public PasswordWindow()
    {
        InitializeComponent();
    }

    /// <summary>A senha digitada, quando <see cref="Confirmado"/>.</summary>
    public string? Senha { get; private set; }

    /// <summary>O usuário clicou em "Abrir".</summary>
    public bool Confirmado { get; private set; }

    /// <summary>
    /// Prepara o diálogo para um arquivo e um motivo (ou erro anterior).
    /// </summary>
    /// <param name="nomeArquivo">Nome do arquivo exibido.</param>
    /// <param name="motivo">
    /// Motivo do pedido ou mensagem de erro da tentativa anterior; nulo esconde
    /// a linha.
    /// </param>
    public void Configurar(string nomeArquivo, string? motivo)
    {
        ArquivoTexto.Text = nomeArquivo;

        if (string.IsNullOrWhiteSpace(motivo))
        {
            MotivoTexto.Visibility = Visibility.Collapsed;
            return;
        }

        MotivoTexto.Text = motivo;
        MotivoTexto.Visibility = Visibility.Visible;
    }

    private void AoAbrir(object sender, RoutedEventArgs e)
    {
        Senha = CaixaSenha.Password;
        Confirmado = true;
        DialogResult = true;
        Close();
    }

    private void AoCancelar(object sender, RoutedEventArgs e)
    {
        Senha = null;
        Confirmado = false;
        DialogResult = false;
        Close();
    }
}
