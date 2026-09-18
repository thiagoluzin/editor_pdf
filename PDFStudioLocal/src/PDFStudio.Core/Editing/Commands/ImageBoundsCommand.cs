using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing.Commands;

/// <summary>
/// Base dos comandos que <b>mudam a caixa</b> de uma imagem na pagina — mover e
/// redimensionar (S14b).
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que uma base, e nao dois comandos iguais.</b> Mover e redimensionar sao
/// a <i>mesma</i> operacao de gravacao: reescrever os seis operandos do <c>cm</c>
/// que posiciona a imagem. O que muda entre eles e a intencao do usuario (e a
/// descricao que aparece no undo). Duplicar a validacao, o memento e a regra de
/// coalescing nos dois arquivos garantiria que um dia um deles ficasse diferente
/// do outro — e a regra de coalescing errada estraga a pilha de undo de um jeito
/// que so aparece quando o usuario desfaz um arrasto.
/// </para>
/// <para>
/// <b>A conta mora no motor, nao aqui.</b> A matriz a gravar e
/// <c>destino x inverso(CTM)</c>, porque o <c>cm</c> esta no espaco da CTM e nao
/// no da pagina (armadilha nº 8). Quem sabe disso e
/// <see cref="ImageEngine.PlanTransform"/>; o comando so entrega a caixa nova e
/// confere se o motor aceitou.
/// </para>
/// <para>
/// <b>O memento e a caixa, nao o objeto inteiro.</b> O unico campo que estes
/// comandos escrevem e <see cref="ImageObject.CurrentBounds"/>. Restaurar o
/// objeto inteiro desfaria junto qualquer troca de imagem feita no meio do
/// caminho — o mesmo cuidado que <c>ReplaceImageCommand</c> documenta.
/// </para>
/// </remarks>
public abstract class ImageBoundsCommand : ICommand
{
    /// <summary>
    /// Janela dentro da qual dois ajustes seguidos da <b>mesma</b> imagem sao
    /// tratados como um so.
    /// </summary>
    /// <remarks>
    /// <b>Um arrasto nao e um comando, sao dezenas.</b> A overlay emite um ajuste
    /// por evento de mouse; sem coalescing, desfazer um arrasto exigiria um
    /// Ctrl+Z por pixel percorrido — foi o que a S10 mediu no texto ("digitar
    /// 'Thiago' sem coalesce explode a pilha em 7 entradas"). Mesma janela de
    /// 200 ms da <c>EditTextCommand</c>, para as duas pilhas se comportarem
    /// igual.
    /// </remarks>
    public static readonly TimeSpan CoalesceWindow = TimeSpan.FromMilliseconds(200);

    private readonly ImageObject _image;
    private readonly ModelBounds _originalBounds;
    private readonly DateTimeOffset _timestampUtc;

    /// <summary>
    /// Caixa de destino. <b>Nao e <c>readonly</c> de proposito:</b> o coalescing
    /// faz o comando <i>anterior</i> absorver este e adotar a caixa final — e e
    /// o anterior que fica na pilha, com o memento do inicio do arrasto.
    /// </summary>
    private ModelBounds _targetBounds;

    /// <param name="image">Imagem a ajustar.</param>
    /// <param name="newBounds">Caixa de destino, em pontos da pagina.</param>
    /// <exception cref="InvalidOperationException">
    /// O motor recusou o ajuste. A mensagem e o motivo legivel, o mesmo que a
    /// interface deve mostrar.
    /// </exception>
    protected ImageBoundsCommand(ImageObject image, ModelBounds newBounds)
    {
        ArgumentNullException.ThrowIfNull(image);

        if (newBounds == image.CurrentBounds)
        {
            throw new InvalidOperationException(
                $"Nao ha o que ajustar em {image.Id}: a caixa de destino e a mesma de origem.");
        }

        var plan = ImageEngine.PlanTransform(image, newBounds);
        if (!plan.CanApply)
        {
            throw new InvalidOperationException(
                plan.Warning ?? "O motor recusou ajustar a imagem sem informar o motivo.");
        }

        _image = image;
        _originalBounds = image.CurrentBounds;
        _targetBounds = newBounds;
        Plan = plan;
        _timestampUtc = DateTimeOffset.UtcNow;
    }

    /// <summary>Plano validado: a interface usa para a previa.</summary>
    /// <remarks>
    /// <b>Nao e o plano que vai para o arquivo.</b> A gravacao recomputa a partir
    /// do modelo: o <see cref="ImageObject.MatrixRange"/> e um byte range num
    /// content stream que a gravacao reescreve, e a caixa pode ter mudado de novo
    /// entre a construcao e o Save.
    /// </remarks>
    public ImageEditPlan Plan { get; }

    /// <summary>Aviso nao bloqueante, ou <c>null</c>.</summary>
    /// <remarks>
    /// O ajuste <b>nao</b> reamostra a imagem: encolher a caixa aumenta o dpi
    /// efetivo e esticar diminui. Quando o dpi cai abaixo do recomendado a imagem
    /// fica visivelmente borrada, e o sintoma ("ficou borrada depois de salvar")
    /// nao aponta sozinho para a caixa.
    /// </remarks>
    public string? Warning => Plan.Warning ?? ImageEngine.LowResolutionWarning(_image);

    /// <summary>Imagem ajustada — a interface mantem a selecao nela.</summary>
    public ImageObject Image => _image;

    /// <summary>Caixa de destino do ajuste.</summary>
    public ModelBounds TargetBounds => _targetBounds;

    public abstract string Description { get; }

    public void Execute() => _image.CurrentBounds = _targetBounds;

    public void Undo() => _image.CurrentBounds = _originalBounds;

    /// <summary>
    /// Coalesce ajustes seguidos da <b>mesma</b> imagem dentro de
    /// <see cref="CoalesceWindow"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A direcao da juncao e contraintuitiva e por isso esta escrita aqui.</b>
    /// A pilha executa o comando novo e <b>depois</b> chama
    /// <c>TryCoalesce</c> com o topo: quando aceita, o <b>anterior</b> e que fica
    /// na pilha (com o memento do inicio do arrasto) e o novo e descartado. Entao
    /// quem absorve e <paramref name="previous"/> — este comando so entrega a
    /// caixa de destino. Inverter isso faria o undo voltar para o meio do
    /// arrasto.
    /// </para>
    /// <para>
    /// <b>So coalesce com o mesmo tipo.</b> Um arrasto e um redimensionamento
    /// seguidos sao duas intencoes do usuario; juntar os dois faria um Ctrl+Z
    /// desfazer as duas coisas de uma vez.
    /// </para>
    /// </remarks>
    public bool TryCoalesce(ICommand previous)
    {
        // GetType() e nao "is": mover e redimensionar derivam da mesma base, e
        // "is" juntaria as duas intencoes numa entrada de undo so.
        if (previous is null || previous.GetType() != GetType())
        {
            return false;
        }

        var prior = (ImageBoundsCommand)previous;
        if (!ReferenceEquals(prior._image, _image))
        {
            return false;
        }

        var delta = _timestampUtc - prior._timestampUtc;
        if (delta < TimeSpan.Zero || delta > CoalesceWindow)
        {
            return false;
        }

        prior._targetBounds = _targetBounds;
        return true;
    }

    public CommandRecord Serialize() => new(
        CommandRecordConstants.CurrentVersion,
        _timestampUtc.ToString("o"),
        GetType().FullName!,
        _image.Id,
        System.Text.Json.JsonSerializer.Serialize(
            new Payload(_image.Id, _image.PageIndex, _originalBounds, _targetBounds),
            CommandJson.Options));

    /// <summary>
    /// O que o journal guarda.
    /// </summary>
    /// <remarks>
    /// <b>A caixa de ORIGEM entra junto com a de destino.</b> Sem ela o journal
    /// diria "a imagem ficou em (100,200,120,80)" e nada sobre de onde ela saiu —
    /// e um registro que so descreve o estado final nao permite reconstruir o que
    /// o usuario fez nem desfazer fora da sessao.
    /// </remarks>
    private sealed record Payload(
        string ImageId,
        int PageIndex,
        ModelBounds FromBounds,
        ModelBounds ToBounds);
}

/// <summary>
/// Move uma imagem na pagina (S14b).
/// </summary>
/// <remarks>
/// <b>Mover e uma translacao, e nada mais.</b> A imagem nao e reamostrada nem
/// recortada: so os operandos <c>e</c>/<c>f</c> do <c>cm</c> mudam. O tamanho
/// impresso continua o mesmo, e por isso o dpi efetivo tambem.
/// </remarks>
public sealed class MoveImageCommand : ImageBoundsCommand
{
    /// <summary>Move a imagem por um deslocamento, em pontos da pagina.</summary>
    /// <param name="image">Imagem a mover.</param>
    /// <param name="dx">Deslocamento horizontal, em pontos (positivo para a direita).</param>
    /// <param name="dy">Deslocamento vertical, em pontos (positivo para cima).</param>
    public MoveImageCommand(ImageObject image, double dx, double dy)
        : this(image, RequireCurrent(image).Offset(dx, dy))
    {
    }

    /// <summary>Move a imagem para uma caixa de destino.</summary>
    public MoveImageCommand(ImageObject image, ModelBounds newBounds)
        : base(image, newBounds)
    {
    }

    public override string Description => $"Mover imagem {Image.Id}";

    private static ModelBounds RequireCurrent(ImageObject image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return image.CurrentBounds;
    }
}

/// <summary>
/// Redimensiona uma imagem na pagina (S14b).
/// </summary>
/// <remarks>
/// <para>
/// <b>Redimensionar nao reamostra.</b> A caixa muda; os pixels, nao. E o mesmo
/// comportamento de arrastar a alca de uma imagem num editor de PDF: o arquivo
/// continua com as amostras que tinha, e o dpi efetivo e que muda — crescer a
/// caixa diminui o dpi e a imagem fica borrada. Quem avisa disso e
/// <see cref="Warning"/>.
/// </para>
/// <para>
/// <b>Manter a proporcao e conta da overlay, nao do comando.</b> O comando
/// recebe a caixa ja calculada. Refazer a conta aqui criaria duas definicoes de
/// "proporcao preservada" — a da alca que o usuario arrastou e a do comando — e
/// a imagem sairia diferente do que ele viu na tela.
/// </para>
/// </remarks>
public sealed class ResizeImageCommand : ImageBoundsCommand
{
    /// <summary>Redimensiona a imagem para uma caixa de destino.</summary>
    /// <param name="image">Imagem a redimensionar.</param>
    /// <param name="newBounds">Caixa de destino, em pontos da pagina.</param>
    public ResizeImageCommand(ImageObject image, ModelBounds newBounds)
        : base(image, newBounds)
    {
    }

    public override string Description => $"Redimensionar imagem {Image.Id}";
}
