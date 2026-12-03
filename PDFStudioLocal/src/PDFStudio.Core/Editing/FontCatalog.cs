using SkiaSharp;

namespace PDFStudio.Core.Editing;

/// <summary>
/// Uma fonte que o usuario pode escolher: a familia e, quando existe,
/// o <b>arquivo</b> que a gravacao vai embutir como <c>/FontFile2</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que o arquivo e parte da identidade.</b> A S14 decidiu que a fonte vai
/// <b>inteira</b> para o PDF (nao ha subsetter em runtime). Isso exige o
/// arquivo, nao so o nome: uma familia listada sem arquivo pode ser escolhida na
/// interface e <b>nao</b> pode ser gravada. Dai <see cref="CanEmbed"/> ser
/// explicito em vez de a lista esconder as fontes sem arquivo.
/// </para>
/// <para>
/// <b>Fontes do documento entram na lista.</b> O bloco editado pode usar uma
/// familia que so existe dentro do PDF (sem arquivo no sistema). Ela aparece
/// para o usuario reconhecer a fonte atual, marcada como nao embutivel.
/// </para>
/// </remarks>
/// <param name="Family">Nome da familia.</param>
/// <param name="FilePath">Arquivo TrueType, ou <c>null</c> quando nao ha um no sistema.</param>
/// <param name="IsInstalled">A familia esta instalada nesta maquina.</param>
/// <param name="IsFromDocument">A familia foi encontrada no PDF aberto.</param>
/// <param name="IsBold">O arquivo localizado e a variante negrito.</param>
/// <param name="IsItalic">O arquivo localizado e a variante italica.</param>
public sealed record FontChoice(
    string Family,
    string? FilePath,
    bool IsInstalled,
    bool IsFromDocument,
    bool IsBold = false,
    bool IsItalic = false)
{
    /// <summary>
    /// Verdadeiro quando ha arquivo para embutir. Sem ele a troca de fonte nao
    /// pode ser gravada — a S14 exige o arquivo para montar o <c>/FontFile2</c>.
    /// </summary>
    internal Lazy<string?>? CollectionFont { get; init; }
    public string? GetEmbeddingPath() => CollectionFont is null ? FilePath : CollectionFont.Value;

    public bool CanEmbed => !string.IsNullOrEmpty(FilePath) && File.Exists(FilePath);
}

/// <summary>
/// Lista as fontes disponiveis para o usuario escolher.
/// </summary>
/// <remarks>
/// <b>Interface porque a lista depende da maquina.</b> A resolucao le os
/// arquivos de fonte do sistema; sem poder troca-la, todo teste que encostasse
/// na lista ficaria a merce do host — o mesmo motivo de
/// <see cref="IFontFileLocator"/> (S14) e <see cref="IGlyphMeasurer"/> (S13).
/// </remarks>
public interface IFontCatalog
{
    /// <summary>Fontes instaladas, com o arquivo localizado quando existe.</summary>
    IReadOnlyList<FontChoice> Installed { get; }

    /// <summary>Fonte instalada com essa familia, ou <c>null</c>.</summary>
    FontChoice? Find(string family);

    /// <summary>
    /// Lista completa para a interface: as instaladas mais as familias do
    /// documento que nao estao instaladas, sem repeticao e em ordem alfabetica.
    /// </summary>
    IReadOnlyList<FontChoice> BuildChoices(IEnumerable<string>? documentFamilies);
}

/// <summary>
/// Catalogo real: varre as pastas de fontes do Windows e as fontes por usuario.
/// </summary>
/// <remarks>
/// <para>
/// <b>Le o nome real da familia em cada arquivo.</b> O nome do arquivo nao
/// serve: <c>arial.ttf</c> pode ser Arial, Arial Bold ou outra coisa. Cada
/// arquivo e aberto com o Skia so para ler a familia e o estilo.
/// </para>
/// <para>
/// <b>Prefere a variante Regular.</b> Uma familia costuma ter quatro arquivos
/// (<c>arial.ttf</c>, <c>arialbd.ttf</c>, <c>ariali.ttf</c>, <c>arialbi.ttf</c>).
/// Guardar "o primeiro que aparecer" depende da ordem de enumeracao do sistema de
/// arquivos — e trocar a fonte de um texto regular por um arquivo negrito
/// mudaria o desenho inteiro sem o usuario pedir.
/// </para>
/// <para>
/// Fontes de coleções TrueType são extraídas individualmente ao escolher uma família para incorporação.
/// </para>
/// </remarks>
public sealed class WindowsFontCatalog : IFontCatalog
{
    private sealed record Face(FontChoice Choice, int Weight, int Width, string? PostScriptName);
    private static readonly Lazy<ILookup<string, Face>> Faces = new(LoadFaces);
    private static readonly Lazy<ILookup<string?, Face>> PostScriptFaces = new(() =>
        Faces.Value.SelectMany(group => group).Where(face => !string.IsNullOrEmpty(face.PostScriptName))
             .ToLookup(face => face.PostScriptName, StringComparer.OrdinalIgnoreCase));
    private static readonly Lazy<IReadOnlyList<FontChoice>> Cache = new(() =>
        Faces.Value.Select(group => Closest(group, 400, false)!).ToList());

    public IReadOnlyList<FontChoice> Installed => Cache.Value;

    public FontChoice? Find(string family) => Find(family, 400, false);

    public static FontChoice? Find(string family, int weight, bool italic) =>
        string.IsNullOrWhiteSpace(family) ? null : Closest(Faces.Value[family], weight, italic);

    internal static string? FamilyForName(string name) =>
        PostScriptFaces.Value[name].FirstOrDefault()?.Choice.Family ?? Faces.Value[name].FirstOrDefault()?.Choice.Family;

    private static FontChoice? Closest(IEnumerable<Face> faces, int weight, bool italic) =>
        faces.OrderBy(face => face.Choice.IsItalic != italic)
             .ThenBy(face => Math.Abs(face.Width - 5))
             .ThenBy(face => Math.Abs(face.Weight - weight))
             .ThenBy(face => face.Choice.FilePath, StringComparer.OrdinalIgnoreCase)
             .Select(face => face.Choice)
             .FirstOrDefault();

    public IReadOnlyList<FontChoice> BuildChoices(IEnumerable<string>? documentFamilies)
    {
        var byFamily = new Dictionary<string, FontChoice>(StringComparer.OrdinalIgnoreCase);

        foreach (var choice in Installed)
        {
            byFamily.TryAdd(choice.Family, choice);
        }

        if (documentFamilies is not null)
        {
            foreach (var family in documentFamilies)
            {
                if (string.IsNullOrWhiteSpace(family))
                {
                    continue;
                }

                if (byFamily.TryGetValue(family, out var existing))
                {
                    byFamily[family] = existing with { IsFromDocument = true };
                    continue;
                }

                byFamily[family] = new FontChoice(
                    family, FilePath: null, IsInstalled: false, IsFromDocument: true);
            }
        }

        return byFamily.Values
            .OrderBy(c => c.Family, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static ILookup<string, Face> LoadFaces()
    {
        var faces = new List<Face>();
        foreach (var dir in FontDirectories())
        {
            string[] files;
            try
            {
                files = Directory.GetFiles(dir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files)
            {
                var extension = Path.GetExtension(file);
                bool collection = extension.Equals(".ttc", StringComparison.OrdinalIgnoreCase);
                if (!collection && !extension.Equals(".ttf", StringComparison.OrdinalIgnoreCase) &&
                    !extension.Equals(".otf", StringComparison.OrdinalIgnoreCase)) continue;

                try
                {
                    int count = collection ? TrueTypeSubsetter.CollectionCount(file) : FontResolver.HasTrueTypeOutlines(file) ? 1 : 0;
                    for (int index = 0; index < count; index++)
                    {
                        using var face = SKTypeface.FromFile(file, index);
                        if (face is null || string.IsNullOrWhiteSpace(face.FamilyName) ||
                            collection && face.GetTableSize(0x676c7966) == 0) continue;
                        var choice = new FontChoice(face.FamilyName, file, true, false, face.IsBold, face.IsItalic);
                        if (collection)
                        {
                            int selected = index;
                            choice = choice with { CollectionFont = new(() => TrueTypeSubsetter.ExtractCollectionFace(file, selected)) };
                        }
                        faces.Add(new Face(choice, face.FontWeight, face.FontWidth, face.PostScriptName));
                    }
                }
                catch (Exception)
                {
                    // Uma fonte ilegível não impede o uso das outras fontes.
                }
            }
        }
        return faces.ToLookup(face => face.Choice.Family, StringComparer.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> FontDirectories()
    {
        var system = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if (!string.IsNullOrEmpty(system))
        {
            yield return system;
        }

        // Fontes instaladas "para o usuario" ficam fora da pasta do sistema.
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(local))
        {
            yield return Path.Combine(local, "Microsoft", "Windows", "Fonts");
        }
    }
}
