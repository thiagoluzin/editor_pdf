namespace PDFStudio.Core.Editing;

/// <summary>Resultado do preparo de uma copia editavel.</summary>
/// <param name="Preparada">A copia existe, esta no disco e <b>foi reconferida</b> gravavel.</param>
/// <param name="Caminho">Onde a copia ficou. Vazio quando nao foi preparada.</param>
/// <param name="Motivo">Por que nao foi preparada, em texto legivel. Nulo em sucesso.</param>
public sealed record ResultadoCopiaEditavel(bool Preparada, string Caminho, string? Motivo)
{
    /// <summary>A copia esta pronta em <paramref name="caminho"/>.</summary>
    public static ResultadoCopiaEditavel Ok(string caminho) => new(true, caminho, null);

    /// <summary>Nao foi possivel preparar, e <paramref name="motivo"/> diz por que.</summary>
    public static ResultadoCopiaEditavel Falha(string motivo) =>
        new(false, string.Empty, motivo);
}

/// <summary>
/// Prepara uma copia do PDF que o gravador incremental <b>aceita</b>, usando o
/// qpdf embarcado.
/// </summary>
public interface IEditableCopyPreparer
{
    /// <summary>O que o gravador faria com este arquivo.</summary>
    SuporteDeGravacao Avaliar(string pdfPath);

    /// <summary>
    /// Produz a copia gravavel. <b>Nunca</b> altera o original: a copia e um
    /// arquivo novo, ao lado do original ou no temporario da sessao.
    /// </summary>
    ResultadoCopiaEditavel Preparar(string pdfPath);
}

/// <summary>
/// O caminho do meio entre "recusar no Salvar" e "reescrever o arquivo do
/// usuario": uma copia nova, preparada com o qpdf que o aplicativo ja embarca.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que existe (achado no laudo real do usuario, 2026-09-21).</b> O PDF
/// abria, deixava editar e inserir texto, e a recusa do gravador so aparecia no
/// primeiro <c>Ctrl+S</c> — depois do trabalho feito. O marcador
/// (<c>/ObjStm</c>) estava no arquivo desde o primeiro byte: a informacao
/// existia na abertura e nao chegava a tela. A correcao de fundo nao e a
/// mensagem, e sim <b>medir cedo e oferecer a saida</b>.
/// </para>
/// <para>
/// <b>A copia e conferida, nao presumida.</b> Depois do qpdf, o resultado passa
/// pela mesma <see cref="SuporteDeGravacao.AvaliarArquivo"/> que decide gravar.
/// "O qpdf saiu com zero" nao prova que o arquivo ficou gravavel — e uma copia
/// que ainda nao grava seria pior que nenhuma, porque o usuario ja teria
/// editado nela.
/// </para>
/// <para>
/// <b>Nunca sobrescreve.</b> O nome ao lado do original ganha sufixo numerado
/// quando ja existe; a pasta do usuario nao e limpa nem reaproveitada em
/// silencio. Sem permissao de escrita na pasta (PDF em <c>Program Files</c>, por
/// exemplo), a segunda tentativa vai para o temporario da sessao — o mesmo
/// lugar que o desprotegido da S25 usa.
/// </para>
/// </remarks>
public sealed class EditableCopyPreparer : IEditableCopyPreparer
{
    /// <summary>
    /// Teto de copias na mesma pasta antes de desistir do diretorio do usuario.
    /// </summary>
    /// <remarks>
    /// Existe para o laco terminar: sem teto, uma pasta com o nome sempre tomado
    /// faria a busca de nome livre girar para sempre. Cinquenta copias de um
    /// mesmo arquivo na mesma pasta ja dizem que insistir ali nao e o caminho.
    /// </remarks>
    private const int MaximoDeCopias = 50;

    public static string SugerirCaminhoDeGravacao(string path)
    {
        if (!EhCopiaTemporaria(path)) return path;
        var name = Path.GetFileNameWithoutExtension(path);
        int suffix = name.LastIndexOf('-');
        if (suffix > 0 && Guid.TryParseExact(name[(suffix + 1)..], "N", out _)) name = name[..suffix];
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), name + "-editavel.pdf");
    }

    private readonly IEditableCopyTool _qpdf;

    /// <param name="qpdf">O qpdf injetado (nos testes, falso ou o da arvore).</param>
    public EditableCopyPreparer(IEditableCopyTool qpdf)
    {
        ArgumentNullException.ThrowIfNull(qpdf);
        _qpdf = qpdf;
    }

    /// <inheritdoc/>
    public SuporteDeGravacao Avaliar(string pdfPath) => SuporteDeGravacao.AvaliarArquivo(pdfPath);

    /// <inheritdoc/>
    public ResultadoCopiaEditavel Preparar(string pdfPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);

        if (!File.Exists(pdfPath))
        {
            return ResultadoCopiaEditavel.Falha($"arquivo nao encontrado: {pdfPath}");
        }

        if (!_qpdf.IsAvailable)
        {
            return ResultadoCopiaEditavel.Falha(
                "o qpdf que acompanha o aplicativo nao foi encontrado " +
                "(native/qpdf/qpdf.exe — rode tools/fetch-native.ps1).");
        }

        try
        {
            var destino = SugerirDestino(pdfPath);
            try { return PrepararEm(pdfPath, destino); }
            catch (Exception ex) when (!EhCopiaTemporaria(destino) && ex is (IOException or UnauthorizedAccessException))
            {
                return PrepararEm(pdfPath, CaminhoTemporario(pdfPath));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ResultadoCopiaEditavel.Falha(ex.Message);
        }
    }

    private ResultadoCopiaEditavel PrepararEm(string origem, string destino)
    {
        var pasta = Path.GetDirectoryName(destino)!;
        var etapa = Path.Combine(pasta, $".pdfstudio-{Guid.NewGuid():N}.tmp");
        try
        {
            var resultado = _qpdf.DisableObjectStreams(origem, etapa);
            if (!resultado.Success) throw new IOException($"O qpdf não conseguiu preparar a cópia ({PrimeiraLinha(resultado.StandardError)}).");
            var suporte = SuporteDeGravacao.AvaliarArquivo(etapa);
            if (!suporte.PodeGravar)
                return ResultadoCopiaEditavel.Falha($"A cópia preparada ainda não é gravável ({suporte.Rotulo}).");
            for (int tentativa = 0; tentativa <= MaximoDeCopias; tentativa++)
            {
                try
                {
                    File.Move(etapa, destino, overwrite: false);
                    return ResultadoCopiaEditavel.Ok(destino);
                }
                catch (IOException) when (File.Exists(destino) || Directory.Exists(destino))
                {
                    destino = EhCopiaTemporaria(destino) ? CaminhoTemporario(origem) : SugerirDestino(origem);
                    if (!string.Equals(Path.GetDirectoryName(destino), pasta, StringComparison.OrdinalIgnoreCase)) break;
                }
            }
            throw new IOException("Não foi possível reservar um nome para a cópia editável.");
        }
        finally { Apagar(etapa); }
    }

    /// <summary>
    /// Onde a copia nasce: ao lado do original, com <c>-editavel</c> no nome e
    /// sufixo numerado quando o nome ja existe.
    /// </summary>
    /// <param name="pdfPath">O PDF de origem.</param>
    /// <param name="ocupado">
    /// Como saber se um caminho ja existe. Injetavel para o teste medir a regra
    /// de nomes sem criar arquivo nenhum no disco.
    /// </param>
    /// <remarks>
    /// <b>Ao lado do original, e nao no temporario, por causa do <c>Ctrl+S</c>.</b>
    /// Quem edita a copia salva nela; um arquivo no temporario do sistema
    /// desaparece sem o usuario escolher isso. O temporario fica como
    /// <b>segunda</b> tentativa, quando a pasta do original nao aceita escrita.
    /// </remarks>
    public static string SugerirDestino(string pdfPath, Func<string, bool>? ocupado = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        ocupado ??= path => File.Exists(path) || Directory.Exists(path);

        var pasta = Path.GetDirectoryName(Path.GetFullPath(pdfPath));
        if (string.IsNullOrEmpty(pasta))
        {
            return CaminhoTemporario(pdfPath);
        }

        var nome = Path.GetFileNameWithoutExtension(pdfPath);
        for (var n = 1; n <= MaximoDeCopias; n++)
        {
            var candidato = Path.Combine(pasta, n == 1
                ? $"{nome}-editavel.pdf"
                : FormattableString.Invariant($"{nome}-editavel-{n}.pdf"));

            if (!ocupado(candidato))
            {
                return candidato;
            }
        }

        return CaminhoTemporario(pdfPath);
    }

    /// <summary>
    /// Onde vai a copia quando a pasta do original nao aceita escrita: numa pasta
    /// do proprio aplicativo dentro do temporario do usuario.
    /// </summary>
    private static string PastaTemporaria => Path.Combine(Path.GetTempPath(), "PDFStudioLocal", "editavel");

    public static bool EhCopiaTemporaria(string caminho) =>
        string.Equals(Path.GetDirectoryName(Path.GetFullPath(caminho)), PastaTemporaria, StringComparison.OrdinalIgnoreCase);

    private static string CaminhoTemporario(string pdfPath)
    {
        var pasta = PastaTemporaria;
        Directory.CreateDirectory(pasta);

        var nome = Path.GetFileNameWithoutExtension(pdfPath);
        if (nome.Length > 200) nome = nome[..(char.IsHighSurrogate(nome[199]) ? 199 : 200)];
        return Path.Combine(pasta, $"{nome}-{Guid.NewGuid():N}.pdf");
    }

    /// <summary>A primeira linha nao vazia do stderr do qpdf, ou um texto generico.</summary>
    private static string PrimeiraLinha(string standardError)
    {
        foreach (var linha in standardError.Split('\n'))
        {
            var limpa = linha.Trim();
            if (limpa.Length > 0)
            {
                return limpa;
            }
        }

        return "sem mensagem do qpdf";
    }

    /// <summary>Apaga a copia descartada, sem deixar o erro de IO esconder a causa.</summary>
    private static void Apagar(string caminho)
    {
        try
        {
            if (File.Exists(caminho))
            {
                File.Delete(caminho);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nao conseguir apagar nao muda o veredito: o chamador ja sabe que a
            // copia nao serve, e o arquivo fica para o usuario decidir.
        }
    }
}
