namespace PDFStudio.Security;

/// <summary>Tira a senha de um PDF <b>quando o usuário a conhece</b>.</summary>
public interface IPdfUnprotector
{
    /// <summary>O qpdf está disponível.</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Escreve em <paramref name="destino"/> uma versão sem senha de
    /// <paramref name="origem"/>.
    /// </summary>
    /// <param name="origem">PDF protegido.</param>
    /// <param name="destino">PDF de saída. Nunca é a própria origem.</param>
    /// <param name="senha">A senha do arquivo — obrigatória.</param>
    /// <param name="cancellationToken">Cancela a execução do qpdf.</param>
    /// <returns>Resultado, com o estado final medido.</returns>
    SecurityOperationResult RemoverSenha(
        string origem,
        string destino,
        string senha,
        CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IPdfUnprotector"/>
/// <remarks>
/// <para>
/// <b>Não existe remoção sem senha, e não por limitação técnica.</b> Um PDF
/// cifrado com AES-256 não se abre sem a chave; qualquer ferramenta que
/// "remova senha" sem pedi-la está ou brutando ou explorando uma cifragem fraca
/// de 40 bits. A especificação da S25 proíbe isso explicitamente ("sem burlar
/// proteção alheia"), e o código reflete: sem senha, o método recusa antes de
/// chamar o qpdf.
/// </para>
/// <para>
/// <b>A senha só sai daqui dentro do vetor de argumentos.</b> Não há campo,
/// propriedade ou log que a guarde; ela vive no escopo da chamada e some.
/// </para>
/// <para>
/// O mesmo caminho serve para "abrir PDF com senha" (tarefa 1): a UI chama este
/// método apontando o destino para uma pasta temporária da sessão e abre o
/// resultado. Descriptografar é <b>produzir outro arquivo</b>, nunca reescrever
/// o original — coerente com o conflito resolvido na S15.
/// </para>
/// </remarks>
public sealed class PdfUnprotector : IPdfUnprotector
{
    private readonly QpdfSecurityRunner _runner;
    private readonly IProtectionInspector _inspector;
    private readonly ISecurityAudit? _audit;

    /// <param name="executablePath">
    /// Caminho do qpdf. Nulo (o padrão): procura em <c>PDFSTUDIO_QPDF</c> e
    /// depois em <c>native/qpdf/</c>.
    /// </param>
    /// <param name="timeout">Teto de execução.</param>
    /// <param name="audit">Log de segurança (opcional).</param>
    /// <param name="inspector">Inspetor usado na verificação final.</param>
    public PdfUnprotector(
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
    public SecurityOperationResult RemoverSenha(
        string origem,
        string destino,
        string senha,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(origem);
        ArgumentException.ThrowIfNullOrWhiteSpace(destino);

        if (string.IsNullOrWhiteSpace(senha))
        {
            var semSenha = SecurityOperationResult.Falha(
                destino,
                "Para remover a senha é preciso informá-la. Este editor não " +
                "quebra e não remove proteção de arquivo alheio.");
            _audit?.Registrar(new SecurityEvent("remover-senha", origem, false, semSenha.Mensagem));
            return semSenha;
        }

        if (!File.Exists(origem))
        {
            var falha = SecurityOperationResult.Falha(destino, "Arquivo de origem não encontrado.");
            _audit?.Registrar(new SecurityEvent("remover-senha", origem, false, falha.Mensagem));
            return falha;
        }

        if (string.Equals(
                Path.GetFullPath(origem), Path.GetFullPath(destino),
                StringComparison.OrdinalIgnoreCase))
        {
            var falha = SecurityOperationResult.Falha(
                destino, "Desproteger sobrescreveria o original: escolha outro destino.");
            _audit?.Registrar(new SecurityEvent("remover-senha", origem, false, falha.Mensagem));
            return falha;
        }

        // Antes de tentar: o arquivo é protegido e esta senha abre? Medir aqui
        // transforma "senha errada" em mensagem, e não em um arquivo de saída
        // vazio que o usuário só descobre depois.
        var antes = _inspector.Inspect(origem, senha);

        // Se não deu para ler a proteção, não há como afirmar que o arquivo é
        // protegido — e remover "senha" de algo que talvez nem tenha é pior que
        // não fazer nada. Medido: arquivo danificado saía como "protegido, abre
        // sem senha" e o qpdf era chamado à toa.
        if (!antes.LeituraOk)
        {
            var falha = SecurityOperationResult.Falha(
                destino, $"Não foi possível ler a proteção do arquivo ({antes.Mensagem}).");
            _audit?.Registrar(new SecurityEvent("remover-senha", origem, false, falha.Mensagem));
            return falha;
        }

        if (!antes.IsEncrypted)
        {
            var falha = SecurityOperationResult.Falha(
                destino, "Este arquivo não é protegido: não há senha a remover.");
            _audit?.Registrar(new SecurityEvent("remover-senha", origem, false, falha.Mensagem));
            return falha;
        }

        if (!antes.SenhaConferiu)
        {
            var falha = SecurityOperationResult.Falha(
                destino, "Senha incorreta: o arquivo não foi alterado.");
            _audit?.Registrar(new SecurityEvent("remover-senha", origem, false, "senha incorreta"));
            return falha;
        }

        var temporario = QpdfSecurityRunner.TemporaryOutput(destino);
        try
        {
            if (antes.SomenteAnexosCriptografados)
            {
                try
                {
                    AttachmentOnlyEncryption.Decrypt(origem, temporario, senha, _runner, cancellationToken);
                    _audit?.Registrar(new SecurityEvent("remover-senha-anexos", origem, true, "eff-decrypt"));
                }
                catch (UnauthorizedAccessException ex)
                {
                    _audit?.Registrar(new SecurityEvent("remover-senha-anexos", origem, false, "senha incorreta"));
                    return SecurityOperationResult.Falha(destino, ex.Message);
                }
            }
            else
            {
                var resultado = _runner.Run([
                    "--password=" + senha,
                    "--decrypt",
                    QpdfSecurityRunner.Normalize(origem),
                    QpdfSecurityRunner.Normalize(temporario),
                ], cancellationToken);

                _audit?.Registrar(new SecurityEvent(
                    "remover-senha", origem, resultado.Success, resultado.CommandLine));

                if (resultado.ExitCode != 0 || !File.Exists(temporario))
                {
                    return SecurityOperationResult.Falha(
                        destino, $"O qpdf não conseguiu remover a senha: {Limpar(resultado.StandardError)}");
                }
            }

            var depois = _inspector.Inspect(temporario);
            if (depois.IsEncrypted)
            {
                return SecurityOperationResult.Falha(
                    destino,
                    "O arquivo gerado ainda está protegido — a remoção não " +
                    "aconteceu de fato, então nada foi entregue.");
            }

            File.Move(temporario, destino, overwrite: true);

            return new SecurityOperationResult(
                Sucesso: true,
                Arquivo: destino,
                Mensagem: "Senha removida: o arquivo agora abre livre.",
                Avisos: [],
                EstadoFinal: depois);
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
            // Ver PdfProtector: limpeza não derruba a operação.
        }
    }

    private static string Limpar(string? texto)
    {
        var limpo = SecretRedactor.Redigir(texto).ReplaceLineEndings(" ").Trim();
        return limpo.Length <= 300 ? limpo : limpo[..300] + "...";
    }
}
