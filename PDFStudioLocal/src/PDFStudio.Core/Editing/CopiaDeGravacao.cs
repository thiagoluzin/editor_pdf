namespace PDFStudio.Core.Editing;

/// <summary>Resultado do preparo de uma copia de gravacao (o resgate do Salvar).</summary>
/// <param name="Preparada">A copia existe no disco e <b>foi reconferida</b> gravavel.</param>
/// <param name="Caminho">Onde a copia ficou. Vazio quando nao foi preparada.</param>
/// <param name="Motivo">Por que nao foi preparada, em texto legivel. Nulo em sucesso.</param>
public sealed record ResultadoCopiaDeGravacao(bool Preparada, string Caminho, string? Motivo)
{
    /// <summary>A copia esta pronta em <paramref name="caminho"/>.</summary>
    public static ResultadoCopiaDeGravacao Ok(string caminho) => new(true, caminho, null);

    /// <summary>Nao foi possivel preparar, e <paramref name="motivo"/> diz por que.</summary>
    public static ResultadoCopiaDeGravacao Falha(string motivo) =>
        new(false, string.Empty, motivo);
}

/// <summary>
/// Prepara, no <b>temporario da sessao</b>, uma copia que o gravador incremental
/// <b>aceita</b> — o resgate do Salvar.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que existe (laudo real do usuario, 2026-09-21/22).</b> A S26b oferece
/// a copia editavel na ABERTURA; quem recusa a oferta (ou abre o arquivo por
/// outro caminho) so descobre o beco sem saida no primeiro <c>Ctrl+S</c> —
/// tres vezes seguidas, no caso medido. Este preparo e o resgate DEPOIS: o
/// Salvar captura a recusa que o qpdf resolve (/ObjStm, xref stream,
/// linearizacao), normaliza num temporario e grava o patch na copia. O
/// usuario nao volta atras, nao reabre nada e nao perde o trabalho feito.
/// </para>
/// <para>
/// <b>Temporario, e nao ao lado do original.</b> A copia da S26b nasce ao lado
/// do original porque ela VIRA o documento da sessao. Esta aqui e insumo de
/// uma gravacao: o arquivo que o usuario ve no fim e o <c>outputPath</c> que
/// ele pediu — a copia some quando a sessao acabar, e e isso que se quer.
/// </para>
/// <para>
/// <b>Por que os planos sobrevivem a renumeracao do qpdf (medido em
/// 2026-09-22, qpdf 12.4.1):</b> <c>--object-streams=disable</c> RENUMERA os
/// objetos — o <c>/Contents 49 0 R</c> de uma pagina do corpus real virou
/// <c>11 0 R</c> na copia. E isso NAO invalida os planos de edicao:
/// <c>SourceStreamId</c> e estrutural (<c>p0/c0</c>, <c>p0/c0/Fm1</c> — pagina,
/// ordem do stream e nome de recurso), e o
/// <see cref="IncrementalPatchWriter"/> resolve os numeros de objeto dos
/// <b>bytes que recebe</b>, na hora de gravar. O que o patch precisa preservado
/// — a ordem das paginas e os bytes decodificados dos content streams — o qpdf
/// preserva.
/// </para>
/// </remarks>
public interface ICopiaDeGravacao
{
    /// <summary>O qpdf embarcado foi encontrado.</summary>
    bool Disponivel { get; }

    /// <summary>
    /// Produz a copia gravavel no temporario. <b>Nunca</b> altera o original.
    /// </summary>
    ResultadoCopiaDeGravacao Preparar(string pdfPath);

    /// <summary>
    /// Produz a copia gravavel respeitando a confirmacao explicita de perda de assinatura.
    /// </summary>
    ResultadoCopiaDeGravacao Preparar(string pdfPath, bool permitirPerdaDeAssinatura) =>
        Preparar(pdfPath);
}

/// <summary>A copia de gravacao preparada pelo qpdf que o aplicativo embarca.</summary>
public sealed class CopiaDeGravacaoPorQpdf : ICopiaDeGravacao
{
    private readonly IEditableCopyTool _qpdf;

    /// <param name="qpdf">O qpdf injetado (nos testes, falso ou o da arvore).</param>
    public CopiaDeGravacaoPorQpdf(IEditableCopyTool qpdf)
    {
        ArgumentNullException.ThrowIfNull(qpdf);
        _qpdf = qpdf;
    }

    /// <inheritdoc/>
    public bool Disponivel => _qpdf.IsAvailable;

    /// <inheritdoc/>
    public ResultadoCopiaDeGravacao Preparar(string pdfPath) =>
        Preparar(pdfPath, permitirPerdaDeAssinatura: false);

    /// <inheritdoc/>
    public ResultadoCopiaDeGravacao Preparar(string pdfPath, bool permitirPerdaDeAssinatura)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);

        if (!File.Exists(pdfPath))
        {
            return ResultadoCopiaDeGravacao.Falha($"arquivo nao encontrado: {pdfPath}");
        }

        if (!_qpdf.IsAvailable)
        {
            return ResultadoCopiaDeGravacao.Falha(
                "o qpdf que acompanha o aplicativo nao foi encontrado " +
                "(native/qpdf/qpdf.exe — rode tools/fetch-native.ps1).");
        }

        var destino = CaminhoDoTemporario(pdfPath);

        // O temporario e DONO desta sessao de gravacao: uma copia anterior de
        // um salvamento interrompido nao vale nada e pode ser apagada. (A copia
        // da S26b, ao lado do original, tem a politica OPOSTA — nunca
        // sobrescreve — porque la o arquivo e do usuario.)
        try
        {
            File.Delete(destino);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Se nao deu para apagar, o qpdf sobrescreve ou falha com o motivo
            // dele — a conferencia de baixo decide.
        }

        var resultado = _qpdf.DisableObjectStreams(pdfPath, destino);
        if (!resultado.Success)
        {
            return ResultadoCopiaDeGravacao.Falha(
                $"o qpdf nao conseguiu normalizar o arquivo ({PrimeiraLinha(resultado.StandardError)}).");
        }

        // Copia conferida, nao presumida (mesma regra da S26b): o que vale e a
        // MEDIDA do gravador sobre o resultado, nao o exit code do qpdf. "Saiu
        // com zero" nao prova que o marcador sumiu.
        if (!SuporteDeGravacao.AvaliarArquivo(destino, permitirPerdaDeAssinatura).PodeGravar)
        {
            Apagar(destino);
            return ResultadoCopiaDeGravacao.Falha(
                "a copia normalizada ainda nao e gravavel pelo gravador incremental.");
        }

        return ResultadoCopiaDeGravacao.Ok(destino);
    }

    /// <summary>
    /// Onde a copia nasce: pasta do aplicativo dentro do temporario do usuario,
    /// com o nome do original e um hash curto do caminho — dois arquivos de
    /// mesmo nome em pastas diferentes nao caem no mesmo temporario.
    /// </summary>
    private static string CaminhoDoTemporario(string pdfPath)
    {
        var pasta = Path.Combine(Path.GetTempPath(), "PDFStudioLocal", "gravacao");
        Directory.CreateDirectory(pasta);

        var hash = (uint)Path.GetFullPath(pdfPath).GetHashCode(StringComparison.Ordinal);
        var nome = Path.GetFileNameWithoutExtension(pdfPath);
        return Path.Combine(pasta, $"{nome}-{hash:X8}-normalizado.pdf");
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
            // copia nao serve, e o arquivo fica no temporario para o usuario
            // decidir.
        }
    }
}

/// <summary>
/// O Salvar com rede embaixo: roda a gravacao pedida e, quando a recusa e das
/// que o qpdf resolve, prepara a copia de gravacao e executa <b>na copia</b>.
/// </summary>
/// <remarks>
/// <para>
/// <b>A recusa resgatavel nao e "qualquer excecao".</b> O filtro consulta a
/// MESMA medida que a abertura (<see cref="SuporteDeGravacao"/>):
/// /ObjStm, xref stream e linearizacao sao resgataveis; criptografado e
/// assinado NAO sao — criptografia tem fluxo proprio de senha (S25) e tirar a
/// assinatura em silencio seria decisao de seguranca. Uma recusa nao
/// resgatavel (ou uma excecao que nem e recusa) sobe intacta.
/// </para>
/// <para>
/// <b>O que mora aqui e so a orchestration testavel.</b> A interface chama
/// este metodo com a gravacao que ja fazia; nenhum segundo caminho de escrita
/// nasceu (armadilha 8 da S20c).
/// </para>
/// </remarks>
public static class GravadorComResgate
{
    /// <summary>
    /// Executa <paramref name="aplicar"/> sobre o arquivo; se a recusa for das
    /// que o qpdf resolve, normaliza num temporario e executa sobre a copia.
    /// </summary>
    /// <param name="sourcePath">O PDF de origem, como o chamador ja usava.</param>
    /// <param name="aplicar">
    /// A gravacao: recebe o caminho de origem a usar (o original, ou a copia
    /// normalizada depois do resgate).
    /// </param>
    /// <param name="copia">Injetavel para o teste; padrao: o qpdf da arvore.</param>
    public static void Aplicar(
        string sourcePath,
        Action<string> aplicar,
        ICopiaDeGravacao? copia = null,
        bool permitirPerdaDeAssinatura = false)
    {
        ArgumentNullException.ThrowIfNull(aplicar);

        try
        {
            aplicar(sourcePath);
        }
        catch (NotSupportedException ex) when (ERecusaResgatavel(sourcePath, permitirPerdaDeAssinatura))
        {
            var preparador = copia ?? new CopiaDeGravacaoPorQpdf(new QpdfTool());
            var resultado = preparador.Preparar(sourcePath, permitirPerdaDeAssinatura);
            if (!resultado.Preparada)
            {
                throw new NotSupportedException(
                    $"{ex.Message}\n\n" +
                    $"O resgate automatico (normalizar com o qpdf embarcado) tambem falhou: {resultado.Motivo}",
                    ex);
            }

            // A copia carrega o MESMO conteudo: os planos usam ids estruturais
            // (p0/c0) e o writer resolve os numeros de objeto dos bytes. Nada
            // referencia o numero de objeto do arquivo original (medido, ver
            // remarks de ICopiaDeGravacao).
            aplicar(resultado.Caminho);
        }
    }

    /// <summary>
    /// A recusa vale resgate? Mede o arquivo de novo (a mesma medida da
    /// abertura) e devolve falso em erro de IO — resgate opcional nao pode
    /// transformar uma falha de leitura em outra coisa.
    /// </summary>
    private static bool ERecusaResgatavel(string pdfPath, bool permitirPerdaDeAssinatura)
    {
        try
        {
            return SuporteDeGravacao.AvaliarArquivo(pdfPath, permitirPerdaDeAssinatura).TemCopiaEditavel;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
