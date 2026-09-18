namespace PDFStudio.Security;

/// <summary>Lê o estado de proteção de um PDF do próprio arquivo.</summary>
public interface IProtectionInspector
{
    /// <summary>O qpdf (de onde vem a leitura) está disponível.</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Inspeciona o arquivo. Funciona <b>sem</b> senha — e é assim que se
    /// descobre se o arquivo exige uma.
    /// </summary>
    /// <param name="pdfPath">Caminho do PDF.</param>
    /// <param name="senha">
    /// Senha conhecida, se houver. Nula ou vazia: inspeção anônima, que ainda
    /// assim distingue "protegido" de "não protegido" e "pede senha" de "abre
    /// livre".
    /// </param>
    /// <returns>O estado lido.</returns>
    ProtectionStatus Inspect(string pdfPath, string? senha = null);
}

/// <inheritdoc cref="IProtectionInspector"/>
/// <remarks>
/// <b>Não existe "burlar" aqui.</b> Este inspetor nunca tenta adivinhar senha,
/// nunca ignora <c>/Encrypt</c> e nunca devolve conteúdo de arquivo protegido:
/// a única coisa que ele extrai de um PDF sem a senha é o fato de ele estar
/// protegido. Isso fecha a tarefa 5 da S25 — sem senha, o arquivo simplesmente
/// não é lido, e o motivo volta em <see cref="ProtectionStatus.Mensagem"/>.
/// </remarks>
public sealed class PdfProtectionInspector : IProtectionInspector
{
    private readonly QpdfSecurityRunner _runner;
    private readonly ISecurityAudit? _audit;

    /// <param name="executablePath">
    /// Caminho do qpdf. Nulo (o padrão): procura em <c>PDFSTUDIO_QPDF</c> e
    /// depois em <c>native/qpdf/</c>.
    /// </param>
    /// <param name="timeout">Teto de execução.</param>
    /// <param name="audit">Log de segurança (opcional).</param>
    public PdfProtectionInspector(
        string? executablePath = null, TimeSpan? timeout = null, ISecurityAudit? audit = null)
    {
        _runner = new QpdfSecurityRunner(
            executablePath ?? QpdfSecurityRunner.ResolveExecutable(), timeout);
        _audit = audit;
    }

    /// <inheritdoc />
    public bool IsAvailable => _runner.IsAvailable;

    /// <inheritdoc />
    public ProtectionStatus Inspect(string pdfPath, string? senha = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);

        if (!File.Exists(pdfPath))
        {
            var ausente = new ProtectionStatus(
                Arquivo: pdfPath,
                IsEncrypted: false,
                ExigeSenhaParaAbrir: false,
                SenhaConferiu: false,
                SenhaEhDeProprietario: null,
                Bits: null,
                Revisao: null,
                Metodo: null,
                Permissoes: null,
                Mensagem: "Arquivo não encontrado.");

            _audit?.Registrar(new SecurityEvent("inspecionar", pdfPath, false, "arquivo ausente"));
            return ausente;
        }

        // --warning-exit-0: sem ele, um PDF valido porem com avisos sairia com
        // 3, e 3 nao e erro (o qpdf documenta: 0 ok, 2 erro, 3 aviso). Confundir
        // aviso com erro faria um arquivo legivel ser dado como ilegivel.
        var arguments = new List<string>(4) { "--warning-exit-0" };
        if (!string.IsNullOrEmpty(senha))
        {
            arguments.Add("--password=" + senha);
        }

        arguments.Add("--show-encryption");
        arguments.Add(QpdfSecurityRunner.Normalize(pdfPath));

        var resultado = _runner.Run(arguments);
        var status = ProtectionStatus.Interpretar(pdfPath, resultado.StandardOutput);

        // O qpdf pode sair com erro e ainda assim ter escrito algo em stdout
        // (ele recupera arquivos danificados). Só o código de saída diz que a
        // leitura não valeu — e nesse caso nada do que foi lido é confiável.
        if (!resultado.Success && status.LeituraOk)
        {
            status = status with
            {
                LeituraOk = false,
                Mensagem = $"Não foi possível ler a proteção deste arquivo " +
                           $"(o qpdf saiu com {resultado.ExitCode}).",
            };
        }

        _audit?.Registrar(new SecurityEvent(
            "inspecionar", pdfPath, resultado.Success, resultado.CommandLine));

        return status;
    }
}
