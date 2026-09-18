using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing.Commands;

/// <summary>
/// Troca os <b>bytes</b> de uma imagem, mantendo posicao e tamanho na pagina
/// (S14b).
/// </summary>
/// <remarks>
/// <para>
/// <b>A troca redefine o XObject e nao toca no content stream.</b> O <c>Do</c>,
/// o <c>cm</c> e o <c>q</c> que posicionam a imagem continuam exatamente onde
/// estavam, entao posicao e tamanho ficam preservados <i>de graca</i> — nao ha
/// matriz para recalcular nem risco de deslocar o desenho. O que muda e o objeto
/// apontado pelo nome do recurso: os bytes novos passam a valer no lugar dos
/// antigos.
/// </para>
/// <para>
/// <b>E por isso que a operacao e global.</b> O objeto e um so no arquivo; se
/// outra pagina desenha o mesmo XObject, ela tambem troca. Quem detecta isso e o
/// <c>EditPlanBuilder</c>, contando as referencias no <b>documento inteiro</b>, e
/// o motor recusa sem <see cref="ImageReplacement.AllowShared"/>. O numero de
/// referencias entra no construtor em vez de ser contado aqui porque o comando
/// tem uma imagem na mao, nao o documento.
/// </para>
/// <para>
/// <b>O memento guarda a troca anterior, nao o objeto inteiro.</b> O unico campo
/// que este comando escreve no modelo e <see cref="ImageObject.Replacement"/>;
/// desfazer e devolver o valor que estava la antes. Um snapshot completo do
/// <see cref="ImageObject"/> funcionaria e seria mais caro — e, pior, restauraria
/// campos que <i>outro</i> comando pode ter mexido no meio (arrastar a imagem e
/// depois desfazer a troca devolveria a posicao antiga junto).
/// </para>
/// <para>
/// <b>Validacao no construtor.</b> Troca que o motor recusa (inline, Form
/// XObject, XObject compartilhado sem confirmacao, JPEG CMYK, JPEG com EXIF
/// orientado, PNG com alfa, proporcao incompativel) <b>nao chega a ser criada</b>.
/// A interface mostra o motivo antes de aplicar, em vez de o usuario descobrir no
/// PDF salvo que a imagem nao trocou.
/// </para>
/// </remarks>
public sealed class ReplaceImageCommand : ICommand
{
    private readonly ImageObject _image;
    private readonly ImageReplacement _replacement;
    private readonly ImageReplacement? _previousReplacement;
    private readonly DateTimeOffset _timestampUtc;

    /// <summary>
    /// Constroi o comando, <b>validando antes</b> que a troca pode ser gravada.
    /// </summary>
    /// <param name="image">Imagem a trocar.</param>
    /// <param name="replacement">Pedido de troca (arquivo novo, proporcao, compartilhamento).</param>
    /// <param name="sharedReferenceCount">
    /// Quantas vezes este XObject e desenhado no documento. Maior que 1 exige
    /// <see cref="ImageReplacement.AllowShared"/>.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// O motor recusou a troca. A mensagem e o motivo legivel, o mesmo que a
    /// interface deve mostrar.
    /// </exception>
    public ReplaceImageCommand(
        ImageObject image,
        ImageReplacement replacement,
        int sharedReferenceCount = 1)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(replacement);

        var plan = ImageEngine.PlanReplacement(image, replacement, sharedReferenceCount);
        if (!plan.CanApply)
        {
            throw new InvalidOperationException(
                plan.Warning ?? "O motor recusou trocar a imagem sem informar o motivo.");
        }

        _image = image;
        _replacement = replacement;
        _previousReplacement = image.Replacement;
        Plan = plan;
        _timestampUtc = DateTimeOffset.UtcNow;
    }

    /// <summary>Plano validado: a interface usa para a previa.</summary>
    /// <remarks>
    /// <b>Nao e o plano que vai para o arquivo.</b> A gravacao recomputa a partir
    /// do modelo (<c>EditPlanBuilder</c>), pelo mesmo motivo do texto: o
    /// <see cref="ImageObject.Range"/> e um byte range num content stream que a
    /// gravacao reescreve.
    /// </remarks>
    public ImageEditPlan Plan { get; }

    /// <summary>
    /// Aviso nao bloqueante: a imagem <b>nova</b> tem poucos pixels para o espaco
    /// que vai ocupar.
    /// </summary>
    /// <remarks>
    /// Nulo quando a imagem nova tem amostras de sobra. Quando nao e nulo, a
    /// interface deve avisar antes de aplicar — e o dpi aqui e o da imagem que
    /// <b>entra</b>, nao o da que sai: o <see cref="ImageObject"/> ainda carrega
    /// as dimensoes antigas ate o Save.
    /// </remarks>
    public string? Warning =>
        Plan.Warning ?? ImageEngine.LowResolutionWarning(
            Plan.Stream!.Width, Plan.Stream.Height, _image.CurrentBounds);

    /// <summary>Imagem trocada — a interface mantem a selecao nela.</summary>
    public ImageObject Image => _image;

    /// <summary>
    /// Filtro com que os bytes novos vao para o PDF (<c>DCTDecode</c>,
    /// <c>FlateDecode</c>).
    /// </summary>
    /// <remarks>
    /// <b>A escolha do filtro faz parte do que o contrato pede para registrar.</b>
    /// O <c>ImageStreamBuilder</c> decide pelo <b>conteudo</b>, nunca pelo nome do
    /// arquivo: JPEG entra cru como <c>DCTDecode</c> (unico caminho sem perda),
    /// qualquer outro raster vira amostras + <c>FlateDecode</c>. Expor o
    /// resultado permite a interface mostrar "a foto vai entrar como JPEG" e o
    /// journal guardar com o que a imagem foi gravada.
    /// </remarks>
    public string FilterName => Plan.Stream?.FilterName ?? string.Empty;

    /// <summary>Dimensoes da imagem nova, em amostras.</summary>
    public (int Width, int Height) NewSampleSize => (Plan.Stream?.Width ?? 0, Plan.Stream?.Height ?? 0);

    public string Description =>
        $"Trocar imagem {_image.Id} por {Path.GetFileName(_replacement.SourceFilePath)}";

    public void Execute() => _image.Replacement = _replacement;

    public void Undo() => _image.Replacement = _previousReplacement;

    /// <summary>
    /// Nao coalesce: trocar duas vezes seguidas e duas decisoes do usuario, e
    /// juntar as duas faria um Ctrl+Z voltar direto para a imagem original,
    /// pulando a intermediaria que ele acabou de ver.
    /// </summary>
    public bool TryCoalesce(ICommand previous) => false;

    public CommandRecord Serialize() => new(
        CommandRecordConstants.CurrentVersion,
        _timestampUtc.ToString("o"),
        typeof(ReplaceImageCommand).FullName!,
        _image.Id,
        System.Text.Json.JsonSerializer.Serialize(
            new Payload(
                _image.Id,
                _image.PageIndex,
                _replacement.SourceFilePath,
                _replacement.PreserveAspectRatio,
                _replacement.AllowShared,
                FilterName,
                Plan.Stream?.Width ?? 0,
                Plan.Stream?.Height ?? 0),
            CommandJson.Options));

    /// <summary>
    /// O que o journal guarda.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Payload explicito, e nao o objeto inteiro.</b> Serializar o
    /// <see cref="ImageObject"/> traria junto as propriedades derivadas
    /// (<c>EffectiveDpi</c>, <c>CanReplaceInPlace</c>, <c>IsModified</c>), que sao
    /// contas refeitas a partir dos campos. Guardar uma conta no journal convida
    /// quem audita a confiar num valor que pode estar desatualizado.
    /// </para>
    /// <para>
    /// <b>O filtro e as dimensoes entram porque nao sao recalculaveis.</b> O
    /// arquivo de origem pode mudar ou sumir depois; o journal tem de registrar
    /// <i>com que</i> a imagem foi gravada, senao "troquei o logo" nao tem como
    /// ser conferido mais tarde. E <c>AllowShared</c> fica registrado para a
    /// auditoria distinguir "trocou uma pagina" de "trocou todas".
    /// </para>
    /// </remarks>
    private sealed record Payload(
        string ImageId,
        int PageIndex,
        string SourceFilePath,
        bool PreserveAspectRatio,
        bool AllowShared,
        string FilterName,
        int WidthInSamples,
        int HeightInSamples);
}
