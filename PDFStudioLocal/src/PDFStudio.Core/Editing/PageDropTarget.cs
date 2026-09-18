namespace PDFStudio.Core.Editing;

/// <summary>
/// Calculo do alvo do arrasto de paginas no painel.
/// </summary>
/// <remarks>
/// <para>
/// <b>S15.</b> So entra no Core para que a conta que decide "onde o item
/// arrastado cai" possa ser verificada por teste de unidade. A view pergunta
/// "metade de cima ou de baixo?" e "qual o indice cru sob o cursor?" e o
/// Core devolve o indice final (ou <c>null</c> para "nao mover").
/// </para>
/// <para>
/// O calculo vive no Core, nao no view-model, porque a unica coisa do WPF que
/// ele consome sao <c>bool</c>s por item. E o que faz uma mutacao que troque
/// o desconto das paginas arrastadas por zero virar defeito observavel,
/// em vez de passar em silencio como passaria se a conta estivesse so na view.
/// </para>
/// </remarks>
public static class PageDropTarget
{
    /// <summary>
    /// Indice final (na ordem visivel, ja sem as paginas arrastadas) onde o
    /// primeiro item do conjunto tem de entrar, ou <c>null</c> se o drop nao
    /// deve gerar comando.
    /// </summary>
    /// <param name="rawIndex">
    /// Indice do item sob o cursor na lista completa (inclusive arrastados).
    /// </param>
    /// <param name="lowerHalf">
    /// <c>true</c> se o cursor esta na metade de baixo do item (entra
    /// <b>depois</b>); <c>false</c> se na metade de cima (entra <b>antes</b>).
    /// </param>
    /// <param name="selectedFlags">
    /// Marcador de selecao por item da lista, na mesma ordem dos indices.
    /// </param>
    /// <param name="visibleCount">Quantos itens estao visiveis (= tamanho da lista).</param>
    public static int? Compute(
        int rawIndex, bool lowerHalf, IReadOnlyList<bool> selectedFlags, int visibleCount)
    {
        if (rawIndex < 0 || rawIndex >= visibleCount || rawIndex >= selectedFlags.Count)
        {
            return null;
        }

        // Soltar o conjunto sobre ele mesmo nao move nada. E a unica situacao
        // em que esta funcao devolve null por decisao; as outras sao geometria.
        if (selectedFlags[rawIndex])
        {
            return null;
        }

        // O `Move` retira as paginas arrastadas antes de inserir. Cada uma que
        // estava antes do alvo encolhe o indice final dele em uma unidade.
        var movedBefore = 0;
        for (var i = 0; i < rawIndex; i++)
        {
            if (selectedFlags[i])
            {
                movedBefore++;
            }
        }

        var target = rawIndex - movedBefore + (lowerHalf ? 1 : 0);
        var max = Math.Max(0, visibleCount - 1);
        return Math.Clamp(target, 0, max);
    }
}