using System.Globalization;
using System.Text;

namespace PDFStudio.Core.Split;

/// <summary>
/// Transforma texto vindo do PDF (título de marcador) em nome de arquivo válido
/// no Windows.
/// </summary>
/// <remarks>
/// <b>Armadilha nº 3 da S17.</b> O título de um bookmark é dado do arquivo, não
/// escolha do usuário: contém <c>/</c>, <c>:</c>, <c>*</c>, <c>?</c>, aspas,
/// emoji, pode ser vazio e pode se repetir. Confiar nele como caminho é abrir
/// a porta para gravar fora do diretório de destino — ou não gravar nada.
/// <para>
/// O que sai daqui é sempre um nome (nunca um caminho) e sempre dentro do
/// limite de comprimento, para que o teste de MAX_PATH (armadilha nº 4) tenha
/// um valor previsível para medir.
/// </para>
/// </remarks>
public static class FileNameSanitizer
{
    /// <summary>
    /// Teto do nome. O Windows limita o <b>caminho</b> a 259 caracteres; sem
    /// teto no nome, um único título longo estouraria qualquer diretório.
    /// </summary>
    public const int MaxLength = 80;

    /// <summary>Nome usado quando o título é vazio ou só tem caractere inválido.</summary>
    public const string FallbackName = "sem-titulo";

    private static readonly char[] Invalid = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// Nome de arquivo válido (sem extensão). Nunca vazio, nunca reservado,
    /// nunca com caractere inválido e nunca terminando em ponto ou espaço.
    /// </summary>
    public static string Sanitize(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return FallbackName;
        }

        var builder = new StringBuilder(title.Length);
        var lastWasSeparator = false;

        foreach (var c in title)
        {
            // Caractere de controle é inválido mesmo quando não está na lista:
            // um \n no nome derruba o File.Move com ArgumentException.
            if (char.IsControl(c) || Array.IndexOf(Invalid, c) >= 0)
            {
                AppendSeparator(builder, ref lastWasSeparator);
                continue;
            }

            builder.Append(c);
            lastWasSeparator = false;
        }

        var name = builder.ToString().Trim();

        // Ponto ou espaço no fim: o Windows apaga em silêncio e dois títulos
        // diferentes ("Capítulo 1" e "Capítulo 1.") colidiriam no disco.
        name = name.TrimEnd('.', ' ');

        if (name.Length > MaxLength)
        {
            name = name[..MaxLength].TrimEnd('.', ' ', '-', '_');
        }

        if (name.Length == 0)
        {
            return FallbackName;
        }

        return Reserved.Contains(name) ? "_" + name : name;
    }

    /// <summary>
    /// Nome único dentro da operação: dois marcadores com o mesmo título viram
    /// <c>Capítulo</c> e <c>Capítulo (2)</c>, nunca um sobrescrevendo o outro.
    /// </summary>
    /// <remarks>
    /// <b>Armadilha nº 7 da S17.</b> A colisão aqui é <b>dentro da mesma
    /// operação</b> — o arquivo ainda não existe no disco, então "já existe?"
    /// não pega. É o motivo de deduplicar no planejamento e não na gravação.
    /// </remarks>
    public static string Deduplicate(string name, ISet<string> alreadyUsed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        if (alreadyUsed.Add(name))
        {
            return name;
        }

        for (var suffix = 2; suffix < 1000; suffix++)
        {
            var candidate = FormattableString.Invariant($"{name} ({suffix})");
            if (alreadyUsed.Add(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException(
            $"Não foi possível gerar um nome único a partir de '{name}'.");
    }

    private static void AppendSeparator(StringBuilder builder, ref bool lastWasSeparator)
    {
        if (lastWasSeparator)
        {
            return;
        }

        builder.Append('-');
        lastWasSeparator = true;
    }
}
