using System.Diagnostics;
using Microsoft.Win32;
using PDFStudio.Core.Merge;

namespace PDFStudio.Office;

/// <summary>
/// Converte DOCX/XLSX/PPTX em PDF pelo <b>LibreOffice headless</b>, em
/// subprocesso.
/// </summary>
/// <remarks>
/// <para>
/// <b>S16a.</b> Nao existe uma linha de conversao de Office escrita a mao neste
/// repositorio, e e de proposito: escrever um leitor de OOXML com fidelidade
/// suficiente e outro produto. O LibreOffice e MPL-2.0 e roda <b>fora</b> do
/// processo, como o qpdf — o mesmo desenho de "ferramenta externa atras de uma
/// porta" que o <c>QpdfTool</c> ja usa.
/// </para>
/// <para>
/// <b>O filtro e escolhido pelo tipo do documento, nao por nos.</b> Medido no
/// LibreOffice 26.8: <c>--convert-to pdf</c> sobre um <c>.docx</c> sai pelo
/// <c>writer_pdf_Export</c>, sobre um <c>.xlsx</c> pelo <c>calc_pdf_Export</c> e
/// sobre um <c>.pptx</c> pelo <c>impress_pdf_Export</c>. Nao ha filtro a
/// escolher — o que significa que a unica coisa que podemos errar e a
/// <i>invocacao</i>, e e ela que os testes medem.
/// </para>
/// <para>
/// <b>Perfil privado por conversao</b> (<c>-env:UserInstallation</c>). Sem ele,
/// uma instancia do LibreOffice aberta na area de trabalho faz a conversao
/// headless falhar ou pendurar, porque as duas disputam o mesmo perfil. Medido:
/// o perfil privado custa <b>450 KB e 54 arquivos</b> e <b>nenhum tempo
/// extra</b> (5,9–11,4 s contra 6,7–8,9 s do compartilhado), entao a isolacao
/// sai de graca.
/// </para>
/// <para>
/// <b>O timeout e largo de proposito.</b> Medido: a <b>primeira</b> execucao do
/// LibreOffice na vida da maquina levou <b>66 s</b> (inicializacao de sistema) e
/// o regime permanente e de <b>7–8 s</b>. Um teto de 30 s — o numero que se
/// escolheria de cabeca — falharia a primeira conversao do usuario e passaria em
/// todo teste seguinte, porque o perfil ja existiria. O padrao aqui e o mesmo do
/// <c>QpdfTool</c>: 5 minutos, injetavel no teste.
/// </para>
/// </remarks>
public sealed class LibreOfficeConverter : IExternalConverter
{
    /// <summary>Nome do executavel que <b>converte</b> (o launcher e o .exe).</summary>
    private const string BinaryName = "soffice.bin";

    /// <summary>Nome do launcher, que e o que se encontra na pasta e no PATH.</summary>
    private const string LauncherName = "soffice.exe";

    /// <summary>
    /// Variavel de ambiente que forca o caminho do executavel. Existe para o
    /// teste apontar para um falso e para uma instalacao portatil.
    /// </summary>
    public const string PathEnvironmentVariable = "PDFSTUDIO_SOFFICE_PATH";

    private readonly string? _executablePath;
    private readonly TimeSpan _timeout;
    private readonly Lazy<string?> _version;

    public LibreOfficeConverter()
        : this(ResolveExecutable(), TimeSpan.FromMinutes(5))
    {
    }

    /// <param name="executablePath">
    /// Caminho do <c>soffice.exe</c>. <c>null</c> = nao instalado (o teste usa
    /// isso para exercitar a degradacao).
    /// </param>
    /// <param name="timeout">Teto de execucao; estourado, a arvore e morta.</param>
    public LibreOfficeConverter(string? executablePath, TimeSpan timeout)
    {
        _executablePath = executablePath;
        _timeout = timeout;
        _version = new Lazy<string?>(ReadVersion, isThreadSafe: true);
    }

    /// <inheritdoc />
    /// <remarks>
    /// <b>Nao abre processo.</b> Verificar disponibilidade acontece no caminho
    /// quente do merge, uma vez por item: abrir o <c>soffice</c> so para
    /// responder "sim" custaria ~1 s por pergunta.
    /// </remarks>
    public bool IsAvailable => _executablePath is not null && File.Exists(_executablePath);

    /// <inheritdoc />
    public string? ExecutablePath => _executablePath;

    /// <inheritdoc />
    public string? Version => IsAvailable ? _version.Value : null;

    /// <inheritdoc />
    public IReadOnlySet<string> SupportedExtensions => MergeItem.OfficeExtensions;

    /// <inheritdoc />
    public ExternalConversionResult ConvertToPdf(
        string sourcePath,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        if (!IsAvailable)
        {
            throw new ExternalConverterUnavailableException(
                "O componente local de conversão do Office não foi encontrado. Repare a instalação do PDF Studio para converter este arquivo.");
        }

        var extension = Path.GetExtension(sourcePath);
        if (!SupportedExtensions.Contains(extension))
        {
            return ExternalConversionResult.Fail(
                $"o formato {extension} nao foi validado neste conversor " +
                $"(so {string.Join(", ", SupportedExtensions.OrderBy(e => e, StringComparer.Ordinal))})");
        }

        if (!File.Exists(sourcePath))
        {
            return ExternalConversionResult.Fail("arquivo nao encontrado");
        }

        cancellationToken.ThrowIfCancellationRequested();

        // Rascunho proprio: o LibreOffice nomeia a saida a partir da entrada, e
        // um diretorio limpo torna "o arquivo existe" prova inequivoca de
        // sucesso (nao ha como confundir com sobra de execucao anterior).
        var scratch = ScratchPath();
        var profile = Path.Combine(scratch, "p");
        var saida = Path.Combine(scratch, "out");

        try
        {
            Directory.CreateDirectory(profile);
            Directory.CreateDirectory(saida);

            var input = extension.ToLowerInvariant() is ".html" or ".htm" or ".md" or ".markdown"
                ? LocalHtmlDocument.Prepare(sourcePath, scratch, cancellationToken) : sourcePath;
            var result = Run(input, saida, profile, cancellationToken);

            var produzido = Path.Combine(
                saida, Path.GetFileNameWithoutExtension(sourcePath) + ".pdf");

            if (!File.Exists(produzido))
            {
                // Exit 0 nao e prova de nada — a licao da armadilha 25 da S16,
                // aplicada aqui ao contrario: aqui quem mente e o silencio, nao
                // o codigo de saida. O LibreOffice sai 0 e nao escreve nada
                // quando o filtro nao existe para aquele tipo.
                var detalhe = result.StandardError.Trim();
                return ExternalConversionResult.Fail(
                    string.IsNullOrEmpty(detalhe)
                        ? $"o LibreOffice terminou com codigo {result.ExitCode} sem gerar o PDF"
                        : $"o LibreOffice terminou com codigo {result.ExitCode} sem gerar o PDF: " +
                          PrimeiraLinhaUtil(detalhe),
                    result.StandardOutput,
                    result.StandardError);
            }

            // O destino e de quem chamou: move so depois de conferir que o PDF
            // existe. Mesmo volume ou nao, o File.Move resolve.
            File.Move(produzido, outputPath, overwrite: true);

            return ExternalConversionResult.Ok(outputPath, result.StandardOutput, result.StandardError);
        }
        catch (IOException ex)
        {
            return ExternalConversionResult.Fail($"falha ao gravar o PDF convertido ({ex.Message})");
        }
        finally
        {
            DeleteQuietly(scratch);
        }
    }

    private static string ScratchPath()
    {
        var name = "lo-" + Guid.NewGuid().ToString("N");
        var path = Path.Combine(Path.GetTempPath(), name);
        // Bundled help extensions create paths up to 170 characters below the profile.
        // A long profile on Windows can make the process return 0 without creating a PDF.
        if (OperatingSystem.IsWindows() && Path.Combine(path, "p").Length + 170 >= 260)
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (local.Length > 0)
            {
                var alternate = Path.Combine(local, "Temp", name);
                if (alternate.Length < path.Length) path = alternate;
            }
        }
        return path;
    }

    /// <summary>Abre o processo, espera com teto e devolve o que ele disse.</summary>
    private ConversionOutput Run(
        string sourcePath,
        string outputDirectory,
        string profileDirectory,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = _executablePath!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        var scratch = Path.GetDirectoryName(profileDirectory)!;
        startInfo.Environment["TEMP"] = scratch;
        startInfo.Environment["TMP"] = scratch;

        // Argumentos um a um, nunca concatenados (regra da casa, herdada do
        // QpdfTool): um caminho do usuario com espaco ou aspas passa inteiro,
        // porque nao ha shell interpretando.
        foreach (var argument in BuildArguments(sourcePath, outputDirectory, profileDirectory))
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Nao foi possivel iniciar o LibreOffice.");

        // O WaitForExit e bloqueante: o token precisa matar de fora, senao
        // "cancelar" esperaria a conversao inteira terminar.
        using var registration = cancellationToken.Register(() => KillQuietly(process));

        // Ler antes do WaitForExit: o buffer do pipe enche e o processo travaria.
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();

        if (!process.WaitForExit((int)_timeout.TotalMilliseconds))
        {
            KillQuietly(process);
            throw new TimeoutException(
                $"o LibreOffice excedeu {_timeout.TotalSeconds:0}s e foi encerrado " +
                "(a arvore de processos inteira).");
        }

        cancellationToken.ThrowIfCancellationRequested();

        return new ConversionOutput(
            process.ExitCode,
            output.GetAwaiter().GetResult(),
            error.GetAwaiter().GetResult());
    }

    /// <summary>
    /// Monta a linha de comando do LibreOffice headless.
    /// </summary>
    /// <remarks>
    /// <c>--headless</c> e o que dispensa a janela; <c>--norestore</c> impede
    /// que uma sessao anterior interrompida tente ser recuperada no meio de uma
    /// conversao; <c>--nolockcheck</c> evita a recusa por arquivo de trava de
    /// outra instancia. O <c>-env:UserInstallation</c> tem de vir <b>antes</b>
    /// das demais opcoes, como o proprio LibreOffice documenta.
    /// </remarks>
    internal static IReadOnlyList<string> BuildArguments(
        string sourcePath, string outputDirectory, string profileDirectory)
    {
        return
        [
            "-env:UserInstallation=" + new Uri(profileDirectory).AbsoluteUri,
            "--headless",
            "--norestore",
            "--nolockcheck",
            "--nodefault",
            "--convert-to",
            "pdf",
            "--outdir",
            outputDirectory,
            sourcePath,
        ];
    }

    /// <summary>
    /// Descobre o <c>soffice.exe</c> sem abrir processo.
    /// </summary>
    /// <remarks>
    /// Ordem: variável de ambiente, componente incluído na instalação ou na solução, registro
    /// (<c>HKLM\SOFTWARE\LibreOffice\UNO\InstallPath</c>, que o instalador
    /// escreve e que sobrevive a instalacao em pasta nao padrao) → as duas
    /// pastas de programa → PATH. O registro entra <b>antes</b> das pastas
    /// porque e a unica fonte que continua certa quando o usuario instala em
    /// outro lugar.
    /// </remarks>
    internal static string? ResolveExecutable()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable(PathEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment) && File.Exists(fromEnvironment))
        {
            return fromEnvironment;
        }

        string relative = Path.Combine("native", "libreoffice", "program", LauncherName);
        var bundled = Path.Combine(AppContext.BaseDirectory, relative);
        if (File.Exists(bundled)) return bundled;

        // Development builds share the distribution under the solution root.
        // Anchor discovery at the running project, independent of the opened PDF's path.
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            // Both the default SDK layout and --artifacts-path have a bin directory.
            if (!dir.Name.Equals("bin", StringComparison.OrdinalIgnoreCase)) continue;
            for (var root = dir.Parent; root != null; root = root.Parent)
            {
                if (!File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx")) ||
                    !File.Exists(Path.Combine(root.FullName, "src", "PDFStudio.Office", "PDFStudio.Office.csproj"))) continue;
                var executable = Path.Combine(root.FullName, relative);
                if (File.Exists(executable)) return executable;
                break;
            }
            break;
        }

        var fromRegistry = ResolveFromRegistry();
        if (fromRegistry is not null)
        {
            return fromRegistry;
        }

        foreach (var programFiles in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                 })
        {
            if (string.IsNullOrEmpty(programFiles))
            {
                continue;
            }

            var candidate = Path.Combine(programFiles, "LibreOffice", "program", LauncherName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return ResolveFromPath();
    }

    private static string? ResolveFromRegistry()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\LibreOffice\UNO\InstallPath");
            if (key?.GetValue(null) is string installPath && installPath.Length > 0)
            {
                var candidate = Path.Combine(installPath, LauncherName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // Sem permissao de ler o registro: as pastas de programa e o PATH
            // ainda podem achar a instalacao. Nao e motivo para falhar.
        }

        return null;
    }

    private static string? ResolveFromPath()
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(directory.Trim(), LauncherName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (ArgumentException)
            {
                // Entrada de PATH invalida (caractere proibido): ignora e segue.
            }
        }

        return null;
    }

    /// <summary>
    /// Le a versao do produto. <b>Custa um processo</b> (~1 s medido), por isso
    /// e <see cref="Lazy{T}"/> e so acontece se alguem perguntar.
    /// </summary>
    /// <remarks>
    /// <b>Quem responde e o <c>soffice.bin</c>, nao o <c>soffice.exe</c>.</b>
    /// Medido: <c>soffice.exe --version</c> nao escreve <i>nada</i> — e o
    /// launcher de subsistema grafico, sem console — enquanto
    /// <c>soffice.bin --version</c> devolve
    /// <c>"LibreOffice 26.8.0.3 bce0998..."</c>. Uma implementacao que
    /// perguntasse ao <c>.exe</c> relataria "versao desconhecida" em silencio,
    /// que e o pior dos dois mundos.
    /// </remarks>
    private string? ReadVersion()
    {
        if (_executablePath is null)
        {
            return null;
        }

        var binary = Path.Combine(
            Path.GetDirectoryName(_executablePath) ?? string.Empty, BinaryName);

        if (!File.Exists(binary))
        {
            return null;
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = binary,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                ArgumentList = { "--version" },
            });

            if (process is null)
            {
                return null;
            }

            var text = process.StandardOutput.ReadToEnd();
            process.WaitForExit(10_000);

            // "LibreOffice 26.8.0.3 bce0998..." -> "26.8.0.3"
            var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 2 ? parts[1] : (text.Trim().Length > 0 ? text.Trim() : null);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Primeira linha do stderr que <b>nao</b> seja o ruido conhecido.
    /// </summary>
    /// <remarks>
    /// No Windows o LibreOffice escreve sempre
    /// <c>"Could not find platform independent libraries &lt;prefix&gt;"</c> no
    /// stderr — e ruido do Python embutido, medido em <b>todas</b> as execucoes,
    /// inclusive nas que dao certo. Repassar isso como "o erro" mandaria o
    /// usuario cacar um problema que nao existe.
    /// </remarks>
    internal static string PrimeiraLinhaUtil(string stderr)
    {
        foreach (var line in stderr.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            if (trimmed.StartsWith("Could not find platform independent libraries", StringComparison.Ordinal))
            {
                continue;
            }

            return trimmed;
        }

        return string.Empty;
    }

    private static void KillQuietly(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            // Terminou entre a decisao e o Kill, ou ja foi liberado.
        }
    }

    private static void DeleteQuietly(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Rascunho preso por antivirus nao pode derrubar a conversao.
        }
    }

    private sealed record ConversionOutput(int ExitCode, string StandardOutput, string StandardError);
}
