using System.Diagnostics;

namespace PDFStudio.Security;

/// <summary>Saída de uma chamada ao qpdf feita pela S25.</summary>
/// <param name="ExitCode">Zero quando terminou sem erro.</param>
/// <param name="StandardOutput">O que o qpdf escreveu na saída padrão.</param>
/// <param name="StandardError">Avisos e erros.</param>
/// <param name="CommandLine">
/// Linha reconstruída <b>já redigida</b> — serve para log, nunca para executar.
/// </param>
internal sealed record QpdfSecurityResult(
    int ExitCode,
    string StandardOutput,
    string StandardError,
    string CommandLine)
{
    /// <summary>O qpdf terminou bem.</summary>
    public bool Success => ExitCode == 0;
}

/// <summary>
/// Subprocesso do qpdf compartilhado por inspeção, proteção e remoção.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que não reusar o <c>IQpdfTool</c> (S13).</b> A interface dele expõe
/// <c>PageCount</c>, <c>ExtractPages</c>, <c>SplitPages</c> e <c>Merge</c> —
/// nenhuma execução genérica, e a S25 precisa de <c>--show-encryption</c>,
/// <c>--encrypt</c> e <c>--decrypt</c>. Abrir a interface mexeria no contrato
/// de outra sessão; repetir quarenta linhas dentro do próprio território é o
/// mesmo caminho já tomado pelo <c>PdfCompactor</c> na S24.
/// </para>
/// <para>
/// As convenções são as do <c>QpdfTool</c>, porque foram conquistadas na
/// prática: argumentos em <see cref="ProcessStartInfo.ArgumentList"/> (nunca uma
/// linha de shell — um nome de arquivo com espaço viraria duas flags), leitura
/// de stdout/stderr <b>antes</b> do <c>WaitForExit</c> (o buffer do pipe enche e
/// o processo travaria esperando consumidor) e timeout com kill da árvore.
/// </para>
/// <para>
/// <b>Senha nunca sai daqui.</b> O vetor de argumentos vai inteiro para o
/// processo; a única cópia que vira texto passa por
/// <see cref="SecretRedactor.Descrever"/>.
/// </para>
/// </remarks>
internal sealed class QpdfSecurityRunner
{
    /// <summary>Nome do executável procurado em <c>native/qpdf/</c>.</summary>
    internal const string ExecutableName = "qpdf.exe";

    internal static string TemporaryOutput(string destination) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination))!, $".pdfstudio-{Guid.NewGuid():N}.tmp");

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(5);

    private readonly string? _executablePath;
    private readonly TimeSpan _timeout;

    internal QpdfSecurityRunner(string? executablePath, TimeSpan? timeout = null)
    {
        _executablePath = executablePath;
        _timeout = timeout ?? DefaultTimeout;
    }

    /// <summary>O executável existe e pode ser chamado.</summary>
    internal bool IsAvailable => _executablePath is not null && File.Exists(_executablePath);

    /// <summary>
    /// Executa o qpdf com os argumentos dados.
    /// </summary>
    /// <param name="arguments">Argumentos, um a um (sem senha em texto corrido).</param>
    /// <param name="cancellationToken">Cancela matando a árvore de processos.</param>
    /// <returns>Saída, erro e linha redigida.</returns>
    /// <exception cref="InvalidOperationException">O qpdf não foi encontrado.</exception>
    internal QpdfSecurityResult Run(
        IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
    {
        if (!IsAvailable)
        {
            throw new InvalidOperationException(
                "qpdf não encontrado (native/qpdf/qpdf.exe ou PDFSTUDIO_QPDF). " +
                "Sem ele não há como proteger ou desproteger: rode " +
                "tools/fetch-native.ps1 para instalar.");
        }

        cancellationToken.ThrowIfCancellationRequested();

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

        using var registration = cancellationToken.Register(() =>
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // Terminou entre o cancelamento e o Kill.
            }
        });

        // Antes do WaitForExit: se o buffer encher, o qpdf espera e nós
        // esperamos ele. Deadlock clássico de pipe.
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

        cancellationToken.ThrowIfCancellationRequested();

        return new QpdfSecurityResult(
            process.ExitCode,
            output.GetAwaiter().GetResult(),
            error.GetAwaiter().GetResult(),
            SecretRedactor.Descrever(ExecutableName, arguments));
    }

    /// <summary>
    /// Caminho absoluto com barras nativas. O qpdf é um binário do Windows: não
    /// entende o <c>/tmp/x.pdf</c> de um shell POSIX (medido na S14).
    /// </summary>
    /// <param name="path">Caminho a normalizar.</param>
    /// <returns>Caminho absoluto com separador nativo.</returns>
    internal static string Normalize(string path) =>
        Path.GetFullPath(path.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>
    /// Procura o qpdf em <c>PDFSTUDIO_QPDF</c> ou subindo até
    /// <c>native/qpdf/</c> a partir do diretório base.
    /// </summary>
    /// <returns>Caminho do executável, ou nulo quando não está instalado.</returns>
    /// <remarks>
    /// "Não está instalado" é estado válido, não exceção de inicialização: a
    /// ausência tem de virar mensagem legível na hora de usar, e não derrubar a
    /// janela ao abrir o programa.
    /// </remarks>
    internal static string? ResolveExecutable()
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
