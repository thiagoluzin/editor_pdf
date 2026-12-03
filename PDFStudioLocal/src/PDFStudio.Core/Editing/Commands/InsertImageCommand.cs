using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing.Commands;

/// <summary>
/// Cria um bloco de imagem <b>novo</b> na pagina (S14b).
/// </summary>
/// <remarks>
/// <para>
/// <b>O bloco nao vai para o arquivo aqui.</b> Ele entra em
/// <see cref="PageModel.InsertedImageObjects"/> — uma lista separada das imagens
/// analisadas, porque o bloco ainda <b>nao existe no PDF</b>. So o "Salvar"
/// grava: um XObject novo, um content stream novo anexado ao <c>/Contents</c> da
/// pagina e uma entrada em <c>/Resources /XObject</c>. Nenhum operador do
/// arquivo e tocado.
/// </para>
/// <para>
/// <b>Memento e a propria referencia.</b> <c>Undo</c> tira o bloco da lista e
/// <c>Execute</c> o recoloca: o objeto nao e recriado, entao a identidade dele
/// (e qualquer arrasto ou redimensionamento que o usuario tenha feito depois)
/// sobrevive ao desfazer/refazer. Recriar um bloco equivalente no
/// <c>Execute</c> perderia essa edicao na primeira vez que o usuario desfizesse
/// e refizesse — a mesma escolha que a S11b fez para o bloco de texto.
/// </para>
/// <para>
/// <b>Validacao no construtor.</b> Um bloco que o motor nao consegue gravar
/// (arquivo ausente, JPEG CMYK, caixa sem
/// area) <b>nao chega a ser criado</b>. A interface mostra o motivo, em vez de
/// deixar o usuario descobrir no PDF salvo que a imagem nao entrou.
/// </para>
/// <para>
/// <b>O stream e construido uma vez so.</b> As dimensoes de amostra do bloco
/// precisam existir desde a construcao do <see cref="ImageObject"/> (sao campos
/// <c>init</c>-only, e <see cref="ImageObject.EffectiveDpi"/> depende delas), e
/// quem as mede e o <c>ImageStreamBuilder</c>. Construir o stream aqui e
/// entrega-lo ao motor evita decodificar a imagem duas vezes.
/// </para>
/// </remarks>
public sealed class InsertImageCommand : ICommand
{
    private readonly PageModel _page;
    private readonly ImageObject _block;
    private readonly DateTimeOffset _timestampUtc;

    /// <summary>
    /// Constroi o comando, <b>validando antes</b> que a origem pode ser
    /// convertida e que o bloco pode ser gravado.
    /// </summary>
    /// <param name="page">Pagina que vai receber o bloco.</param>
    /// <param name="box">Caixa desenhada pelo usuario, em pontos da pagina.</param>
    /// <param name="sourceFilePath">Arquivo da imagem (JPEG, PNG, ...).</param>
    /// <param name="sequence">Sequencia do bloco na pagina, so para o id.</param>
    /// <exception cref="InvalidOperationException">
    /// A origem nao pode ser convertida ou o motor recusou o bloco. A mensagem e
    /// o motivo legivel, o mesmo que a interface deve mostrar.
    /// </exception>
    public InsertImageCommand(
        PageModel page,
        ModelBounds box,
        string sourceFilePath,
        int sequence = 1)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFilePath);

        var stream = ImageStreamBuilder.Build(sourceFilePath);
        if (!stream.CanApply)
        {
            throw new InvalidOperationException(
                stream.Warning ?? "A imagem de origem nao pode ser convertida para o PDF.");
        }

        _block = NewBlock(page.PageIndex, box, sourceFilePath, sequence, stream.Width, stream.Height, stream);

        var plan = ImageEngine.PlanInsertion(_block, stream);
        if (!plan.CanApply)
        {
            throw new InvalidOperationException(
                plan.Warning ?? "O motor recusou o bloco de imagem sem informar o motivo.");
        }

        _page = page;
        Plan = plan;
        _timestampUtc = DateTimeOffset.UtcNow;
    }

    /// <summary>Plano validado: a interface usa para a previa.</summary>
    /// <remarks>
    /// <b>Nao e o plano que vai para o arquivo.</b> A gravacao recomputa a partir
    /// do modelo (<see cref="EditPlanBuilder"/>), porque o
    /// <see cref="ImageObject.Range"/> e um byte range num content stream
    /// reescrito a cada gravacao.
    /// </remarks>
    public ImageEditPlan Plan { get; }

    /// <summary>
    /// Aviso nao bloqueante: resolucao baixa para o espaco que o bloco ocupa.
    /// </summary>
    /// <remarks>
    /// Nulo quando a imagem tem amostras de sobra. Quando nao e nulo, a interface
    /// deve avisar <b>antes</b> de aplicar — "ficou borrado depois de salvar" e o
    /// tipo de defeito que o usuario nao consegue atribuir a causa.
    /// </remarks>
    public string? Warning => Plan.Warning ?? ImageEngine.LowResolutionWarning(_block);

    /// <summary>Bloco criado — a UI seleciona este objeto depois de inserir.</summary>
    public ImageObject Block => _block;

    public string Description => $"Inserir imagem {_block.Id}";

    public void Execute() => _page.InsertedImageObjects.Add(_block);

    public void Undo() => _page.InsertedImageObjects.Remove(_block);

    /// <summary>
    /// Nao coalesce: cada insercao e um bloco proprio, e juntar dois blocos numa
    /// entrada de undo apagaria os dois de uma vez.
    /// </summary>
    public bool TryCoalesce(ICommand previous) => false;

    public CommandRecord Serialize() => new(
        CommandRecordConstants.CurrentVersion,
        _timestampUtc.ToString("o"),
        typeof(InsertImageCommand).FullName!,
        _block.Id,
        System.Text.Json.JsonSerializer.Serialize(
            new Payload(
                _block.Id,
                _block.PageIndex,
                _block.BoundingBox,
                _block.SourceFilePath,
                _block.WidthInSamples,
                _block.HeightInSamples),
            CommandJson.Options));

    /// <summary>
    /// Monta o <see cref="ImageObject"/> de um bloco novo.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Sem operador de origem, e dai os campos vazios.</b>
    /// <see cref="ImageObject.IsInserted"/> e o que distingue "imagem do arquivo"
    /// de "imagem que o usuario acabou de escolher": o <c>Range</c>, o
    /// <c>XObjectObjectNumber</c> e o <c>SourceStreamId</c> so existem depois de
    /// Salvar, quando o documento e reaberto e a analise encontra o bloco como
    /// imagem comum.
    /// </para>
    /// <para>
    /// <b><c>CurrentBounds</c> nao e setado.</b> Ele vale <c>BoundingBox</c>
    /// enquanto o usuario nao arrastar; gravar o mesmo valor nos dois campos
    /// criaria dois numeros para a mesma coisa, e o dia em que um deles mudasse
    /// <c>IsMovedOrResized</c> passaria a mentir.
    /// </para>
    /// <para>
    /// <b>A identidade e legivel.</b> <c>p{page}/img{n}</c> aparece no inspetor e
    /// no journal; e distinto de <c>i{n}</c> (imagem do arquivo) e de
    /// <c>new{n}</c> (bloco de texto novo), para quem auditar o
    /// <c>edits.jsonl</c> nao precisar abrir o PDF para saber o que foi editado.
    /// </para>
    /// </remarks>
    /// <param name="pageIndex">Pagina do bloco.</param>
    /// <param name="box">Retangulo desenhado, no espaco da pagina.</param>
    /// <param name="sourceFilePath">Arquivo de origem.</param>
    /// <param name="sequence">Sequencia do bloco na pagina, so para o id.</param>
    /// <param name="widthInSamples">Largura medida da origem, em amostras.</param>
    /// <param name="heightInSamples">Altura medida da origem, em amostras.</param>
    public static ImageObject NewBlock(
        int pageIndex,
        ModelBounds box,
        string sourceFilePath,
        int sequence,
        int widthInSamples,
        int heightInSamples) => NewBlock(pageIndex, box, sourceFilePath, sequence, widthInSamples, heightInSamples, null);

    private static ImageObject NewBlock(int pageIndex, ModelBounds box, string sourceFilePath, int sequence,
        int widthInSamples, int heightInSamples, ImageXObjectStream? selectedImage) =>
        new()
        {
            Id = $"p{pageIndex}/img{sequence}",
            PageIndex = pageIndex,
            IsInserted = true,
            BoundingBox = box,
            SourceFilePath = sourceFilePath,
            SelectedImage = selectedImage,
            WidthInSamples = widthInSamples,
            HeightInSamples = heightInSamples,
            BitsPerComponent = 8,
            ColorSpace = selectedImage?.ColorSpace ?? "DeviceRGB",
            IsInline = false,
            ResourceName = null,
            SourceStreamId = string.Empty,
        };

    /// <summary>
    /// O que o journal guarda.
    /// </summary>
    /// <remarks>
    /// <b>Payload explicito, e nao o objeto inteiro.</b> Serializar o
    /// <see cref="ImageObject"/> traria junto as propriedades <i>derivadas</i>
    /// (<c>EffectiveDpi</c>, <c>IsModified</c>, <c>CanReplaceInPlace</c>), que
    /// nao sao estado — sao contas refeitas a partir dos campos. Guardar uma
    /// conta no journal convida quem for auditar a confiar num valor que pode
    /// estar desatualizado. Aqui vai so o que identifica e o que reconstroi.
    /// </remarks>
    private sealed record Payload(
        string ImageId,
        int PageIndex,
        ModelBounds Box,
        string? SourceFilePath,
        int WidthInSamples,
        int HeightInSamples);
}
