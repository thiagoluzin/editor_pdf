using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using PDFStudio.Core;
using PDFStudio.Office;
using WeCantSpell.Hunspell;

namespace PDFStudio.UI.Viewing;

public sealed record SpellingLanguage(string Code, string Title, string FileName)
{
    private static readonly Lazy<IReadOnlyList<SpellingLanguage>> Languages = new(Discover);
    public static IReadOnlyList<SpellingLanguage> Available() => Languages.Value;

    private static IReadOnlyList<SpellingLanguage> Discover()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "native", "libreoffice");
        if (!Directory.Exists(Path.Combine(root, "share", "extensions")) && new LibreOfficeConverter().ExecutablePath is { } office)
            root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(office)!, ".."));
        var extensions = Path.Combine(root, "share", "extensions");
        if (!Directory.Exists(extensions)) return [];
        var languages = new List<SpellingLanguage>();
        foreach (var folder in Directory.EnumerateDirectories(extensions, "dict-*"))
        {
            try
            {
                var manifest = Path.Combine(folder, "dictionaries.xcu");
                if (!File.Exists(manifest))
                {
                    foreach (var aff in Directory.EnumerateFiles(folder, "*.aff"))
                        Add(Path.GetFileNameWithoutExtension(aff).Replace('_', '-'), Path.ChangeExtension(aff, ".dic"));
                    continue;
                }
                XNamespace registry = "http://openoffice.org/2001/registry";
                foreach (var node in XDocument.Load(manifest).Descendants("node"))
                {
                    string? Property(string name) => node.Elements("prop").FirstOrDefault(
                        p => (string?)p.Attribute(registry + "name") == name)?.Element("value")?.Value;
                    if (Property("Format") != "DICT_SPELL" || Property("Locales") is not { } locales) continue;
                    var location = Property("Locations")?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                        .FirstOrDefault(s => s.StartsWith("%origin%/", StringComparison.Ordinal) && s.EndsWith(".dic", StringComparison.OrdinalIgnoreCase));
                    if (location == null) continue;
                    var file = Path.GetFullPath(Path.Combine(folder, location[9..]));
                    if (!file.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                        !File.Exists(Path.ChangeExtension(file, ".aff"))) continue;
                    foreach (var locale in locales.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) Add(locale, file);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException)
            { Serilog.Log.Warning(error, "Falha ao ler dicionários em {Folder}", folder); }
        }
        return languages.DistinctBy(l => l.Code).OrderBy(l => l.Code != "pt-BR").ThenBy(l => l.Title).ToArray();

        void Add(string code, string file)
        {
            if (!File.Exists(file)) return;
            try
            {
                var culture = CultureInfo.GetCultureInfo(code, true);
                languages.Add(new(culture.Name, culture.NativeName, file));
            }
            catch (CultureNotFoundException) { }
        }
    }
}

internal sealed record SpellingIssue(int Start, string Word, string[] Suggestions);
public sealed record SpellingPreferences(string Language = "pt-BR", bool Underline = true);

internal static partial class SpellingDictionary
{
    private static readonly object Gate = new();
    private static string? _loadedPath;
    private static WordList? _dictionary;
    internal static event Action<string>? PersonalWordsChanged;

    [GeneratedRegex(@"[\p{L}][\p{L}\p{M}]*(?:['’\-][\p{L}][\p{L}\p{M}]*)*")]
    private static partial Regex Words();

    private static WordList Load(SpellingLanguage language, CancellationToken token)
    {
        lock (Gate)
        {
            token.ThrowIfCancellationRequested();
            if (_loadedPath != language.FileName || _dictionary is null)
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                _dictionary = WordList.CreateFromFiles(language.FileName);
                _loadedPath = language.FileName;
            }
            return _dictionary;
        }
    }

    private static IEnumerable<Match> Misspellings(SpellingLanguage language, WordList dictionary,
        string content, int start, CancellationToken token, string? personalFolder)
    {
        var personal = PersonalWords(PersonalPath(language, personalFolder), language);
        for (var m = Words().Match(content, Math.Min(start, content.Length)); m.Success; m = m.NextMatch())
        {
            token.ThrowIfCancellationRequested();
            var word = m.Value.Normalize();
            if (personal.Contains(word) || dictionary.Check(word)) continue;
            yield return m;
        }
    }

    public static (int Start, int Length)[] Ranges(SpellingLanguage language, string content, CancellationToken token) =>
        Misspellings(language, Load(language, token), content, 0, token, null).Select(m => (m.Index, m.Length)).ToArray();

    public static SpellingIssue? Next(SpellingLanguage language, string content, int start, CancellationToken token, string? personalFolder = null)
    {
        var dictionary = Load(language, token);
        foreach (var m in Misspellings(language, dictionary, content, start, token, personalFolder))
        {
            var word = m.Value.Normalize();
            var suggestions = new List<string>();
            // Some dictionaries prefer a hyphenated compound to correcting a repeated keystroke.
            if (word.Length <= 128)
                for (int i = 1; i < word.Length; i++)
                    if (word[i] == word[i - 1] && char.IsLetter(word[i]) && dictionary.Check(word.Remove(i, 1)))
                        suggestions.Add(word.Remove(i, 1));
            return new(m.Index, m.Value, suggestions.Concat(dictionary.Suggest(word)).Distinct().Take(12).ToArray());
        }
        return null;
    }

    private static string PersonalPath(SpellingLanguage language, string? folder) =>
        Path.Combine(folder ?? Path.Combine(AppPaths.LocalAppDataRoot, "dicionarios"), language.Code + ".txt");

    private static HashSet<string> PersonalWords(string path, SpellingLanguage language)
    {
        var words = new HashSet<string>(StringComparer.Create(CultureInfo.GetCultureInfo(language.Code), true));
        if (!File.Exists(path)) return words;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var reader = new StreamReader(file);
        while (reader.ReadLine() is { } word) words.Add(word);
        return words;
    }

    public static string[] ListPersonal(SpellingLanguage language, string? personalFolder = null) =>
        PersonalWords(PersonalPath(language, personalFolder), language)
            .Order(StringComparer.Create(CultureInfo.GetCultureInfo(language.Code), true)).ToArray();

    public static void Add(SpellingLanguage language, string word, string? personalFolder = null)
    {
        word = word.Trim().Normalize();
        var match = Words().Match(word);
        if (!match.Success || match.Length != word.Length)
            throw new ArgumentException("Digite uma palavra por vez.");
        UpdatePersonal(language, word, true, personalFolder);
    }

    public static void Remove(SpellingLanguage language, string word, string? personalFolder = null) =>
        UpdatePersonal(language, word, false, personalFolder);

    private static void UpdatePersonal(SpellingLanguage language, string word, bool add, string? personalFolder)
    {
        var path = PersonalPath(language, personalFolder);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
        using var guard = new Mutex(false, @"Local\PDFStudio-Dictionary-" + id);
        try { if (!guard.WaitOne(TimeSpan.FromSeconds(3))) throw new IOException("O dicionário está em uso. Tente novamente."); }
        catch (AbandonedMutexException) { }
        try
        {
            var words = PersonalWords(path, language);
            if (!(add ? words.Add(word) : words.Remove(word))) return;
            var temp = path + "." + Guid.NewGuid().ToString("N");
            try { File.WriteAllLines(temp, words.Order()); File.Move(temp, path, true); }
            finally { File.Delete(temp); }
        }
        finally { guard.ReleaseMutex(); }
        if (personalFolder == null) PersonalWordsChanged?.Invoke(language.Code);
    }
}
