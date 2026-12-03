namespace PDFStudio.Security;

/// <summary>Coloca senha e permissões num PDF.</summary>
public interface IPdfProtector
{
    /// <summary>O qpdf (que faz a criptografia) está disponível.</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Escreve em <paramref name="destino"/> uma versão protegida de
    /// <paramref name="origem"/>.
    /// </summary>
    /// <param name="origem">PDF de entrada.</param>
    /// <param name="destino">PDF de saída. Nunca é a própria origem.</param>
    /// <param name="options">Senhas, chave e permissões pedidas.</param>
    /// <param name="cancellationToken">Cancela a execução do qpdf.</param>
    /// <returns>Resultado, com o estado final medido.</returns>
    SecurityOperationResult Protect(
        string origem,
        string destino,
        ProtectionOptions options,
        CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IPdfProtector"/>
/// <remarks>
/// <para>
/// <b>A verificação depois da escrita é a parte essencial.</b> Criptografar é
/// uma operação em que o comando sai com 0 e o resultado pode não ser o pedido.
/// Medido nesta sessão: um PDF gerado com senha de abertura e senha de
/// permissão vazia (o <c>--allow-insecure</c> do qpdf) <b>abre sem pedir senha
/// nenhuma</b>, embora o <c>--show-encryption</c> descreva R=6 e AESv3. Quem
/// confiasse no código de saída entregaria ao usuário um arquivo que ele
/// juraria estar protegido. Por isso, depois de escrever, o protetor abre o
/// arquivo gerado <b>sem senha</b> e exige que ele recuse.
/// </para>
/// <para>
/// <b>Escrita atômica.</b> O qpdf grava num temporário ao lado do destino e só
/// depois de verificado o arquivo é movido para o lugar final (armadilha 16 da
/// S16, reusada em S24 e S26). Se a verificação falhar, o temporário é apagado:
/// nunca fica no disco um arquivo "meio protegido".
/// </para>
/// </remarks>
public sealed class PdfProtector : IPdfProtector
{
    private readonly QpdfSecurityRunner _runner;
    private readonly IProtectionInspector _inspector;
    private readonly ISecurityAudit? _audit;

    /// <param name="executablePath">
    /// Caminho do qpdf. Nulo (o padrão): procura em <c>PDFSTUDIO_QPDF</c> e
    /// depois em <c>native/qpdf/</c>. Passe um caminho inexistente para exercitar
    /// o "qpdf ausente".
    /// </param>
    /// <param name="timeout">Teto de execução.</param>
    /// <param name="audit">Log de segurança (opcional).</param>
    /// <param name="inspector">Inspetor usado na verificação final.</param>
    public PdfProtector(
        string? executablePath = null,
        TimeSpan? timeout = null,
        ISecurityAudit? audit = null,
        IProtectionInspector? inspector = null)
    {
        var caminho = executablePath ?? QpdfSecurityRunner.ResolveExecutable();
        _runner = new QpdfSecurityRunner(caminho, timeout);
        _audit = audit;
        _inspector = inspector
            ?? new PdfProtectionInspector(executablePath, timeout, audit);
    }

    /// <inheritdoc />
    public bool IsAvailable => _runner.IsAvailable;

    /// <inheritdoc />
    public SecurityOperationResult Protect(
        string origem,
        string destino,
        ProtectionOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(origem);
        ArgumentException.ThrowIfNullOrWhiteSpace(destino);
        ArgumentNullException.ThrowIfNull(options);

        ProtectionPlan plano;
        try
        {
            plano = ProtectionPlanner.Planejar(options);
        }
        catch (ArgumentException ex)
        {
            // Pedido impossível (sem senha, 40 bits): mensagem em vez de
            // exceção na tela — é a tarefa 1, "erro claro, sem travar".
            _audit?.Registrar(new SecurityEvent("proteger", origem, false, ex.Message));
            return SecurityOperationResult.Falha(destino, ex.Message);
        }

        if (!File.Exists(origem))
        {
            var falha = SecurityOperationResult.Falha(destino, "Arquivo de origem não encontrado.");
            _audit?.Registrar(new SecurityEvent("proteger", origem, false, falha.Mensagem));
            return falha;
        }

        if (string.Equals(
                Path.GetFullPath(origem), Path.GetFullPath(destino),
                StringComparison.OrdinalIgnoreCase))
        {
            var falha = SecurityOperationResult.Falha(
                destino, "Proteger sobrescreveria o original: escolha outro destino.");
            _audit?.Registrar(new SecurityEvent("proteger", origem, false, falha.Mensagem));
            return falha;
        }

        var temporario = QpdfSecurityRunner.TemporaryOutput(destino);
        if (options.SomenteAnexos)
        {
            try
            {
                AttachmentOnlyEncryption.Encrypt(
                    origem,
                    temporario,
                    plano.SenhaUsuario,
                    plano.SenhaProprietario,
                    plano.Permissoes,
                    _runner,
                    cancellationToken);

                var effStatus = _inspector.Inspect(temporario);
                if (!effStatus.IsEncrypted || !effStatus.SomenteAnexosCriptografados || effStatus.ExigeSenhaParaAbrir)
                {
                    return SecurityOperationResult.Falha(
                        destino,
                        "Falha ao confirmar a criptografia exclusiva de arquivos anexados (/EFF).");
                }

                File.Move(temporario, destino, overwrite: true);
                return new SecurityOperationResult(
                    Sucesso: true,
                    Arquivo: destino,
                    Mensagem: "Arquivo protegido apenas nos anexos (/EFF): páginas abrem sem senha.",
                    Avisos: plano.Avisos,
                    EstadoFinal: effStatus);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _audit?.Registrar(new SecurityEvent("proteger-anexos", origem, false, ex.Message));
                return SecurityOperationResult.Falha(destino, Limpar(ex.Message));
            }
            finally
            {
                Apagar(temporario);
            }
        }

        var arguments = new List<string>(10) { "--encrypt" };
        arguments.AddRange(plano.Argumentos());
        arguments.Add("--");
        arguments.Add(QpdfSecurityRunner.Normalize(origem));
        arguments.Add(QpdfSecurityRunner.Normalize(temporario));

        try
        {
            var resultado = _runner.Run(arguments, cancellationToken);
            _audit?.Registrar(new SecurityEvent(
                "proteger", origem, resultado.Success, resultado.CommandLine));

            if (resultado.ExitCode != 0 || !File.Exists(temporario))
            {
                return SecurityOperationResult.Falha(
                    destino,
                    $"O qpdf não conseguiu proteger o arquivo: {Limpar(resultado.StandardError)}");
            }

            // A verificação que fecha a definição de pronto "PDF não abre sem
            // senha em outro leitor": abrimos sem senha e exigimos recusa.
            var estado = _inspector.Inspect(temporario);
            if (plano.ExigeSenhaParaAbrir && !estado.ExigeSenhaParaAbrir)
            {
                return SecurityOperationResult.Falha(
                    destino,
                    "O arquivo gerado abre sem pedir senha — ele não está " +
                    "protegido de verdade, e este editor não entrega proteção " +
                    "que só parece proteção.");
            }

            File.Move(temporario, destino, overwrite: true);

            return new SecurityOperationResult(
                Sucesso: true,
                Arquivo: destino,
                Mensagem: plano.ExigeSenhaParaAbrir
                    ? "Arquivo protegido: exige senha para abrir."
                    : "Arquivo protegido: abre livre, com as permissões escolhidas.",
                Avisos: plano.Avisos,
                EstadoFinal: estado);
        }
        finally
        {
            Apagar(temporario);
        }
    }

    private static void Apagar(string caminho)
    {
        try
        {
            if (File.Exists(caminho))
            {
                File.Delete(caminho);
            }
        }
        catch (IOException)
        {
            // Falhou a escrita: deixar o temporário é melhor que derrubar a
            // operação inteira por causa da limpeza.
        }
    }

    /// <summary>
    /// Erro do qpdf limitado e de uma linha. A saída de erro nunca carrega a
    /// senha (ela não volta do processo), mas passa pelo redator de qualquer
    /// forma: redigir custa nada e a regra é "nunca confiar, sempre redigir".
    /// </summary>
    /// <param name="texto">Saída de erro.</param>
    /// <returns>Texto curto, redigido.</returns>
    private static string Limpar(string? texto)
    {
        var limpo = SecretRedactor.Redigir(texto).ReplaceLineEndings(" ").Trim();
        return limpo.Length <= 300 ? limpo : limpo[..300] + "...";
    }
}
