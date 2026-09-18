using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing.Commands;

/// <summary>
/// Remove o desenho de uma imagem da pagina (S14b).
/// </summary>
/// <remarks>
/// <para>
/// <b>Apaga o desenho, nao o objeto.</b> O comando marca
/// <see cref="ImageObject.IsDeleted"/>; a gravacao troca o operador <c>Do</c> por
/// nada (<see cref="ImageEditKind.Delete"/>). O <c>q ... cm ... Q</c> que sobra e
/// um no-op que restaura a CTM sozinho — remover o <c>q</c>/<c>Q</c> junto
/// desbalancearia a pilha e mudaria o resto da pagina.
/// </para>
/// <para>
/// <b>Por que marcar em vez de tirar da lista.</b> Ao contrario de
/// <see cref="DeleteObjectCommand"/>, que tira o <c>TextObject</c> da pagina,
/// aqui o objeto <b>fica</b> na lista. O motivo e mecanico, nao estetico: quem
/// decide o que gravar e o <see cref="EditPlanBuilder"/>, e ele so ve a imagem
/// apagada se ela ainda estiver em <see cref="PageModel.ImageObjects"/>. Tirando
/// da lista nao haveria plano nenhum, o <c>Do</c> ficaria no arquivo e a imagem
/// <b>continuaria no PDF salvo</b> — o pior defeito possivel: o usuario apaga, o
/// Save responde "ok", e a imagem esta la.
/// </para>
/// <para>
/// <b>Efeito colateral util.</b> Marcar preserva o indice e a identidade
/// (<see cref="ImageObject.ImageIndex"/> correlaciona com
/// <c>Page.GetImages()</c>), entao o <c>Undo</c> e uma atribuicao, e a interface
/// pode mostrar a imagem removida em vez de sumir com ela da lista.
/// </para>
/// <para>
/// <b>Validacao no construtor.</b> Igual a S11b: um comando que o motor recusa
/// <b>nao existe</b>. Recusa com motivo legivel quando o <c>Do</c> nao foi
/// localizado, quando a imagem ja esta apagada, ou quando ela esta dentro de um
/// Form XObject — que e compartilhado por todas as paginas que o invocam, e
/// apagar ali apagaria em todas.
/// </para>
/// </remarks>
public sealed class DeleteImageCommand : ICommand
{
    private readonly ImageObject _image;
    private readonly DateTimeOffset _timestampUtc;

    /// <summary>
    /// Constroi o comando, <b>validando antes</b> que o motor consegue apagar a
    /// imagem.
    /// </summary>
    /// <param name="page">Pagina dona da imagem.</param>
    /// <param name="image">Imagem a apagar (referencia viva, dentro de <paramref name="page"/>).</param>
    /// <exception cref="InvalidOperationException">
    /// O motor recusou apagar (nao localizada no content stream, dentro de um
    /// Form XObject, ou ja apagada). A mensagem e o motivo legivel, o mesmo que a
    /// interface deve mostrar.
    /// </exception>
    public DeleteImageCommand(PageModel page, ImageObject image)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(image);

        if (image.PageIndex != page.PageIndex)
        {
            throw new ArgumentException(
                $"A imagem e da pagina {image.PageIndex} e a pagina informada e {page.PageIndex}.",
                nameof(image));
        }

        if (image.IsDeleted)
        {
            throw new InvalidOperationException($"A imagem {image.Id} ja esta apagada.");
        }

        var plan = ImageEngine.PlanDeletion(image);
        if (!plan.CanApply)
        {
            throw new InvalidOperationException(
                plan.Warning ?? "O motor recusou apagar a imagem sem informar o motivo.");
        }

        _image = image;
        Plan = plan;
        _timestampUtc = DateTimeOffset.UtcNow;
    }

    /// <summary>Plano validado: a interface usa para a previa e para o aviso.</summary>
    /// <remarks>
    /// <b>Nao e o plano que vai para o arquivo.</b> A gravacao recomputa a partir
    /// do modelo (<see cref="EditPlanBuilder"/>), porque o
    /// <see cref="ImageObject.Range"/> e um byte range num content stream que e
    /// reescrito a cada gravacao. Este aqui serve para decidir e para avisar.
    /// </remarks>
    public ImageEditPlan Plan { get; }

    /// <summary>Aviso nao bloqueante do plano.</summary>
    public string? Warning => Plan.Warning;

    /// <summary>Imagem afetada — a interface usa para atualizar a selecao.</summary>
    public ImageObject Image => _image;

    public string Description => $"Apagar imagem {_image.Id}";

    public void Execute() => _image.IsDeleted = true;

    /// <remarks>
    /// Atribuicao direta porque o construtor <b>provou</b> que a imagem nao
    /// estava apagada: o memento e exato por construcao, nao por convencao.
    /// </remarks>
    public void Undo() => _image.IsDeleted = false;

    /// <summary>Nao coalesce: cada remocao e discreta e o usuario quer desfazer uma por vez.</summary>
    public bool TryCoalesce(ICommand previous) => false;

    public CommandRecord Serialize() => new(
        CommandRecordConstants.CurrentVersion,
        _timestampUtc.ToString("o"),
        typeof(DeleteImageCommand).FullName!,
        _image.Id,
        System.Text.Json.JsonSerializer.Serialize(
            new Payload(_image.Id, _image.PageIndex, _image.ImageIndex, _image.ResourceName, _image.IsInline),
            CommandJson.Options));

    /// <summary>
    /// O que o journal guarda.
    /// </summary>
    /// <remarks>
    /// <see cref="ImageId"/> + <see cref="PageIndex"/> + <see cref="ImageIndex"/>
    /// sao a identidade com que o recovery reencontra a imagem num modelo
    /// reanalisado. <see cref="ResourceName"/> e <see cref="IsInline"/> entram so
    /// como rotulo legivel para quem for auditar o <c>edits.jsonl</c> — nao sao
    /// usados para reaplicar, entao nao ha dois numeros para a mesma coisa.
    /// </remarks>
    private sealed record Payload(
        string ImageId,
        int PageIndex,
        int ImageIndex,
        string? ResourceName,
        bool IsInline);
}
