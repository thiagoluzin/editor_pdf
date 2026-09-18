namespace PDFStudio.App.Services;

/// <summary>
/// Pede uma senha ao usuário.
/// </summary>
/// <remarks>
/// <b>Por que existe uma interface para um diálogo.</b> O pedido de senha é o
/// único ponto da S25 em que o segredo passa pela tela, e é justamente por isso
/// que ele não pode nascer solto dentro do <c>MainViewModel</c>: uma interface
/// deixa explícito que a senha <b>sai</b> do diálogo e <b>entra</b> direto no
/// <c>PdfUnprotector</c>, sem campo, sem propriedade e sem log no caminho.
/// <para>
/// O contrato é o mais estreito possível: devolve a senha ou <c>null</c> para
/// "o usuário cancelou". Não há "tentar de novo" aqui — quem decide quantas
/// tentativas caber é o chamador, que é quem conhece a operação.
/// </para>
/// </remarks>
public interface IPasswordPrompt
{
    /// <summary>
    /// Mostra o diálogo e devolve o que foi digitado.
    /// </summary>
    /// <param name="arquivo">Nome do arquivo (apenas para a mensagem).</param>
    /// <param name="motivo">
    /// Motivo do pedido, ou erro da tentativa anterior (nulo na primeira vez).
    /// </param>
    /// <returns>A senha digitada, ou nula se o usuário cancelou.</returns>
    string? PedirSenha(string arquivo, string? motivo);
}
