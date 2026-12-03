using System.Text;
using System.Text.RegularExpressions;

namespace PDFStudio.OCR;

/// <summary>
/// Decodificacao CTC "gulosa" (greedy) da saida do reconhecedor.
/// </summary>
/// <remarks>
/// <para>
/// <b>O que a rede devolve.</b> Para cada fatia de tempo (uma coluna da linha
/// recortada) o reconhecedor devolve uma distribuicao sobre as
/// <see cref="OcrModelSet.ExpectedRecognitionClasses"/> classes. O CTC define a
/// classe 0 como <b>branco</b> ("nenhuma letra aqui") e codifica repeticao
/// emitindo a mesma letra em fatias consecutivas. Decodificar e: tomar o
/// argmax de cada fatia, juntar fatias iguais consecutivas numa so, e tirar os
/// brancos.
/// </para>
/// <para>
/// <b>Por que gulosa e nao beam search.</b> A busca em feixe ganha frações de
/// ponto em dicionarios grandes (chinês, 6625 classes), onde a ambiguidade
/// entre caracteres vizinhos e real. Num dicionario latino de 187 classes a
/// gulosa chega no mesmo lugar a uma fracao do custo, e o DoD exige tempo por
/// pagina registrado.
/// </para>
/// </remarks>
public static partial class CtcDecoder
{
    // The Arabic recognizer emits glyphs in scan order. Preserve Latin words and
    // numeric expressions while restoring the reading order of the Arabic text.
    [GeneratedRegex(@"(?:[A-Za-z\p{Nd}]+(?:[ :*./%+_-]+[A-Za-z\p{Nd}]+)*)|(?:[\uD800-\uDBFF][\uDC00-\uDFFF]|[\s\S])\p{M}*", RegexOptions.CultureInvariant)]
    private static partial Regex ArabicScanTokens();

    public static string ArabicReadingOrder(string scanOrder) =>
        string.Concat(ArabicScanTokens().Matches(scanOrder).Reverse().Select(match => match.Value));

    /// <summary>Indice do branco do CTC. Nunca vira caractere.</summary>
    public const int BlankIndex = 0;

    /// <summary>
    /// Le o dicionario do reconhecedor e devolve as chaves na ordem das classes
    /// do modelo: <c>[branco, ...linhas do arquivo..., " "]</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por que nao basta ler as linhas.</b> O modelo tem
    /// <see cref="OcrModelSet.ExpectedRecognitionClasses"/> classes e o arquivo
    /// tem 185 linhas. Os dois indices que faltam sao o branco do CTC, na
    /// posicao 0, e o espaco, no fim — e essa e exatamente a ordem que o
    /// RapidOCR monta (<c>insert_special_char</c>). Errar aqui nao lanca nada:
    /// desloca <b>todos</b> os caracteres e devolve lixo com confianca alta.
    /// </para>
    /// <para>
    /// A conferencia do total esta em <see cref="OcrModelSet.ExpectedRecognitionClasses"/>
    /// e e feita no carregamento do reconhecedor.
    /// </para>
    /// </remarks>
    public static string[] LoadKeys(string dictionaryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dictionaryPath);
        var linhas = new List<string>();
        foreach (var linha in File.ReadLines(dictionaryPath, Encoding.UTF8))
        {
            linhas.Add(linha.Trim('\n').Trim("\r\n".ToCharArray()));
        }

        linhas.Add(" ");
        linhas.Insert(BlankIndex, "blank");
        return linhas.ToArray();
    }

    /// <summary>
    /// Decodifica uma linha.
    /// </summary>
    /// <param name="probabilities">Saida do modelo: <c>[tempos * classes]</c>, tempo-mais-externo.</param>
    /// <param name="timeSteps">Quantas fatias de tempo.</param>
    /// <param name="classes">Quantas classes por fatia.</param>
    /// <param name="keys">Chaves na ordem das classes (ver <see cref="LoadKeys"/>).</param>
    /// <returns>O texto e a confianca (media das probabilidades dos caracteres mantidos).</returns>
    /// <remarks>
    /// <b>Confianca zero e significativo.</b> Quando so ha branco, nao sobra
    /// caractere nenhum e a media seria sobre conjunto vazio. A referencia
    /// devolve 0 nesse caso, e nao 1: "nao reconheci nada" nao pode chegar como
    /// "reconheci com certeza total", senao a media da pagina sobe e mascara o
    /// problema.
    /// </remarks>
    public static (string Text, double Confidence) Decode(
        ReadOnlySpan<float> probabilities,
        int timeSteps,
        int classes,
        IReadOnlyList<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (probabilities.Length < timeSteps * classes)
            throw new ArgumentException(
                $"O buffer tem {probabilities.Length} valores, mas {timeSteps}x{classes} sao necessarios.",
                nameof(probabilities));

        var texto = new StringBuilder(timeSteps);
        double soma = 0;
        var contados = 0;
        var anterior = -1;

        for (var t = 0; t < timeSteps; t++)
        {
            var base_ = t * classes;
            var melhor = 0;
            var melhorValor = probabilities[base_];
            for (var c = 1; c < classes; c++)
            {
                var valor = probabilities[base_ + c];
                if (valor > melhorValor)
                {
                    melhorValor = valor;
                    melhor = c;
                }
            }

            // Colapsa repeticoes consecutivas e descarta o branco.
            if (melhor == BlankIndex)
            {
                anterior = melhor;
                continue;
            }

            if (melhor == anterior)
            {
                continue;
            }

            if (melhor < keys.Count)
            {
                texto.Append(keys[melhor]);
            }

            soma += melhorValor;
            contados++;
            anterior = melhor;
        }

        var confianca = contados == 0 ? 0.0 : soma / contados;
        return (texto.ToString(), confianca);
    }
}
