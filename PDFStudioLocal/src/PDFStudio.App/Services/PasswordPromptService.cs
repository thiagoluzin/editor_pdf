using System.IO;
using System.Windows;

namespace PDFStudio.App.Services;

/// <inheritdoc cref="IPasswordPrompt"/>
/// <remarks>
/// Abre o <see cref="PasswordWindow"/> modal sobre a janela principal. O owner
/// vem de <see cref="Application.Current"/> em vez de ser injetado: o serviço é
/// um singleton do contêiner e a janela principal só existe depois que ele foi
/// construído — amarrar os dois na construção daria uma dependência circular na
/// ordem de inicialização do host.
/// </remarks>
public sealed class PasswordPromptService : IPasswordPrompt
{
    /// <inheritdoc />
    public string? PedirSenha(string arquivo, string? motivo)
    {
        var janela = new PasswordWindow
        {
            Owner = Application.Current?.MainWindow,
        };

        janela.Configurar(Path.GetFileName(arquivo), motivo);
        return janela.ShowDialog() == true ? janela.Senha : null;
    }
}
