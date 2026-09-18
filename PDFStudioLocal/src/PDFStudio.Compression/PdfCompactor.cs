using System.Diagnostics;

namespace PDFStudio.Compression;

/// <summary>
/// O que a compactação deve fazer além de reescrever o arquivo.
/// </summary>
/// <param name="ObjectStreams">
/// Agrupar objetos em streams comprimidos (<c>--object-streams=generate</c>).
/// É o que realmente derruba o tamanho de um PDF com muitos objetos pequenos.
/// </param>
/// <param name="Linearize">
/// Reescrever para "fast web view" (abre antes de baixar tudo). Custa alguns
/// bytes a mais e só vale para arquivo que vai para a web.
/// </param>
/// <param name="CompressionLevel">
/// Nível de compressão dos streams que o qpdf escrever (0 a 9).
/// </param>
public sealed record CompactionOptions(
    bool ObjectStreams = true,
    bool Linearize = false,
    int CompressionLevel = 9);

/// <summary>
/// O resultado de uma compactação.
/// </summary>
/// <param name="Applied">Se o arquivo foi reescrito pelo qpdf.</param>
/// <param name="BytesBefore">Tamanho antes.</param>
/// <param name="BytesAfter">Tamanho depois.</param>
/// <param name="Motivo">
/// Por que não compactou, quando não compactou. Nunca é silencioso: comprimir
/// é justamente o pedido, então falhar sem motivo deixaria o usuário com um
/// arquivo maior achando que a compressão não funciona.
/// </param>
public sealed record CompactionResult(
    bool Applied,
    long BytesBefore,
    long BytesAfter,
    string? Motivo)
{
    /// <summary>Bytes economizados pela compactação.</summary>
    public long BytesSaved => BytesBefore - BytesAfter;
}

/// <summary>
/// Reescreve o PDF para valer de fato: descarta os objetos órfãos que a
/// atualização incremental deixou para trás.
/// </summary>
public interface IPdfCompactor
{
    /// <summary>Se o qpdf está no lugar esperado.</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Reescreve <paramref name="inputPath"/> em <paramref name="outputPath"/>.
    /// Os caminhos precisam ser diferentes — o qpdf recusa ler e escrever o
    /// mesmo arquivo.
    /// </summary>
    CompactionResult Compact(
        string inputPath, string outputPath, CompactionOptions? options = null);
}

/// <inheritdoc cref="IPdfCompactor"/>
/// <remarks>
/// <b>Por que existe um runner próprio aqui em vez de usar o
/// <c>IQpdfTool</c>:</b> a interface dele expõe <c>PageCount</c>,
/// <c>ExtractPages</c>, <c>SplitPages</c> e <c>Merge</c> — nenhuma execução
/// genérica. Abrir a interface seria mexer em código de outra sessão e em um
/// contrato que outros consumidores já implementam; duplicar quarenta linhas de
/// subprocesso dentro do próprio território custa menos e não arrisca nada.
/// <para>
/// As convenções são as mesmas do <c>QpdfTool</c> (S13), porque foram
/// conquistadas na prática: argumentos em lista (nunca uma linha de shell),
/// leitura de stdout/stderr <b>antes</b> do <c>WaitForExit</c> — o buffer do
/// pipe enche e o processo travaria esperando alguém consumir — e timeout com
/// kill da árvore inteira.
/// </para>
/// </remarks>
public sealed class PdfCompactor : IPdfCompactor
{
    private const string ExecutableName = "qpdf.exe";

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(5);

    private readonly string? _executablePath;
    private readonly TimeSpan _timeout;

    public PdfCompactor()
        : this(ResolveExecutable(), DefaultTimeout)
    {
    }

    public PdfCompactor(string? executablePath, TimeSpan timeout)
    {
        _executablePath = executablePath;
        _timeout = timeout;
    }

    /// <inheritdoc />
    public bool IsAvailable => _executablePath is not null && File.Exists(_executablePath);

    /// <inheritdoc />
    public CompactionResult Compact(
        string inputPath, string outputPath, CompactionOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        var opcoes = options ?? new CompactionOptions();
        var antes = File.Exists(inputPath) ? new FileInfo(inputPath).Length : 0;

        if (!IsAvailable)
        {
            return new CompactionResult(
                false, antes, antes,
                "qpdf não encontrado (native/qpdf/qpdf.exe ou PDFSTUDIO_QPDF).");
        }

        if (string.Equals(
                Path.GetFullPath(inputPath), Path.GetFullPath(outputPath),
                StringComparison.OrdinalIgnoreCase))
        {
            return new CompactionResult(
                false, antes, antes, "o qpdf não lê e escreve o mesmo arquivo.");
        }

        var arguments = new List<string>
        {
            $"--compression-level={Math.Clamp(opcoes.CompressionLevel, 0, 9)}",
        };

        if (opcoes.ObjectStreams)
        {
            arguments.Add("--object-streams=generate");
        }

        if (opcoes.Linearize)
        {
            arguments.Add("--linearize");
        }

        arguments.Add(inputPath);
        arguments.Add(outputPath);

        var (exitCode, erro) = Run(arguments);
        if (exitCode != 0 || !File.Exists(outputPath))
        {
            return new CompactionResult(
                false, antes, antes,
                $"qpdf saiu com {exitCode}: {Trim(erro)}");
        }

        return new CompactionResult(true, antes, new FileInfo(outputPath).Length, null);
    }

    private (int ExitCode, string Error) Run(IReadOnlyList<string> arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = _executablePath!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Não foi possível iniciar o qpdf.");

        // Antes do WaitForExit: se o buffer do pipe encher, o qpdf para de
        // escrever e espera — e o WaitForExit espera ele. Deadlock.
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();

        if (!process.WaitForExit((int)_timeout.TotalMilliseconds))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // Terminou entre o timeout e o Kill.
            }

            throw new TimeoutException(
                $"qpdf excedeu {_timeout.TotalSeconds}s e foi encerrado.");
        }

        return (process.ExitCode, error.Result + output.Result);
    }

    private static string Trim(string? texto)
    {
        var limpo = (texto ?? string.Empty).Trim();
        return limpo.Length <= 300 ? limpo : limpo[..300] + "...";
    }

    /// <summary>
    /// Procura o qpdf: variável <c>PDFSTUDIO_QPDF</c> ou
    /// <c>native/qpdf/qpdf.exe</c> subindo a partir do diretório base.
    /// </summary>
    /// <remarks>
    /// Mesma regra do <c>QpdfTool</c>, e pelo mesmo motivo: o binário é nativo e
    /// não versionado, então ele pode não estar lá — e "não está" é um estado
    /// válido que precisa virar mensagem, não exceção na hora de abrir a janela.
    /// </remarks>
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
