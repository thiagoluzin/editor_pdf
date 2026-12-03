using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing.Commands;

/// <summary>
/// Cria um bloco de texto <b>novo</b> na pagina (S11b).
/// </summary>
/// <remarks>
/// <para>
/// <b>O bloco nao vai para o arquivo aqui.</b> Ele entra em
/// <see cref="PageModel.InsertedTextObjects"/> — uma lista separada do texto
/// analisado, porque o bloco ainda <b>nao existe no PDF</b>. So o "Salvar"
/// grava: um content stream novo, anexado ao <c>/Contents</c> da pagina, sem
/// tocar em operador nenhum do arquivo.
/// </para>
/// <para>
/// <b>Memento e a propria referencia.</b> <c>Undo</c> tira o bloco da lista e
/// <c>Execute</c> o recoloca: o objeto nao e recriado, entao a identidade dele
/// (e qualquer edicao que o usuario tenha feito depois) sobrevive ao
/// desfazer/refazer. Recriar um bloco equivalente no <c>Execute</c> funcionaria
/// hoje e perderia a edicao na primeira vez que o usuario desfizesse e
/// refizesse.
/// </para>
/// <para>
/// <b>Validacao no construtor.</b> Igual a troca de estilo: um bloco que o motor
/// nao consegue gravar (familia sem arquivo, licenca que proibe, glifo ausente,
/// palavra que nao cabe na caixa) <b>nao chega a ser criado</b>. A interface
/// mostra o motivo.
/// </para>
/// </remarks>
public sealed class InsertTextCommand : ICommand
{
    private readonly PageModel _page;
    private readonly TextObject _block;
    private readonly DateTimeOffset _timestampUtc;

    /// <summary>
    /// Constroi o comando, validando que o motor consegue gravar o bloco.
    /// </summary>
    /// <param name="page">Pagina que vai receber o bloco.</param>
    /// <param name="block">Bloco criado por <see cref="NewBlock"/>.</param>
    /// <param name="engine">Motor que valida fonte, glifos e caixa.</param>
    /// <exception cref="InvalidOperationException">
    /// O motor recusou o bloco. A mensagem e o motivo legivel.
    /// </exception>
    public InsertTextCommand(PageModel page, TextObject block, ITextEngine engine)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(block);
        ArgumentNullException.ThrowIfNull(engine);

        if (block.PageIndex != page.PageIndex)
        {
            throw new ArgumentException(
                $"O bloco e da pagina {block.PageIndex} e a pagina informada e {page.PageIndex}.",
                nameof(block));
        }

        var plan = engine.PlanInsertion(EditPlanBuilder.InsertionRequestOf(block));
        if (!plan.CanApply)
        {
            throw new InvalidOperationException(
                plan.Warning ?? "O motor recusou o bloco novo sem informar o motivo.");
        }

        _page = page;
        _block = block;
        _drawnBox = block.BoundingBox;
        Plan = plan;
        _timestampUtc = DateTimeOffset.UtcNow;
    }

    /// <summary>Plano validado: usado para a previa e para o aviso ao usuario.</summary>
    public TextEditPlan Plan { get; }

    /// <summary>Aviso nao bloqueante (fonte embutida, justificacao que recuou).</summary>
    public string? Warning => Plan.Warning;

    /// <summary>Bloco criado — a UI seleciona este objeto depois de inserir.</summary>
    public TextObject Block => _block;

    public string Description =>
        $"Inserir '{Truncate(_block.CurrentText, 20)}'";

    private readonly ModelBounds _drawnBox;

    public void Execute()
    {
        if (Plan.Insertion is { } layout && layout.BlockHeightPt > _drawnBox.Height)
            _block.BoundingBox = _drawnBox.WithHeightFromTop(layout.BlockHeightPt);
        _page.InsertedTextObjects.Add(_block);
    }

    public void Undo()
    {
        _page.InsertedTextObjects.Remove(_block);
        _block.BoundingBox = _drawnBox;
    }

    /// <summary>
    /// Nao coalesce: cada insercao e um bloco proprio, e juntar dois blocos numa
    /// entrada de undo apagaria os dois de uma vez.
    /// </summary>
    public bool TryCoalesce(ICommand previous) => false;

    public CommandRecord Serialize() => new(
        CommandRecordConstants.CurrentVersion,
        _timestampUtc.ToString("o"),
        typeof(InsertTextCommand).FullName!,
        _block.Id,
        System.Text.Json.JsonSerializer.Serialize(
            new Payload(_page.PageIndex, _block), CommandJson.Options));

    /// <summary>
    /// Monta o <see cref="TextObject"/> de um bloco novo.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>O texto original e vazio e a caixa e a que o usuario arrastou.</b> O
    /// bloco nao tem operador de origem — dai <see cref="TextObject.IsInserted"/>
    /// e <c>SourceStreamId</c> vazio. A linha de base da primeira linha e
    /// derivada do topo da caixa no momento de gravar
    /// (<see cref="EditPlanBuilder.InsertionRequestOf"/>), e nao guardada aqui:
    /// dois numeros para a mesma coisa divergem.
    /// </para>
    /// <para>
    /// <b>A identidade e estavel e legivel.</b> <c>p{page}/new{n}</c> aparece no
    /// inspetor e no journal; usar um GUID tornaria o journal ilegivel para quem
    /// for auditar.
    /// </para>
    /// </remarks>
    /// <param name="pageIndex">Pagina do bloco.</param>
    /// <param name="box">Retangulo arrastado, no espaco da pagina.</param>
    /// <param name="text">Texto digitado.</param>
    /// <param name="family">Familia escolhida.</param>
    /// <param name="fontSizePt">Corpo em pontos.</param>
    /// <param name="fillColor">Cor de preenchimento.</param>
    /// <param name="alignment">Alinhamento dentro da caixa.</param>
    /// <param name="lineSpacingPt">Entrelinha em pontos; zero usa 1,2 em.</param>
    /// <param name="sequence">Sequencia do bloco na pagina, so para o id.</param>
    public static TextObject NewBlock(
        int pageIndex,
        ModelBounds box,
        string text,
        string family,
        double fontSizePt,
        ModelColor fillColor,
        TextAlignment alignment = TextAlignment.Left,
        double lineSpacingPt = 0,
        int sequence = 1) =>
        new()
        {
            Id = $"p{pageIndex}/new{sequence}",
            PageIndex = pageIndex,
            IsInserted = true,
            BoundingBox = box,
            Quad = ModelQuad.Empty,
            TransformMatrix = ModelMatrix.Identity,
            OriginalText = string.Empty,
            CurrentText = text ?? string.Empty,
            CurrentFontFamily = family,
            CurrentFontSize = fontSizePt,
            CurrentFillColor = fillColor,
            FillColor = fillColor,
            FontSize = fontSizePt,
            TextAlignment = alignment,
            LineSpacing = lineSpacingPt,
            Encoding = "WinAnsiEncoding",
            ResourceName = null,
            EditCapability = EditCapability.Native,
            Confidence = 1.0,
        };

    private static string Truncate(string s, int max) =>
        string.IsNullOrEmpty(s) ? "(vazio)" :
        s.Length <= max ? s : s[..max] + "\u2026";

    private sealed record Payload(int PageIndex, TextObject Block);
}
