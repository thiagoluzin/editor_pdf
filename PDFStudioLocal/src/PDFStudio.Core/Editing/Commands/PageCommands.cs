using System.Globalization;
using System.Text.Json;

namespace PDFStudio.Core.Editing.Commands;

/// <summary>
/// Base dos comandos de pagina: memento da <see cref="PageSequence"/> inteira.
/// </summary>
/// <remarks>
/// <para>
/// <b>S15.</b> As cinco operacoes de pagina tem a mesma forma — capturam o
/// estado no construtor, aplicam em <c>Execute</c> e devolvem o retrato em
/// <c>Undo</c>. O retrato e a <b>sequencia inteira</b>, nao o inverso da
/// operacao: o undo de um <c>Move</c> tem de devolver a ordem exata, e
/// recalcular "o inverso do movimento" e exatamente o replay inverso que a
/// armadilha 1 da S10 proibe.
/// </para>
/// <para>
/// Nenhum deles coalesce. Diferente de digitar texto, cada gesto de pagina e
/// discreto e intencional — juntar dois <c>Move</c> faria o <c>Ctrl+Z</c>
/// pular uma operacao que o usuario viu acontecer.
/// </para>
/// </remarks>
public abstract class PageCommandBase : ICommand
{
    protected PageCommandBase(PageSequence sequence)
    {
        ArgumentNullException.ThrowIfNull(sequence);
        Sequence = sequence;
        Before = sequence.Snapshot();
    }

    protected PageSequence Sequence { get; }

    protected IReadOnlyList<PageEntry> Before { get; }

    public abstract string Description { get; }

    public abstract void Execute();

    public void Undo() => Sequence.Restore(Before);

    public abstract CommandRecord Serialize();

    protected CommandRecord Record(string objectHash, object payload) => new(
        CommandRecordConstants.CurrentVersion,
        DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture),
        GetType().FullName!,
        objectHash,
        JsonSerializer.Serialize(payload, CommandJson.Options));
}

/// <summary>Gira paginas em passos de 90°, acumulando a rotacao.</summary>
/// <remarks>
/// A rotacao <b>efetiva</b> e a do arquivo mais o delta; gravar so o delta e o
/// que faz "girar 4 vezes" voltar ao dicionario original (armadilha 3 da S15).
/// </remarks>
public sealed class RotatePageCommand : PageCommandBase
{
    private readonly IReadOnlyList<int> _ids;
    private readonly int _quarters;

    public RotatePageCommand(PageSequence sequence, IEnumerable<int> ids, int quarters)
        : base(sequence)
    {
        _ids = ids?.ToList() ?? throw new ArgumentNullException(nameof(ids));
        if (_ids.Count == 0)
        {
            throw new ArgumentException("Nenhuma pagina para girar.", nameof(ids));
        }

        _quarters = quarters % 4;
    }

    public int Quarters => _quarters;

    public override string Description =>
        $"Girar {_ids.Count} pagina(s) {_quarters * 90}°";

    public override void Execute() => Sequence.ApplyRotate(_ids, _quarters);

    public override CommandRecord Serialize() =>
        Record(string.Join(',', _ids), new Payload(_ids, _quarters));

    private sealed record Payload(IReadOnlyList<int> Ids, int Quarters);
}

/// <summary>Exclui paginas (marcando, nao removendo — o undo devolve a posicao).</summary>
public sealed class DeletePageCommand : PageCommandBase
{
    private readonly IReadOnlyList<int> _ids;

    public DeletePageCommand(PageSequence sequence, IEnumerable<int> ids)
        : base(sequence)
    {
        _ids = ids?.ToList() ?? throw new ArgumentNullException(nameof(ids));
        if (_ids.Count == 0)
        {
            throw new ArgumentException("Nenhuma pagina para excluir.", nameof(ids));
        }
    }

    public override string Description =>
        _ids.Count == 1 ? "Excluir 1 pagina" : $"Excluir {_ids.Count} paginas";

    public override void Execute() => Sequence.ApplyDelete(_ids);

    public override CommandRecord Serialize() =>
        Record(string.Join(',', _ids), new Payload(_ids));

    private sealed record Payload(IReadOnlyList<int> Ids);
}

/// <summary>Move uma pagina (ou o conjunto selecionado) para outra posicao.</summary>
/// <remarks>
/// <b>Armadilha nº 11 da S15.</b> Com selecao multipla o arrasto move o
/// <b>conjunto</b> mantendo a ordem relativa — nao so o item agarrado. O
/// conjunto e passado pronto: quem decide a ordem relativa e a UI, que ja a tem.
/// </remarks>
public sealed class MovePageCommand : PageCommandBase
{
    private readonly IReadOnlyList<int> _orderedIds;
    private readonly int _targetVisibleIndex;

    public MovePageCommand(PageSequence sequence, IEnumerable<int> orderedIds, int targetVisibleIndex)
        : base(sequence)
    {
        _orderedIds = orderedIds?.ToList() ?? throw new ArgumentNullException(nameof(orderedIds));
        if (_orderedIds.Count == 0)
        {
            throw new ArgumentException("Nenhuma pagina para mover.", nameof(orderedIds));
        }

        _targetVisibleIndex = Math.Max(0, targetVisibleIndex);
    }

    public override string Description =>
        _orderedIds.Count == 1
            ? $"Mover pagina para {_targetVisibleIndex + 1}"
            : $"Mover {_orderedIds.Count} paginas para {_targetVisibleIndex + 1}";

    public override void Execute() => Sequence.ApplyMove(_orderedIds, _targetVisibleIndex);

    public override CommandRecord Serialize() =>
        Record(string.Join(',', _orderedIds), new Payload(_orderedIds, _targetVisibleIndex));

    private sealed record Payload(IReadOnlyList<int> OrderedIds, int TargetVisibleIndex);
}

/// <summary>Duplica uma pagina, inserindo a copia logo depois da original.</summary>
/// <remarks>
/// A copia ganha <b>content stream proprio</b> na gravacao (copy-on-write,
/// armadilha 1 da S15): compartilhar o objeto faria uma edicao de texto numa das
/// copias aparecer nas duas.
/// </remarks>
public sealed class DuplicatePageCommand : PageCommandBase
{
    private readonly int[] _sources;
    private int[] _copies = [];
    private IReadOnlyList<PageEntry>? _after;

    public DuplicatePageCommand(PageSequence sequence, int sourceId) : this(sequence, [sourceId]) { }

    public DuplicatePageCommand(PageSequence sequence, IReadOnlyList<int> sourceIds)
        : base(sequence)
    {
        var selected = sourceIds.ToHashSet();
        _sources = sequence.Visible.Where(page => selected.Contains(page.Id)).Select(page => page.Id).ToArray();
        if (_sources.Length == 0 || _sources.Length != sourceIds.Count)
            throw new ArgumentException("Seleção de páginas inválida.", nameof(sourceIds));
    }

    /// <summary>Id da copia. So tem significado depois de <see cref="Execute"/>.</summary>
    public int NewId => _copies.FirstOrDefault();

    public override string Description => _sources.Length == 1 ? "Duplicar pagina" : $"Duplicar {_sources.Length} páginas";

    public override void Execute()
    {
        if (_after is not null) { Sequence.Restore(_after); return; }
        var position = Sequence.Visible.ToList().FindIndex(page => page.Id == _sources[^1]) + 1;
        _copies = _sources.Select(Sequence.ApplyDuplicate).ToArray();
        if (_copies.Length > 1) Sequence.ApplyMove(_copies, position);
        _after = Sequence.Snapshot();
    }

    public override CommandRecord Serialize() =>
        _sources.Length == 1 ? Record(_sources[0].ToString(CultureInfo.InvariantCulture), new Payload(_sources[0], NewId))
            : Record(string.Join(',', _sources), new { SourceIds = _sources, NewIds = _copies });

    private sealed record Payload(int SourceId, int NewId);
}

/// <summary>Insere uma pagina em branco.</summary>
public sealed class InsertBlankPageCommand : PageCommandBase
{
    private readonly int _afterId;
    private int _newId;
    private IReadOnlyList<PageEntry>? _after;

    public InsertBlankPageCommand(PageSequence sequence, int afterId)
        : base(sequence)
    {
        _afterId = afterId;
    }

    /// <summary>Id da pagina nova. So tem significado depois de <see cref="Execute"/>.</summary>
    public int NewId => _newId;

    public override string Description => "Inserir pagina em branco";

    public override void Execute()
    {
        if (_after is not null) { Sequence.Restore(_after); return; }
        _newId = Sequence.ApplyInsertBlank(_afterId);
        _after = Sequence.Snapshot();
    }

    public override CommandRecord Serialize() =>
        Record(_afterId.ToString(CultureInfo.InvariantCulture), new Payload(_afterId, _newId));

    private sealed record Payload(int AfterId, int NewId);
}

/// <summary>Define ou remove recorte (<c>/CropBox</c>) de páginas selecionadas com suporte a <c>Undo</c>/<c>Redo</c>.</summary>
public sealed class CropPageCommand : PageCommandBase
{
    private readonly IReadOnlyList<int> _ids;
    private readonly PDFStudio.DocumentModel.ModelBounds? _cropBox;

    public CropPageCommand(PageSequence sequence, IEnumerable<int> ids, PDFStudio.DocumentModel.ModelBounds? cropBox)
        : base(sequence)
    {
        _ids = ids?.ToList() ?? throw new ArgumentNullException(nameof(ids));
        if (_ids.Count == 0)
        {
            throw new ArgumentException("Nenhuma pagina para recortar.", nameof(ids));
        }

        _cropBox = cropBox;
    }

    public override string Description =>
        _cropBox is null
            ? $"Restaurar recorte de {_ids.Count} pagina(s)"
            : $"Recortar {_ids.Count} pagina(s)";

    public override void Execute() => Sequence.ApplyCrop(_ids, _cropBox);

    public override CommandRecord Serialize() =>
        Record(string.Join(',', _ids), new Payload(_ids, _cropBox));

    private sealed record Payload(IReadOnlyList<int> Ids, PDFStudio.DocumentModel.ModelBounds? CropBox);
}
