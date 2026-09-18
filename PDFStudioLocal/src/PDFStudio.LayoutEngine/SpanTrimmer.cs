using PDFStudio.DocumentModel;

namespace PDFStudio.Layout;

/// <summary>
/// Tira os espacos das pontas de uma sequencia de trechos.
/// </summary>
/// <remarks>
/// <para>
/// <b>Existe uma vez so porque a regra e a mesma em dois lugares.</b> O produtor
/// costuma abrir e fechar a linha com objetos que so tem espaco — medido em
/// <c>real-02-word.pdf</c>: o titulo sai como <c>"Relatorio de exemplo - Word
/// real "</c>, com o espaco final. No PDF ele nao significa nada; no DOCX vira
/// espaco antes da quebra de linha (e o Word ainda o mostra como marcacao), e na
/// celula de uma tabela vira <c>"Item "</c> em vez de <c>"Item"</c>. O paragrafo
/// e a celula precisam da mesma limpeza; duas copias divergiriam no primeiro
/// ajuste.
/// </para>
/// <para>
/// <b>O espaco do meio fica.</b> So as pontas do conjunto sao aparadas: o espaco
/// entre duas palavras continua sendo um espaco, e apaga-lo colaria as palavras.
/// </para>
/// </remarks>
internal static class SpanTrimmer
{
    /// <summary>Apara as pontas da lista, no lugar.</summary>
    public static void Trim(List<LayoutSpan> spans)
    {
        if (spans.Count == 0)
        {
            return;
        }

        spans[0] = spans[0] with { Text = spans[0].Text.TrimStart() };
        var last = spans.Count - 1;
        spans[last] = spans[last] with { Text = spans[last].Text.TrimEnd() };

        // Trecho que virou vazio some: manter um trecho sem texto faria o
        // exportador escrever um `w:r` vazio.
        spans.RemoveAll(s => s.Text.Length == 0);
    }

    /// <summary>Apara as pontas numa lista nova.</summary>
    public static IReadOnlyList<LayoutSpan> Trimmed(IEnumerable<LayoutSpan> spans)
    {
        var list = spans.ToList();
        Trim(list);
        return list;
    }
}
