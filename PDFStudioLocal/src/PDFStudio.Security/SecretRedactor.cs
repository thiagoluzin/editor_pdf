using System.Text;

namespace PDFStudio.Security;

/// <summary>
/// Tira a senha de qualquer texto que vá para log, exceção ou diagnóstico.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que existe como classe e não como boa intenção.</b> A S25 tem uma
/// definição de pronto que diz "nenhuma senha escrita em log (verificar o
/// arquivo de log)". Boa intenção não é verificável; uma função pura é. Toda
/// mensagem que este projeto produz passa por aqui, e o teste que prova a
/// ausência de senha chama <see cref="ContemSegredo"/> sobre a saída.
/// </para>
/// <para>
/// <b>Por que só a forma com <c>=</c> é aceita.</b> O qpdf aceita dois formatos
/// para criptografar: <c>--user-password=texto</c> e a forma posicional
/// <c>--encrypt texto-senha texto-dono bits</c>. A forma posicional é
/// <b>impossível</b> de redigir — não há como saber que o segundo argumento
/// é uma senha sem interpretar o comando. Por isso o <c>PdfProtector</c> usa
/// exclusivamente a forma com <c>=</c>: a redação deixa de ser "esperteza" e
/// passa a ser inspeção de prefixo.
/// </para>
/// </remarks>
public static class SecretRedactor
{
    /// <summary>O que substitui o valor de uma senha.</summary>
    public const string Marcador = "***";

    /// <summary>
    /// Prefixos que carregam segredo. A ordem não importa; o que importa é que
    /// a lista seja o <b>único</b> lugar onde se declara "isto é uma senha".
    /// </summary>
    private static readonly string[] Prefixos =
    [
        "--password=",
        "--user-password=",
        "--owner-password=",
    ];

    /// <summary>
    /// Redige um texto já montado: <c>--password=hunter2</c> vira
    /// <c>--password=***</c>.
    /// </summary>
    /// <param name="texto">Texto possivelmente com senha.</param>
    /// <returns>O mesmo texto com os valores de senha substituídos.</returns>
    public static string Redigir(string? texto)
    {
        if (string.IsNullOrEmpty(texto))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(texto.Length);
        var posicao = 0;

        while (posicao < texto.Length)
        {
            var prefixo = EncontrarPrefixo(texto, posicao);
            if (prefixo is null)
            {
                builder.Append(texto[posicao]);
                posicao++;
                continue;
            }

            builder.Append(prefixo).Append(Marcador);
            posicao += prefixo.Length;

            // Consome o valor até o próximo espaço (ou o fim do texto). Um
            // argumento com espaço chegaria aqui como uma unica string porque
            // o ArgumentList entrega os argumentos separados.
            while (posicao < texto.Length && texto[posicao] != ' ')
            {
                posicao++;
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// Redige um vetor de argumentos (o que vai para o log). O vetor em si
    /// segue intacto para o processo — só a cópia impressa é redigida.
    /// </summary>
    /// <param name="argumentos">Argumentos como entregues ao processo.</param>
    /// <returns>Argumentos próprios para log.</returns>
    public static IReadOnlyList<string> Redigir(IEnumerable<string> argumentos)
    {
        var redigidos = new List<string>();
        foreach (var argumento in argumentos)
        {
            redigidos.Add(Redigir(argumento));
        }

        return redigidos;
    }

    /// <summary>
    /// Reconstrói a linha de comando só para diagnóstico, já redigida.
    /// </summary>
    /// <param name="executavel">Nome do executável (não o caminho).</param>
    /// <param name="argumentos">Argumentos entregues ao processo.</param>
    /// <returns>Uma linha que pode ir para o log sem vazar nada.</returns>
    public static string Descrever(string executavel, IEnumerable<string> argumentos)
    {
        var builder = new StringBuilder(executavel);
        foreach (var argumento in Redigir(argumentos))
        {
            builder.Append(' ').Append(argumento.Contains(' ', StringComparison.Ordinal)
                ? "\"" + argumento + "\""
                : argumento);
        }

        return builder.ToString();
    }

    /// <summary>
    /// O texto contém a senha informada? É a asserção que fecha a definição de
    /// pronto "nenhuma senha escrita em log".
    /// </summary>
    /// <param name="texto">Texto a verificar (log, exceção, linha de comando).</param>
    /// <param name="senha">Senha que não pode aparecer.</param>
    /// <returns>Verdadeiro quando a senha vazou para o texto.</returns>
    /// <remarks>
    /// Senha nula, vazia ou só de espaços não conta: não há o que vazar, e
    /// tratar "" como "vazou" faria toda asserção passar por acidente (o mesmo
    /// defeito do teste que passava porque a fixture já era JPEG, na S24).
    /// </remarks>
    public static bool ContemSegredo(string? texto, string? senha) =>
        !string.IsNullOrWhiteSpace(texto)
        && !string.IsNullOrWhiteSpace(senha)
        && texto.Contains(senha, StringComparison.Ordinal);

    private static string? EncontrarPrefixo(string texto, int posicao)
    {
        foreach (var prefixo in Prefixos)
        {
            if (posicao + prefixo.Length <= texto.Length
                && string.CompareOrdinal(texto, posicao, prefixo, 0, prefixo.Length) == 0)
            {
                return prefixo;
            }
        }

        return null;
    }
}
