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

        var destino = SugerirDestino(pdfPath);
        var resultado = _qpdf.DisableObjectStreams(pdfPath, destino);

        if (!resultado.Success)
        {
            // Segunda tentativa: a pasta do usuario pode ser somente leitura (o
            // caso real e o PDF em Program Files). Vale mais entregar a copia no
            // temporario da sessao, dizendo onde ela ficou, do que desistir.
            destino = CaminhoTemporario(pdfPath);
            resultado = _qpdf.DisableObjectStreams(pdfPath, destino);
        }

        if (!resultado.Success)
        {
            return ResultadoCopiaEditavel.Falha(
                $"o qpdf nao conseguiu preparar a copia ({PrimeiraLinha(resultado.StandardError)}).");
        }

        var suporte = SuporteDeGravacao.AvaliarArquivo(destino);
        if (!suporte.PodeGravar)
        {
            // Copia que ainda nao grava seria pior que nenhuma: o usuario ja
            // teria editado nela. Desiste aqui, apaga o que criou e diz o motivo.
            Apagar(destino);
            return ResultadoCopiaEditavel.Falha(
                $"a copia preparada ainda nao e gravavel ({suporte.Rotulo}).");
        }

        return ResultadoCopiaEditavel.Ok(destino);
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
        ocupado ??= File.Exists;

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
    /// <param name="pdfPath">Caminho do original (so o nome e o hash importam).</param>
    private static string CaminhoTemporario(string pdfPath)
    {
        var pasta = Path.Combine(Path.GetTempPath(), "PDFStudioLocal", "editavel");
        Directory.CreateDirectory(pasta);

        // Sufixo com o hash do caminho: dois arquivos de mesmo nome em pastas
        // diferentes nao podem cair no mesmo temporario.
        var hash = Path.GetFullPath(pdfPath).GetHashCode(StringComparison.Ordinal);
        var nome = Path.GetFileNameWithoutExtension(pdfPath);
        return Path.Combine(pasta, $"{nome}-{(uint)hash:X8}.pdf");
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
