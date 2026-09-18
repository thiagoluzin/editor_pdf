namespace PDFStudio.Compression;

/// <summary>
/// O texto do resultado <b>medido</b>, para a tela mostrar depois de gravar.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que o preview não basta.</b> O preview é um teto estimado pela área
/// dos pixels; este texto é o que o arquivo tem depois de existir. Os dois
/// números <i>não</i> batem por construção, e é por isso que os dois aparecem:
/// o usuário compara o que foi prometido com o que foi entregue.
/// </para>
/// <para>
/// <b>Por que no motor, e não na tela.</b> O caso que importa é o arquivo que
/// <b>cresce</b>. A atualização incremental anexa os streams novos e deixa os
/// antigos no prefixo, então sem compactação o arquivo fica maior — e um
/// resultado maior sem explicação é lido como defeito do programa. Decidir o
/// que dizer aqui, e poder medir essa decisão num teste, é o mesmo motivo pelo
/// qual o <c>BatchReport</c> da S26 também mora no motor.
/// </para>
/// </remarks>
public static class CompressionReport
{
    /// <summary>
    /// O relatório em linhas: o antes/depois, o que foi feito, o que ficou de
    /// fora e onde o arquivo foi gravado.
    /// </summary>
    public static string ToDisplayText(this CompressionResult resultado)
    {
        ArgumentNullException.ThrowIfNull(resultado);

        var linhas = new List<string>
        {
            $"{CompressionSizes.Formatar(resultado.FileBytesBefore)} → " +
            $"{CompressionSizes.Formatar(resultado.FileBytesAfter)}  " +
            $"({DescreverVariacao(resultado)})",
        };

        linhas.Add(
            resultado.ImagesResampled > 0
                ? $"{resultado.ImagesResampled} imagem(ns) reamostrada(s)."
                : "Nenhuma imagem foi reamostrada: o ganho deste perfil vem da " +
                  "compactação estrutural.");

        if (resultado.DuplicatesRemoved > 0)
        {
            linhas.Add(
                $"{resultado.DuplicatesRemoved} imagem(ns) duplicada(s) removida(s) — " +
                $"{CompressionSizes.Formatar(resultado.DuplicateBytesSaved)} a menos.");
        }

        // O motivo de não ter compactado. Só aparece quando foi pedido e não
        // aconteceu; sem isso, um arquivo maior ficaria sem explicação.
        if (!string.IsNullOrWhiteSpace(resultado.CompactionNote))
        {
            linhas.Add(resultado.CompactionNote!);
        }

        if (resultado.Skipped.Count > 0)
        {
            linhas.Add($"{resultado.Skipped.Count} imagem(ns) ficaram de fora:");
            foreach (var (id, motivo) in resultado.Skipped)
            {
                linhas.Add($"  {id}: {motivo}");
            }
        }

        linhas.Add($"Gravado em {resultado.OutputPath}");
        return string.Join(Environment.NewLine, linhas);
    }

    /// <summary>
    /// A variação, com a palavra que o número sozinho não dá.
    /// </summary>
    /// <remarks>
    /// <b>O zero é do lado de "não cresceu", e isso é decisão.</b>
    /// <see cref="CompressionResult.FileReductionRatio"/> já vem com piso em
    /// zero, então um arquivo que cresceu daria <c>"0 %"</c> — indistinguível de
    /// um que ficou do mesmo tamanho. Quem separa os dois é
    /// <see cref="CompressionResult.FileBytesSaved"/>, que pode ser negativo; e
    /// a fronteira é <c>&lt; 0</c>, não <c>&lt;= 0</c>, porque "economizou zero"
    /// é uma economia de zero e não um crescimento.
    /// </remarks>
    private static string DescreverVariacao(CompressionResult resultado) =>
        resultado.FileBytesSaved < 0
            ? "o arquivo cresceu"
            : CompressionSizes.FormatarReducao(resultado.FileReductionRatio);
}
