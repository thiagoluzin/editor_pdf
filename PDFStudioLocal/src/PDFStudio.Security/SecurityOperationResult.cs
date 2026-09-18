namespace PDFStudio.Security;

/// <summary>
/// Resultado de proteger ou desproteger um PDF.
/// </summary>
/// <param name="Sucesso">A operação terminou e o arquivo de saída existe.</param>
/// <param name="Arquivo">Caminho do arquivo de saída.</param>
/// <param name="Mensagem">
/// Erro claro quando falhou; explicação quando funcionou. Nunca vazia, e nunca
/// contém senha.
/// </param>
/// <param name="Avisos">
/// Ressalvas sobre o que a proteção não garante (ver
/// <see cref="ProtectionPlanner"/>).
/// </param>
/// <param name="EstadoFinal">
/// Como o arquivo de saída ficou, <b>medido</b> depois da escrita — não o que
/// pretendíamos que ficasse.
/// </param>
/// <remarks>
/// <b>Falhar aqui é um resultado, não uma exceção.</b> Senha errada, arquivo
/// sem proteção e qpdf ausente são situações que o usuário provoca e a tela
/// precisa mostrar numa faixa, não num diálogo de exceção não tratada. Só o
/// que é defeito de programação (caminho nulo) vira exceção.
/// </remarks>
public sealed record SecurityOperationResult(
    bool Sucesso,
    string Arquivo,
    string Mensagem,
    IReadOnlyList<string> Avisos,
    ProtectionStatus? EstadoFinal)
{
    /// <summary>Atalho para o caso de falha sem avisos.</summary>
    /// <param name="arquivo">Caminho do arquivo.</param>
    /// <param name="mensagem">Motivo da falha.</param>
    /// <returns>Resultado de falha.</returns>
    public static SecurityOperationResult Falha(string arquivo, string mensagem) =>
        new(false, arquivo, mensagem, [], null);
}
