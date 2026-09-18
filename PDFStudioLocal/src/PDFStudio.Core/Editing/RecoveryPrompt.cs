namespace PDFStudio.Core.Editing;

/// <summary>
/// O que a UI tem de perguntar antes de descartar um workspace recuperado
/// (armadilha 13).
/// </summary>
/// <param name="HaTrabalhoNaoSalvo">
/// Existe edicao que nunca chegou ao PDF do usuario.
/// </param>
/// <param name="PadraoDescartar">
/// Qual resposta vem marcada. E <c>false</c> sempre que ha trabalho: a
/// armadilha 13 e perder edicao por um Enter apressado num dialogo que a
/// pessoa nao leu.
/// </param>
/// <param name="Motivo">Frase pronta para a UI, com os numeros.</param>
/// <param name="ComandosPendentes">
/// Quantos registros o journal tem; <c>-1</c> quando o journal existe mas nao
/// pode ser lido.
/// </param>
/// <remarks>
/// <para>
/// <b>Por que isto existe (S10a, achado R7).</b> O recovery devolvia um
/// <see cref="WorkspaceRecoveryStatus"/>, que e um <b>status</b>: descreve o
/// estado do workspace e para aih. Nao ha nele nada que responda "ha trabalho
/// nao salvo?" nem "qual e o default do dialogo?" — as duas perguntas que a
/// armadilha 13 faz. Sem uma resposta no motor, cada janela de UI inventa a
/// sua, e o default vira o que o primeiro `MessageBox` oferecer.
/// </para>
/// <para>
/// <b>Journal ilegivel conta como trabalho.</b> Se nao da para ler, nao da
/// para provar que esta vazio — e "provavelmente vazio" e o lado errado para
/// errar quando o custo do erro e apagar o que o usuario digitou.
/// </para>
/// </remarks>
public sealed record RecoveryPrompt(
    bool HaTrabalhoNaoSalvo,
    bool PadraoDescartar,
    string Motivo,
    int ComandosPendentes)
{
    /// <summary>Sem edicao pendente: pode descartar sem perguntar nada.</summary>
    public static RecoveryPrompt SemTrabalho() =>
        new(false, false, "Nao ha edicao pendente neste workspace.", 0);

    /// <summary>
    /// Ha <paramref name="comandos"/> registros no journal. O default continua
    /// sendo <b>nao</b> descartar.
    /// </summary>
    public static RecoveryPrompt ComTrabalho(int comandos)
    {
        var plural = comandos == 1 ? "comando" : "comandos";
        return new RecoveryPrompt(
            true,
            false,
            $"Ha {comandos} {plural} de edicao que nunca chegaram ao arquivo original. " +
            "Descartar perde esse trabalho; o padrao e manter.",
            comandos);
    }

    /// <summary>
    /// O journal existe mas nao pode ser lido: trata como trabalho pendente.
    /// </summary>
    /// <param name="ex">A excecao da leitura (versao incompativel ou corrupcao).</param>
    public static RecoveryPrompt JournalIlegivel(Exception ex) =>
        new(
            true,
            false,
            "O journal deste workspace existe mas nao pode ser lido (" + ex.GetType().Name +
            "). Nao da para provar que esta vazio, entao o padrao e manter.",
            -1);
}
