using System.Security.Cryptography;

namespace PDFStudio.OCR;

/// <summary>
/// Os tres modelos ONNX do RapidOCR (PP-OCRv4) mais o dicionario do
/// reconhecedor, resolvidos a partir de um diretorio.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que um tipo proprio e nao tres strings soltas.</b> Os quatro arquivos
/// formam um conjunto <b>indissociavel</b>: o dicionario tem de casar com o
/// reconhecedor (187 classes = 1 branco do CTC + 185 linhas do arquivo + 1
/// espaco), e o detector tem de ser da mesma geracao do classificador. Passar
/// caminhos avulsos permitiria montar combinacoes que compilam, carregam e
/// devolvem lixo. Aqui a combinacao e validada de uma vez.
/// </para>
/// <para>
/// <b>Origem e licenca.</b> Modelos convertidos do PaddleOCR pelo projeto
/// RapidOCR, publicados no ModelScope (<c>RapidAI/RapidOCR</c>, revisao
/// <c>v3.9.2</c>), licenca Apache-2.0. Os <see cref="ExpectedSha256"/> sao os
/// publicados no <c>default_models.yaml</c> do proprio RapidOCR — servem para
/// provar que o arquivo baixado nao foi corrompido nem trocado.
/// </para>
/// </remarks>
public sealed class OcrModelSet
{
    public const string DetectionFileName = "ch_PP-OCRv4_det_mobile.onnx";
    public const string RecognitionFileName = "latin_PP-OCRv3_rec_mobile.onnx";
    public const string ClassificationFileName = "ch_ppocr_mobile_v2.0_cls_mobile.onnx";
    public const string RecognitionKeysFileName = "latin_dict.txt";

    /// <summary>
    /// Quantas classes o reconhecedor latino produz. Tem de casar com
    /// <c>1 + linhasDoDicionario + 1</c>; se nao casar o dicionario esta errado
    /// e todo caractere sai deslocado.
    /// </summary>
    public const int ExpectedRecognitionClasses = 187;

    private OcrModelSet(string directory, OcrRecognitionProfile? profile = null)
    {
        Directory = directory;
        DetectionPath = Path.Combine(directory, DetectionFileName);
        Profile = profile;
        RecognitionPath = Path.Combine(directory, profile?.File ?? RecognitionFileName);
        ClassificationPath = Path.Combine(directory, ClassificationFileName);
        RecognitionKeysPath = Path.Combine(directory, RecognitionKeysFileName);
    }

    /// <summary>Diretorio que contem os modelos.</summary>
    public string Directory { get; }
    public OcrRecognitionProfile? Profile { get; }
    public OcrModelSet ForLanguage(OcrRecognitionProfile profile)
    {
        if (!OcrRecognitionProfile.All.Contains(profile)) throw new ArgumentOutOfRangeException(nameof(profile));
        if (profile == OcrRecognitionProfile.Default) return FromDirectory(Directory);
        var set = new OcrModelSet(Directory, profile);
        using var stream = File.OpenRead(set.RecognitionPath);
        if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(profile.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"O modelo de OCR para {profile.Title} está danificado.");
        return set;
    }

    public string DetectionPath { get; }
    public string RecognitionPath { get; }
    public string ClassificationPath { get; }
    public string RecognitionKeysPath { get; }

    /// <summary>
    /// SHA256 publicado pelo RapidOCR para cada arquivo.ndice: 0=det, 1=rec,
    /// 2=cls (o dicionario nao e publicado, por isso nao entra).
    /// </summary>
    public static IReadOnlyDictionary<string, string> ExpectedSha256 { get; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [DetectionFileName] = "d2a7720d45a54257208b1e13e36a8479894cb74155a5efe29462512d42f49da9",
            [RecognitionFileName] = "e9d7a33667e8aaa702862975186adf2012e3f390cc0f9422865957125f8071cf",
            [ClassificationFileName] = "e47acedf663230f8863ff1ab0e64dd2d82b838fceb5957146dab185a89d6215c",
        };

    /// <summary>
    /// Monta o conjunto a partir de um diretorio, exigindo que os quatro
    /// arquivos existam.
    /// </summary>
    /// <exception cref="FileNotFoundException">
    /// Algum arquivo falta. A mensagem lista <b>todos</b> os ausentes de uma vez:
    /// descobrir um por execucao, num download de 14 MB, e castigo desnecessario.
    /// </exception>
    public static OcrModelSet FromDirectory(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var set = new OcrModelSet(directory);
        var ausentes = new[]
            {
                set.DetectionPath,
                set.RecognitionPath,
                set.ClassificationPath,
                set.RecognitionKeysPath,
            }
            .Where(p => !File.Exists(p))
            .Select(Path.GetFileName)
            .ToArray();

        if (ausentes.Length > 0)
        {
            throw new FileNotFoundException(
                $"Faltando {ausentes.Length} arquivo(s) de modelo em \"{directory}\": " +
                $"{string.Join(", ", ausentes)}. " +
                "Os modelos nao vao no git (ver DEPENDENCIAS.md para as URLs de download).");
        }

        return set;
    }

    /// <summary>Tenta montar o conjunto sem lancar, devolvendo o motivo.</summary>
    public static bool TryFromDirectory(string directory, out OcrModelSet? set, out string? reason)
    {
        try
        {
            set = FromDirectory(directory);
            reason = null;
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            set = null;
            reason = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Confere o SHA256 dos tres .onnx contra o publicado pelo RapidOCR.
    /// </summary>
    /// <returns>Os nomes dos arquivos que <b>nao</b> bateram (vazio = integro).</returns>
    /// <remarks>
    /// Nao e chamado no caminho quente: sao 14 MB para hashear a cada abertura
    /// de documento. Existe para diagnostico — modelo corrompido por download
    /// interrompido nao da excecao, da <b>lixo silencioso</b>, e esse e o pior
    /// tipo de falha num recurso que roda offline.
    /// </remarks>
    public IReadOnlyList<string> Verify()
    {
        var divergentes = new List<string>();
        foreach (var (defaultName, defaultHash) in ExpectedSha256)
        {
            bool selected = defaultName == RecognitionFileName && Profile is not null;
            var nome = selected ? Profile!.File : defaultName;
            var esperado = selected ? Profile!.Sha256 : defaultHash;
            var caminho = Path.Combine(Directory, nome);
            if (!File.Exists(caminho))
            {
                divergentes.Add(nome);
                continue;
            }

            using var stream = File.OpenRead(caminho);
            var hex = Convert.ToHexString(SHA256.HashData(stream));
            if (!string.Equals(hex, esperado, StringComparison.OrdinalIgnoreCase))
            {
                divergentes.Add(nome);
            }
        }

        return divergentes;
    }
}
