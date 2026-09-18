namespace PDFStudio.OCR;

/// <summary>
/// Resultado da procura pelos modelos do RapidOCR em disco (S20b).
/// </summary>
/// <param name="Disponivel">Verdadeiro quando os quatro arquivos foram achados.</param>
/// <param name="Caminho">O diretorio que tinha os modelos, ou <c>null</c>.</param>
/// <param name="Motivo">
/// Sempre preenchido: o caminho achado, ou a lista do que foi procurado. Um
/// "OCR indisponivel" sem dizer onde procurou manda o usuario cacar um problema
/// que ele nao tem como ver.
/// </param>
/// <param name="Procurados">Todos os caminhos testados, na ordem.</param>
public sealed record OcrAvailability(
    bool Disponivel,
    string? Caminho,
    string Motivo,
    IReadOnlyList<string> Procurados)
{
    /// <summary>Os modelos encontrados, ou <c>null</c> quando nao ha.</summary>
    public OcrModelSet? Modelos { get; init; }
}

/// <summary>
/// Onde os modelos do OCR estao numa maquina instalada (S20b).
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que isto existe.</b> O instalador da S26 poe <c>models\</c> <b>ao lado
/// do executavel</b> ("para o app funcionar SEM INTERNET"), e o unico caminho
/// que o codigo conhecia era <c>AppPaths.ModelsDirectory</c>, em
/// <c>%LOCALAPPDATA%</c> — que numa maquina limpa esta <b>vazio</b>. Sem este
/// localizador, o OCR reportaria "indisponivel" exatamente na maquina que o
/// instalador provisionou, e nenhum teste veria: os testes leem
/// <c>&lt;repo&gt;/models/ocr</c>.
/// </para>
/// <para>
/// <b>O padrao e o do <c>QpdfTool</c></b> (resolver subindo a partir do
/// diretorio base): o binario nativo do qpdf e o modelo do OCR tem o mesmo
/// problema — sao arquivos que o git nao carrega e que o instalador poe do lado
/// do executavel.
/// </para>
/// <para>
/// <b>Integridade nao e conferida aqui, de proposito.</b>
/// <see cref="OcrModelSet.TryFromDirectory"/> so exige que os quatro arquivos
/// <b>existam</b>; quem confere o SHA256 publicado e
/// <see cref="OcrModelSet.Verify"/>, que hasheia 14 MB e por isso nao entra em
/// caminho quente. Modelo truncado por download interrompido passa por aqui e
/// falha depois, dentro do ONNX — registrado em <c>PENDENCIAS.md</c>.
/// </para>
/// </remarks>
public static class OcrModelLocator
{
    /// <summary>Pasta que o instalador copia para o lado do executavel.</summary>
    public const string PastaModelos = "models";

    /// <summary>Subpasta com os modelos do RapidOCR dentro de <see cref="PastaModelos"/>.</summary>
    public const string PastaOcr = "ocr";

    /// <summary>
    /// Os caminhos a testar: <c>&lt;base&gt;/models/ocr</c> de cada diretorio acima
    /// do base, e depois os extras (que ja vem completos).
    /// </summary>
    /// <param name="diretorioBase">
    /// De onde comecar a subir; <c>null</c> usa <see cref="AppContext.BaseDirectory"/>.
    /// </param>
    /// <param name="extras">
    /// Caminhos completos a testar no fim (ex.: <c>AppPaths.ModelsDirectory</c>).
    /// Entram <b>do jeito que estao</b> — quem chama e que sabe se o extra ja e
    /// a pasta do OCR ou a pasta que a contem.
    /// </param>
    public static IReadOnlyList<string> Candidatos(
        string? diretorioBase = null,
        IEnumerable<string>? extras = null)
    {
        var lista = new List<string>();

        DirectoryInfo? atual = new(
            string.IsNullOrWhiteSpace(diretorioBase) ? AppContext.BaseDirectory : diretorioBase);

        while (atual is not null)
        {
            lista.Add(Path.Combine(atual.FullName, PastaModelos, PastaOcr));
            atual = atual.Parent;
        }

        if (extras is not null)
        {
            foreach (var extra in extras)
            {
                if (!string.IsNullOrWhiteSpace(extra))
                {
                    lista.Add(extra);
                }
            }
        }

        return lista;
    }

    /// <summary>
    /// Procura os modelos e devolve a disponibilidade, sem lancar.
    /// </summary>
    public static OcrAvailability Localizar(
        string? diretorioBase = null,
        IEnumerable<string>? extras = null)
    {
        var procurados = Candidatos(diretorioBase, extras);

        foreach (var candidato in procurados)
        {
            if (!OcrModelSet.TryFromDirectory(candidato, out var modelos, out _))
            {
                continue;
            }

            return new OcrAvailability(
                true,
                candidato,
                $"modelos do OCR encontrados em {candidato}.",
                procurados)
            {
                Modelos = modelos,
            };
        }

        return new OcrAvailability(
            false,
            null,
            "os modelos do OCR nao estao em disco (14 MB que o instalador copia para " +
            $"'{PastaModelos}\\{PastaOcr}' ao lado do executavel). Caminhos procurados: " +
            string.Join(" | ", procurados) + ".",
            procurados);
    }
}
