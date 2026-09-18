namespace PDFStudio.Security;

/// <summary>
/// A decisão sobre editar um documento assinado.
/// </summary>
/// <param name="PodeEditar">A edição pode seguir.</param>
/// <param name="Motivo">Por que não pode, quando não pode.</param>
/// <param name="Aviso">
/// O texto que precisa ser mostrado ao usuário. Não nulo exatamente quando o
/// documento é assinado — inclusive no caminho em que a edição é liberada,
/// porque "liberada" aqui significa "o usuário foi avisado e confirmou", não
/// "não havia assinatura".
/// </param>
public sealed record SignatureDecision(bool PodeEditar, string? Motivo, string? Aviso);

/// <summary>
/// A porta pela qual toda edição de documento assinado precisa passar.
/// </summary>
/// <remarks>
/// <b>Por que existe uma classe para um <c>if</c>.</b> A definição de pronto diz
/// "o aviso aparece <b>antes</b> de salvar". Um <c>if</c> dentro do ViewModel
/// cumpre a frase na tela e não cumpre a garantia: nada impede que um caminho
/// novo de salvamento esqueça o aviso. Centralizar transforma a ordem em
/// contrato — sem confirmação, <see cref="SignatureDecision.PodeEditar"/> é
/// falso — e permite testar a ordem sem abrir janela.
/// <para>
/// <b>O que este portão não faz:</b> não preserva assinatura, não revalida, não
/// copia <c>/ByteRange</c> para o arquivo novo. As três coisas seriam
/// falsificação: o hash deixaria de corresponder ao conteúdo, e o arquivo
/// passaria a <b>afirmar</b> uma autoria que já não se sustenta. A única saída
/// honesta é avisar e, se o usuário confirmar, entregar um documento sem
/// assinatura válida — nunca um documento com assinatura mentirosa.
/// </para>
/// </remarks>
public static class SignatureGate
{
    /// <summary>
    /// Avalia se a edição pode seguir.
    /// </summary>
    /// <param name="info">O que a detecção descobriu (nula = não verificado).</param>
    /// <param name="usuarioConfirmou">
    /// O usuário viu o aviso e confirmou que aceita invalidar a assinatura.
    /// </param>
    /// <returns>A decisão.</returns>
    public static SignatureDecision Avaliar(SignatureInfo? info, bool usuarioConfirmou)
    {
        if (info is null || !info.Assinado)
        {
            return new SignatureDecision(true, null, null);
        }

        var aviso = info.AvisoAntesDeEditar;

        if (!usuarioConfirmou)
        {
            return new SignatureDecision(
                false,
                "O documento é assinado digitalmente e o usuário ainda não " +
                "confirmou que aceita invalidar a assinatura.",
                aviso);
        }

        return new SignatureDecision(true, null, aviso);
    }
}
