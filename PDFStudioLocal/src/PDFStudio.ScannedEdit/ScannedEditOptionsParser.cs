using System.Globalization;
using PDFStudio.DocumentModel;

namespace PDFStudio.ScannedEdit;

/// <summary>
/// O resultado do parse dos ajustes manuais do painel: as opções válidas
/// (componentes inválidos ignorados) e os erros por campo.
/// </summary>
/// <remarks>
/// <b>Opções e erros viajam juntos de propósito.</b> Um campo mal digitado não
/// derruba os outros (o usuário corrige tudo de uma vez, sem perder o que já
/// estava certo) — mas quem chama <b>não deve aplicar</b> enquanto
/// <see cref="Erros"/> não estiver vazio (o painel mantém o Prever desligado).
/// O parse parcial existe para o campo certo não sumir da tela.
/// </remarks>
/// <param name="Options">Ajustes válidos sobre o <see cref="ScannedEditOptions.Default"/>.</param>
/// <param name="Erros">Mensagens por campo inválido; vazio quando tudo parseou.</param>
public sealed record ScannedEditParseResult(
    ScannedEditOptions Options,
    IReadOnlyList<string> Erros)
{
    /// <summary>Verdadeiro quando todo campo parseou (o painel pode Prever).</summary>
    public bool Valida => Erros.Count == 0;
}

/// <summary>
/// Converte os ajustes manuais digitados no painel de regiões (S20d) em
/// <see cref="ScannedEditOptions"/> — a fronteira texto → número da armadilha 10.
/// </summary>
/// <remarks>
/// <para>
/// <b>Cultura invariante, de propósito.</b> Sob um host pt-BR,
/// <c>double.Parse("1.5")</c> com a cultura corrente lê "1.5" como
/// <b>quinze</b> (o ponto é separador de milhar) — o tamanho da fonte mudaria
/// dez vezes sem ninguém perceber. Todo número aqui parseia com
/// <see cref="CultureInfo.InvariantCulture"/>; a vírgula decimal do teclado
/// pt-BR é recusada com erro legível, não reinterpretada.
/// </para>
/// <para>
/// <b>Cor em hex, não em nome.</b> "#7A00FF" (com ou sem "#", maiúsculas ou
/// não) vira <see cref="ModelColor"/> opaco. Nome de cor ("vermelho") depende
/// de cultura e de dicionário — hex é fechado e testável.
/// </para>
/// <para>
/// <b>Campo vazio é "usar o estimado"</b>: tamanho/cor vazios viram
/// <c>null</c> (o motor estima) e offsets vazios viram 0 — o mesmo que não
/// tocar nos campos.
/// </para>
/// </remarks>
public static class ScannedEditOptionsParser
{
    /// <summary>Parseia os quatro campos do painel. Nunca lança: erro vira
    /// mensagem em <see cref="ScannedEditParseResult.Erros"/>.</summary>
    /// <param name="tamanhoFonte">Corpo em pixels ("12", "12.5"); vazio = estimado.</param>
    /// <param name="cor">Hex "#RRGGBB"; vazio = estimada.</param>
    /// <param name="deslocamentoX">Offset horizontal em pixels ("0", "-3.5").</param>
    /// <param name="deslocamentoY">Offset vertical em pixels.</param>
    /// <param name="fontFamily">Família instalada escolhida para reescrever a linha.</param>
    public static ScannedEditParseResult Parse(
        string? tamanhoFonte,
        string? cor,
        string? deslocamentoX,
        string? deslocamentoY,
        string? fontFamily = null)
    {
        var erros = new List<string>();
        double? tamanho = ParseNumero(tamanhoFonte, "tamanho da fonte", positivo: true, erros);
        double offsetX = ParseNumero(deslocamentoX, "deslocamento X", positivo: false, erros) ?? 0;
        double offsetY = ParseNumero(deslocamentoY, "deslocamento Y", positivo: false, erros) ?? 0;
        var corModelo = ParseCor(cor, erros);
        var family = string.IsNullOrWhiteSpace(fontFamily) ? null : fontFamily.Trim();
        if (family != null && !PDFStudio.Core.Editing.TextEngine.IsFamilyInstalled(family))
            erros.Add($"A fonte {family} não está instalada neste computador.");

        var opcoes = ScannedEditOptions.Default with
        {
            FontSize = tamanho,
            FontFamily = family,
            Color = corModelo,
            OffsetX = offsetX,
            OffsetY = offsetY,
        };

        return new ScannedEditParseResult(opcoes, erros);
    }

    /// <summary>Verdadeiro quando existe algum ajuste manual — o que separa uma
    /// edição de estilo (texto repetido mas reposicionado/recolorido) de uma
    /// edição identidade sem efeito.</summary>
    public static bool TemAjustes(ScannedEditOptions opcoes) =>
        opcoes.FontSize is not null || opcoes.FontFamily is not null
        || opcoes.Color is not null
        || opcoes.OffsetX != 0
        || opcoes.OffsetY != 0;

    private static double? ParseNumero(string? texto, string campo, bool positivo, List<string> erros)
    {
        if (string.IsNullOrWhiteSpace(texto))
        {
            return null;
        }

        // IsFinite no mesmo gate: "NaN"/"Infinity" parseiam como valores
        // especiais e NaN escapa do teste de positivo (NaN <= 0 e false) —
        // TextSize = NaN desenharia indefinido, fora do que o preview mostrou.
        if (!double.TryParse(
                texto.Trim(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var valor) || !double.IsFinite(valor))
        {
            erros.Add($"{campo}: '{texto}' não é número (use ponto decimal, ex.: 12.5).");
            return null;
        }

        if (positivo && valor <= 0)
        {
            erros.Add($"{campo}: '{texto}' tem de ser maior que zero.");
            return null;
        }

        return valor;
    }

    private static ModelColor? ParseCor(string? texto, List<string> erros)
    {
        if (string.IsNullOrWhiteSpace(texto))
        {
            return null;
        }

        var hex = texto.Trim().TrimStart('#');
        if (hex.Length != 6 || !EHexadecimal(hex))
        {
            erros.Add($"cor: '{texto}' não é hex RRGGBB (ex.: #7A00FF).");
            return null;
        }

        return new ModelColor(
            255,
            Convert.ToByte(hex.Substring(0, 2), 16),
            Convert.ToByte(hex.Substring(2, 2), 16),
            Convert.ToByte(hex.Substring(4, 2), 16));
    }

    private static bool EHexadecimal(string texto)
    {
        foreach (var c in texto)
        {
            if (!Uri.IsHexDigit(c))
            {
                return false;
            }
        }

        return true;
    }
}
