using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PDFStudio.Core.Editing;

/// <summary>Resultado de uma chamada ao qpdf.</summary>
/// <param name="ExitCode">Zero quando o qpdf terminou sem erro.</param>
/// <param name="StandardOutput">Saida (vazia na maioria dos comandos).</param>
/// <param name="StandardError">Avisos e erros — o qpdf escreve tudo em stderr.</param>
/// <param name="CommandLine">Linha reconstruida so para diagnostico e log.</param>
public sealed record QpdfResult(
    int ExitCode,
    string StandardOutput,
    string StandardError,
    string CommandLine)
{
    public bool Success => ExitCode == 0;
}

/// <summary>
/// Operacoes que produzem um documento <b>novo</b> e por isso nao podem ser
/// feitas por atualizacao incremental.
/// </summary>
/// <remarks>
/// <b>S15, conflito resolvido na especificacao.</b> Extrair paginas, inserir
/// paginas de outro PDF e mesclar sao operacoes <b>produtoras</b>: o resultado e
/// outro arquivo, com outros offsets, e o journal de edicoes do original nao
/// serve mais para ele. Operacao in-place (reordenar, girar, excluir, duplicar)
/// <b>nunca</b> chama qpdf — e verificavel por teste.
/// </remarks>
public interface IQpdfTool
{
    /// <summary>O executavel foi encontrado.</summary>
    bool IsAvailable { get; }

    /// <summary>Caminho do executavel, ou nulo quando nao foi encontrado.</summary>
    string? ExecutablePath { get; }

    /// <summary>Numero de paginas segundo o qpdf (<c>--show-npages</c>).</summary>
    int PageCount(string pdfPath);

    /// <summary>
    /// Extrai as paginas indicadas (1-based) para um PDF novo.
    /// </summary>
    QpdfResult ExtractPages(string sourcePdf, string outputPdf, IReadOnlyList<int> oneBasedPageNumbers);

    /// <summary>
    /// Divide o documento em arquivos de <paramref name="pagesPerFile"/> paginas
    /// cada, numa unica passagem (<c>--split-pages</c>).
    /// </summary>
    QpdfResult SplitPages(string sourcePdf, string outputPattern, int pagesPerFile);
    QpdfResult SplitPages(string sourcePdf, string outputPattern, int pagesPerFile, CancellationToken token) =>
        SplitPages(sourcePdf, outputPattern, pagesPerFile);

    /// <summary>
    /// Junta varios PDFs em um, na ordem da lista.
    /// </summary>
    QpdfResult Merge(IReadOnlyList<string> inputPdfs, string outputPdf, CancellationToken cancellationToken = default);

}

/// <summary>
/// O que o preparo de uma copia editavel precisa do qpdf — e <b>so</b> isso.
/// </summary>
/// <remarks>
/// <para>
/// <b>Interface estreita, e nao uma linha a mais no <see cref="IQpdfTool"/>.</b> O
/// <see cref="IQpdfTool"/> e a costura do merge, do split e do gerenciador de
/// paginas: quem o implementa (os falsos de S16a/S17, o compressor) nao tem o que
/// fazer com um metodo a mais, e um membro novo naquela interface obrigaria tres
/// arquivos de outras sessoes a mudar sem necessidade. Aqui a costura e do
/// consumidor: <see cref="EditableCopyPreparer"/>.
/// </para>
/// <para>
/// <b><see cref="QpdfTool"/> implementa as duas</b>, com o mesmo subprocesso e a
/// mesma regra de argumentos.
/// </para>
/// </remarks>
public interface IEditableCopyTool
{
    /// <summary>O executavel foi encontrado.</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Reescreve o PDF <b>sem</b> objetos comprimidos, sem xref stream e sem a
    /// dica de linearizacao — os tres marcadores que o gravador incremental
    /// recusa.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Medido em 2026-09-21 (qpdf 12.4.1), e o resultado e um so comando para
    /// tres recusas.</b> Partindo de um PDF com <c>/Type /ObjStm</c> e
    /// <c>/Type /XRef</c> gerados pelo proprio qpdf, o
    /// <c>--object-streams=disable</c> produziu um arquivo com <b>zero</b>
    /// ocorrencias dos dois marcadores e <b>zero</b> de <c>/Linearized</c>, e o
    /// <c>--check</c> do proprio qpdf aprovou ("No syntax or stream encoding
    /// errors found").
    /// </para>
    /// <para>
    /// <b>Nunca no mesmo caminho do original.</b> A saida e sempre um arquivo
    /// novo: o mapa de objetos e reescrito inteiro, entao o journal de edicoes do
    /// original deixa de valer — e o original do usuario nao pode ser tocado por
    /// uma operacao de preparo.
    /// </para>
    /// </remarks>
    QpdfResult DisableObjectStreams(
        string sourcePdf, string outputPdf, CancellationToken cancellationToken = default);
}

/// <summary>
/// qpdf por subprocesso.
/// </summary>
/// <remarks>
/// <para>
/// <b>Nunca uma string concatenada.</b> Os argumentos vao em
/// <see cref="ProcessStartInfo.ArgumentList"/> — um a um. Um caminho de arquivo
/// com espaco, aspas ou <c>&amp;</c> passa inteiro, porque nao ha shell nem
/// interpretacao: o Windows entrega o vetor direto ao executavel. Montar a linha
/// com interpolacao deixaria um nome de arquivo do usuario virar duas flags.
/// </para>
/// <para>
/// O binario nao vai para o git (<c>native/</c> e ignorado); quem o instala e
/// <c>tools/fetch-native.ps1</c>. Sem ele, <see cref="IsAvailable"/> e falso e a
/// operacao e recusada com motivo legivel — nunca "finge que funcionou".
/// </para>
/// </remarks>
public sealed class QpdfTool : IQpdfTool, IEditableCopyTool
{
    // qpdf reads inline stream data as Base64 directly from the JSON bytes.
    // The default JSON encoder writes '+' as a Unicode escape, which corrupts that input.
    private static readonly JsonSerializerOptions PatchOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static void WriteObjectPatch(string path, JsonObject definitions)
    {
        using var destination = File.Create(path);
        JsonSerializer.Serialize(destination, new { qpdf = new object[] { new { jsonversion = 2 }, definitions } }, PatchOptions);
    }

    /// <summary>Nome do executavel procurado em <c>native/qpdf/</c>.</summary>
    private const string ExecutableName = "qpdf.exe";

    private readonly string? _executablePath;
    private readonly TimeSpan _timeout;

    public QpdfTool()
        : this(ResolveExecutable(), TimeSpan.FromMinutes(5))
    {
    }

    /// <param name="executablePath">Caminho do qpdf (injetavel no teste).</param>
    /// <param name="timeout">Teto de execucao; estourado, o processo e morto.</param>
    public QpdfTool(string? executablePath, TimeSpan timeout)
    {
        _executablePath = executablePath;
        _timeout = timeout;
    }

    public bool IsAvailable => _executablePath is not null && File.Exists(_executablePath);

    public string? ExecutablePath => _executablePath;

    public int PageCount(string pdfPath)
    {
        var result = Run(["--show-npages", Normalize(pdfPath)]);
        return result.Success && int.TryParse(
            result.StandardOutput.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? n
            : throw new InvalidOperationException(
                $"Nao foi possivel ler o numero de paginas: {result.StandardError.Trim()}");
    }

    public QpdfResult ExtractPages(
        string sourcePdf, string outputPdf, IReadOnlyList<int> oneBasedPageNumbers)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePdf);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPdf);
        ArgumentNullException.ThrowIfNull(oneBasedPageNumbers);

        var numbers = oneBasedPageNumbers.Distinct().OrderBy(n => n).ToList();
        if (numbers.Count == 0)
        {
            throw new ArgumentException("Nenhuma pagina para extrair.", nameof(oneBasedPageNumbers));
        }

        if (numbers.Any(n => n < 1))
        {
            throw new ArgumentOutOfRangeException(
                nameof(oneBasedPageNumbers), "Paginas sao numeradas a partir de 1.");
        }

        // "--empty --pages <origem> <faixas> -- <saida>" e a forma de montar um
        // documento novo a partir de um recorte. O "--" obriga o qpdf a tratar o
        // que vem depois como nome de arquivo, mesmo que comece com '-' — e a
        // protecao do proprio qpdf para caminho hostil.
        return Run([
            "--empty",
            "--pages",
            Normalize(sourcePdf),
            BuildPageSpec(numbers),
            "--",
            Normalize(outputPdf),
        ]);
    }

    /// <summary>
    /// Divide o documento em varios arquivos de <paramref name="pagesPerFile"/>
    /// paginas cada, numa unica passagem (o <c>--split-pages</c> do qpdf).
    /// </summary>
    /// <remarks>
    /// <b>S17, DoD de 30 s.</b> Uma extracao por pagina releria o PDF inteiro
    /// 500 vezes; em disco lento isso estoura o limite. O <c>--split-pages</c>
    /// le o original uma vez e escreve todas as partes de uma vez — para
    /// "um arquivo por pagina" de 500 paginas sai em torno de 11 s. O
    /// <paramref name="outputPattern"/> leva <c>%d</c> (ex.: <c>parte-%d.pdf</c>);
    /// o qpdf zera o padding conforme o total de arquivos.
    /// </remarks>
    public QpdfResult SplitPages(string sourcePdf, string outputPattern, int pagesPerFile) => SplitPages(sourcePdf, outputPattern, pagesPerFile, default);

    public QpdfResult SplitPages(string sourcePdf, string outputPattern, int pagesPerFile, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePdf);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPattern);
        ArgumentOutOfRangeException.ThrowIfLessThan(pagesPerFile, 1);

        return Run([
            "--split-pages=" + pagesPerFile.ToString(CultureInfo.InvariantCulture),
            Normalize(sourcePdf),
            Normalize(outputPattern),
        ], token);
    }

    /// <summary>
    /// Junta varios PDFs em um, na ordem da lista.
    /// </summary>
    /// <remarks>
    /// <b>Armadilha nº 21 da S16.</b> Cada entrada e seguida de <c>1-z</c>
    /// (todas as paginas). Passar apenas o caminho do arquivo e o erro
    /// classico: o qpdf aceita, sai com 0 e NAO inclui nada — o merge
    /// "funciona" e devolve um PDF vazio.
    /// </remarks>
    public QpdfResult Merge(
        IReadOnlyList<string> inputPdfs, string outputPdf, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputPdfs);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPdf);

        if (inputPdfs.Count == 0)
        {
            throw new ArgumentException("Nenhum PDF para juntar.", nameof(inputPdfs));
        }

        var arguments = new List<string>(4 + (inputPdfs.Count * 2)) { "--empty", "--pages" };
        foreach (var input in inputPdfs)
        {
            arguments.Add(Normalize(input));
            arguments.Add("1-z");
        }

        arguments.Add("--");
        arguments.Add(Normalize(outputPdf));

        return Run(arguments, cancellationToken);
    }

    /// <summary>
    /// Reescreve o PDF sem objetos comprimidos, sem xref stream e sem a dica de
    /// linearizacao.
    /// </summary>
    /// <remarks>
    /// Mesma regra de argumentos das demais operacoes: vetor, nunca string
    /// concatenada. O <c>--object-streams=disable</c> e um valor de opcao (com
    /// <c>=</c>), e nao uma flag seguida de argumento.
    /// </remarks>
    public QpdfResult DisableObjectStreams(
        string sourcePdf, string outputPdf, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePdf);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPdf);

        return Run(
            ["--object-streams=disable", "--newline-before-endstream", Normalize(sourcePdf), Normalize(outputPdf)],
            cancellationToken);
    }

    /// <summary>
    /// Junta paginas consecutivas em faixas: <c>32-74</c> em vez de 43 numeros.
    /// </summary>
    internal static string BuildPageSpec(IReadOnlyList<int> sortedNumbers)
    {
        var parts = new List<string>();
        var start = sortedNumbers[0];
        var previous = sortedNumbers[0];

        for (var i = 1; i < sortedNumbers.Count; i++)
        {
            var current = sortedNumbers[i];
            if (current == previous + 1)
            {
                previous = current;
                continue;
            }

            parts.Add(start == previous
                ? start.ToString(CultureInfo.InvariantCulture)
                : FormattableString.Invariant($"{start}-{previous}"));
            start = current;
            previous = current;
        }

        parts.Add(start == previous
            ? start.ToString(CultureInfo.InvariantCulture)
            : FormattableString.Invariant($"{start}-{previous}"));

        return string.Join(',', parts);
    }

    private QpdfResult Run(IReadOnlyList<string> arguments) => Run(arguments, CancellationToken.None);

    internal QpdfResult Run(IReadOnlyList<string> arguments, CancellationToken cancellationToken, string? password = null)
    {
        if (!IsAvailable)
        {
            throw new InvalidOperationException(
                "qpdf nao encontrado em native/qpdf/. Rode tools/fetch-native.ps1 para instala-lo.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        // O executável expande o "?" de caminhos estendidos na linha de comando.
        // A lista de argumentos pela entrada padrão conserva o caminho literal.
        bool useArgumentStream = password != null || OperatingSystem.IsWindows() &&
            arguments.Any(a => a.StartsWith(@"\\?\", StringComparison.Ordinal)) &&
            arguments.All(a => a.IndexOfAny(['\r', '\n']) < 0);
        var startInfo = new ProcessStartInfo
        {
            FileName = _executablePath!,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = useArgumentStream,
        };

        if (useArgumentStream)
        {
            startInfo.StandardInputEncoding = new UTF8Encoding(false);
            startInfo.ArgumentList.Add("@-");
        }
        else
            foreach (var argument in arguments)
                startInfo.ArgumentList.Add(argument);

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Nao foi possivel iniciar o qpdf.");

        // Cancelamento: o WaitForExit e bloqueante, entao o token precisa matar
        // o processo de fora. E o que faz "cancelar no meio" sair em segundos em
        // vez de esperar o merge de 50 arquivos terminar (armadilha 18 da S16).
        using var registration = cancellationToken.Register(() =>
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // O processo terminou entre o cancelamento e o Kill.
            }
        });

        // Leitura antes do WaitForExit: o buffer do pipe enche e o processo
        // travaria esperando alguem consumir.
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        var input = useArgumentStream ? SendArgumentsAsync() : Task.CompletedTask;

        if (!process.WaitForExit((int)_timeout.TotalMilliseconds))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // O processo terminou entre o timeout e o Kill: nada a fazer.
            }

            throw new TimeoutException($"qpdf excedeu {_timeout.TotalSeconds}s e foi encerrado.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        input.GetAwaiter().GetResult();

        return new QpdfResult(
            process.ExitCode,
            output.GetAwaiter().GetResult(),
            error.GetAwaiter().GetResult(),
            Describe(arguments));

        async Task SendArgumentsAsync()
        {
            using var writer = process.StandardInput;
            if (password != null)
            {
                // Keep credentials out of process arguments and the diagnostic command line.
                if (password.IndexOfAny(['\r', '\n']) >= 0)
                {
                    await writer.WriteLineAsync("--password-mode=hex-bytes").ConfigureAwait(false);
                    await writer.WriteLineAsync("--password=" + Convert.ToHexString(Encoding.UTF8.GetBytes(password))).ConfigureAwait(false);
                }
                else await writer.WriteLineAsync("--password=" + password).ConfigureAwait(false);
            }
            foreach (string argument in arguments)
                await writer.WriteLineAsync(argument).ConfigureAwait(false);
        }
    }

    /// <summary>Linha apenas para log: nunca e executada.</summary>
    private string Describe(IReadOnlyList<string> arguments)
    {
        var sb = new StringBuilder(ExecutableName);
        foreach (var argument in arguments)
        {
            sb.Append(' ').Append(argument.Contains(' ', StringComparison.Ordinal)
                ? "\"" + argument + "\""
                : argument);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Caminho absoluto e com barras nativas.
    /// </summary>
    /// <remarks>
    /// O qpdf e um binario nativo do Windows: nao entende o <c>/tmp/x.pdf</c> que
    /// um shell POSIX produce. Converter evita que ele crie um arquivo num lugar
    /// que nao existe — medido na S14, custou uma sessao.
    /// </remarks>
    private static string Normalize(string path)
    {
        var fullPath = Path.GetFullPath(path.Replace('/', Path.DirectorySeparatorChar));
        if (!OperatingSystem.IsWindows() || fullPath.Length < 260 ||
            fullPath.StartsWith(@"\\?\", StringComparison.Ordinal) || fullPath.StartsWith(@"\\.\", StringComparison.Ordinal))
            return fullPath;

        return fullPath.StartsWith(@"\\", StringComparison.Ordinal)
            ? @"\\?\UNC\" + fullPath[2..]
            : @"\\?\" + fullPath;
    }

    /// <summary>
    /// Procura <c>native/qpdf/qpdf.exe</c> subindo a partir do diretorio do
    /// executavel, com a raiz do repositorio no caminho.
    /// </summary>
    private static string? ResolveExecutable()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable("PDFSTUDIO_QPDF");
        if (!string.IsNullOrWhiteSpace(fromEnvironment) && File.Exists(fromEnvironment))
        {
            return fromEnvironment;
        }

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "native", "qpdf", ExecutableName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        return null;
    }
}
