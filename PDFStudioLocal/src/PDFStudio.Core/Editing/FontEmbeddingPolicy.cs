using System.Text;

namespace PDFStudio.Core.Editing;

/// <summary>Localiza o arquivo de uma fonte instalada (para ler a licença).</summary>
public interface IFontFileLocator
{
    /// <summary>Caminho do arquivo da família, ou nulo se não encontrado.</summary>
    string? Locate(string family);
}

/// <summary>
/// Localizador padrão: varre a pasta de fontes do Windows uma vez e guarda o
/// mapa família → arquivo.
/// </summary>
/// <remarks>
/// A varredura abre cada arquivo para ler o nome real da família — o
/// <b>nome do arquivo</b> não serve (<c>arial.ttf</c> pode ser Arial, Arial Bold
/// ou outra coisa). O mapa é estático e preguiçoso: a primeira edição paga o
/// custo, as seguintes não.
/// </remarks>
public sealed class WindowsFontFileLocator : IFontFileLocator
{
    private static readonly Lazy<Dictionary<string, string>> Map =
        new(Build, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

    public string? Locate(string family)
    {
        if (string.IsNullOrWhiteSpace(family))
        {
            return null;
        }

        return Map.Value.TryGetValue(family, out var path) ? path : null;
    }

    private static Dictionary<string, string> Build()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var dir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                return map;
            }

            foreach (var file in Directory.EnumerateFiles(dir))
            {
                var ext = Path.GetExtension(file);
                if (ext is not (".ttf" or ".otf"))
                {
                    continue;
                }

                try
                {
                    using var typeface = SkiaSharp.SKTypeface.FromFile(file);
                    var name = typeface?.FamilyName;
                    if (!string.IsNullOrEmpty(name) && !map.ContainsKey(name))
                    {
                        map[name] = file;
                    }
                }
                catch (Exception)
                {
                    // Fonte ilegível ou protegida: simplesmente não entra no mapa.
                }
            }
        }
        catch (Exception)
        {
            // Sem acesso à pasta de fontes: o mapa fica vazio e a política
            // recusa por não conseguir verificar a licença.
        }

        return map;
    }
}

/// <summary>Resultado da verificação de licença de uma fonte.</summary>
/// <param name="Allowed">Pode embutir.</param>
/// <param name="Reason">Motivo legível; nulo quando permitido.</param>
/// <param name="FsType">Valor lido da tabela <c>OS/2</c>, quando legível.</param>
public sealed record EmbeddingVerdict(bool Allowed, string? Reason, ushort? FsType);

/// <summary>
/// Decide se uma fonte pode ser <b>embutida</b> no PDF, lendo o
/// <c>fsType</c> da tabela <c>OS/2</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Armadilha nº 3 da S14: isto é recusa, não aviso.</b>
/// <c>fsType</c> 2 (licença restrita) ou 4 (preview &amp; print) <b>proíbe</b>
/// reembutir. Não é "avisar e seguir": gravar a fonte assim viola a licença, e
/// o arquivo sai com uma fonte que juridicamente não deveria estar lá.
/// </para>
/// <para>
/// <b>Sem arquivo, sem permissão.</b> Se o arquivo da fonte não for
/// localizado, ou o <c>fsType</c> não puder ser lido, a política <b>recusa</b>:
/// não é possível afirmar que a licença permite. Recusar é o único lado seguro
/// da dúvida.
/// </para>
/// </remarks>
public static class FontEmbeddingPolicy
{
    /// <summary><c>fsType</c> bit 1 (0x0002): licença restrita — <b>proíbe</b>.</summary>
    public const ushort RestrictedLicense = 0x0002;

    /// <summary><c>fsType</c> bit 2 (0x0004): preview &amp; print — <b>proíbe</b>.</summary>
    public const ushort PreviewAndPrint = 0x0004;

    /// <summary><c>fsType</c> bit 3 (0x0008): embedding editável — permite.</summary>
    public const ushort Editable = 0x0008;

    /// <summary><c>fsType</c> bit 9 (0x0200): só bitmap — não há contorno para embutir.</summary>
    public const ushort BitmapEmbeddingOnly = 0x0200;

    /// <summary><c>fsType</c> bit 8 (0x0100): proíbe subsetting (embutir inteira).</summary>
    public const ushort NoSubsetting = 0x0100;

    public static EmbeddingVerdict Evaluate(string? fontPath)
    {
        if (string.IsNullOrEmpty(fontPath) || !File.Exists(fontPath))
        {
            return new EmbeddingVerdict(
                false,
                "arquivo da fonte nao localizado: sem ler o fsType nao ha como " +
                "afirmar que a licenca permite embutir",
                null);
        }

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(fontPath);
        }
        catch (Exception ex)
        {
            return new EmbeddingVerdict(false, $"arquivo da fonte ilegivel ({ex.GetType().Name})", null);
        }

        var fsType = ReadFsType(bytes);
        if (fsType is null)
        {
            return new EmbeddingVerdict(
                false, "nao foi possivel ler o fsType da tabela OS/2", null);
        }

        return Evaluate(fsType.Value);
    }

    /// <summary>Aplica as regras da licença a um <c>fsType</c> já lido.</summary>
    public static EmbeddingVerdict Evaluate(ushort fsType)
    {
        if ((fsType & RestrictedLicense) != 0)
        {
            return new EmbeddingVerdict(
                false, $"fsType 0x{fsType:X4} tem licenca restrita (bit 1): reembutir e proibido", fsType);
        }

        if ((fsType & PreviewAndPrint) != 0)
        {
            return new EmbeddingVerdict(
                false, $"fsType 0x{fsType:X4} e 'preview & print' (bit 2): reembutir e proibido", fsType);
        }

        if ((fsType & BitmapEmbeddingOnly) != 0)
        {
            return new EmbeddingVerdict(
                false, $"fsType 0x{fsType:X4} so permite embedding de bitmap: nao ha contorno", fsType);
        }

        var notes = new List<string>();
        if ((fsType & Editable) != 0)
        {
            notes.Add("bit 'editable' presente");
        }
        if ((fsType & NoSubsetting) != 0)
        {
            notes.Add("subsetting proibido — embutir a fonte inteira");
        }

        return new EmbeddingVerdict(
            true,
            notes.Count > 0 ? string.Join("; ", notes) : null,
            fsType);
    }

    /// <summary>
    /// Lê o <c>fsType</c> da tabela <c>OS/2</c> de um arquivo sfnt (TTF/OTF).
    /// </summary>
    /// <returns>O valor, ou <c>null</c> se o arquivo não for sfnt legível.</returns>
    /// <remarks>
    /// <c>fsType</c> fica no offset 8 da tabela <c>OS/2</c>. O diretório de
    /// tabelas começa no byte 12: <c>numTables</c> no offset 4 e, a partir de
    /// 12, registros de 16 bytes (tag, checksum, offset, length).
    /// </remarks>
    public static ushort? ReadFsType(byte[] bytes)
    {
        try
        {
            if (bytes.Length < 12)
            {
                return null;
            }

            // 'ttcf' = TrueType Collection: o diretório não está no offset 0.
            if (bytes[0] == (byte)'t' && bytes[1] == (byte)'t' &&
                bytes[2] == (byte)'c' && bytes[3] == (byte)'f')
            {
                return null;
            }

            var numTables = ReadUInt16(bytes, 4);

            for (var i = 0; i < numTables; i++)
            {
                var record = 12 + (i * 16);
                if (record + 16 > bytes.Length)
                {
                    return null;
                }

                var tag = Encoding.ASCII.GetString(bytes, record, 4);
                if (!string.Equals(tag, "OS/2", StringComparison.Ordinal))
                {
                    continue;
                }

                var tableOffset = ReadUInt32(bytes, record + 8);

                // fsType esta no offset 8 da tabela OS/2 (que tem 10+ bytes).
                if (tableOffset + 10 > (uint)bytes.Length)
                {
                    return null;
                }

                return ReadUInt16(bytes, (int)tableOffset + 8);
            }

            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static ushort ReadUInt16(byte[] bytes, int offset) =>
        (ushort)((bytes[offset] << 8) | bytes[offset + 1]);

    private static uint ReadUInt32(byte[] bytes, int offset) =>
        ((uint)bytes[offset] << 24) |
        ((uint)bytes[offset + 1] << 16) |
        ((uint)bytes[offset + 2] << 8) |
        bytes[offset + 3];
}
