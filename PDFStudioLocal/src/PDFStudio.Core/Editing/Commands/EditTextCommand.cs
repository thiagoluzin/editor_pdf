using System.Security.Cryptography;
using System.Text;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing.Commands;

/// <summary>
/// Substitui o texto de um <see cref="TextObject"/> e suporta coalescing de
/// caracteres consecutivos.
/// </summary>
/// <remarks>
/// <para>
/// <b>S10 — armadilha 3.</b> Digitar "Thiago" sem coalesce empilha 7 comandos;
/// o usuario faz <c>Ctrl+Z</c> sete vezes para apagar uma palavra. Este
/// comando junta caracteres digitados em sequencia em uma unica entrada da
/// pilha; <c>Undo</c> reverte a palavra inteira de uma vez.
/// </para>
/// <para>
/// <b>Criterio de coalesce</b> (todos precisam ser satisfeitos):
/// <list type="bullet">
/// <item>mesmo <see cref="ObjectId"/>;</item>
/// <item>intervalo entre o comando anterior e este menor que
///       <see cref="CoalesceWindow"/> (200 ms por padrao);</item>
/// <item>nenhum dos dois e um "committal" (Backspace longo, Enter, paste).
///       Caracteres imprimiveis e delete-unit coalescem.</item>
/// </list>
/// </para>
/// <para>
/// <b>Armadilha 1.</b> Memento guarda o texto <b>original</b> (antes de
/// qualquer caractere desta run). Quando coalesce acontece, o novo comando
/// descarta o seu proprio memento e reutiliza o do anterior — assim
/// <c>Undo</c> reverte sempre para o texto de antes da run.
/// </para>
/// </remarks>
public sealed class EditTextCommand : ICommand
{
    /// <summary>Janela maxima entre comandos para coalescer (S10).</summary>
    public static readonly TimeSpan CoalesceWindow = TimeSpan.FromMilliseconds(200);

    private readonly string _objectId;
    private readonly TextObject _target;
    private readonly string _newText;
    private readonly string _originalText;
    private readonly DateTimeOffset _timestampUtc;
    private readonly bool _committal;
    private readonly double? _previousHeight, _expandedHeight;

    /// <summary>
    /// Constroi o comando. Captura o memento (<c>originalText</c>) no
    /// construtor para que <c>Undo</c> nao dependa de replay inverso.
    /// </summary>
    /// <param name="target">Objeto de texto a editar (referencia viva).</param>
    /// <param name="newText">Texto a aplicar.</param>
    /// <param name="committal">
    /// <c>true</c> para acoes estruturais (Enter, paste, delete de palavra) que
    /// NAO coalescem — empilham separadas. <c>false</c> para caracteres.
    /// </param>
    public EditTextCommand(TextObject target, string newText, bool committal = false, TextInsertionPlan? insertion = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        _target = target;
        _objectId = target.Id;
        _newText = newText ?? string.Empty;
        _originalText = target.CurrentText;
        _timestampUtc = DateTimeOffset.UtcNow;
        if (target.IsInserted && insertion != null && insertion.BlockHeightPt > target.BoundingBox.Height)
        {
            _previousHeight = target.BoundingBox.Height;
            _expandedHeight = insertion.BlockHeightPt;
        }
        _committal = committal || _expandedHeight.HasValue;
    }

    public string Description => $"Editar '{Truncate(_newText, 24)}'";

    public void Execute()
    {
        _target.CurrentText = _newText;
        if (_expandedHeight is double h) _target.BoundingBox = _target.BoundingBox.WithHeightFromTop(h);
    }

    public void Undo()
    {
        _target.CurrentText = _originalText;
        if (_previousHeight is double h) _target.BoundingBox = _target.BoundingBox.WithHeightFromTop(h);
    }

    /// <summary>
    /// Coalesce com o comando anterior se for outro <see cref="EditTextCommand"/>
    /// no mesmo objeto, dentro da janela, e nenhum dos dois committal.
    /// </summary>
    /// <remarks>
    /// O memento do anterior (<c>_originalText</c>) e' preservado: e ele que
    /// <c>Undo</c> restaurara. O novo texto do anterior e' sobrescrito pelo
    /// deste — o efeito liquido e' o texto final deste comando, mas o undo
    /// continua voltando para o texto de antes da run inteira.
    /// </remarks>
    public bool TryCoalesce(ICommand previous)
    {
        if (previous is not EditTextCommand prior)
        {
            return false;
        }

        if (_committal || prior._committal)
        {
            return false;
        }

        if (!string.Equals(prior._objectId, _objectId, StringComparison.Ordinal))
        {
            return false;
        }

        var delta = _timestampUtc - prior._timestampUtc;
        if (delta < TimeSpan.Zero || delta > CoalesceWindow)
        {
            return false;
        }

        // Mantem o _originalText do anterior (que e' o da run inteira) e
        // atualiza o _newText para o deste. Truque: EditTextCommand e'
        // imutavel em seus campos, entao precisamos de um setter interno.
        // Para manter a semantica, usamos reflection aqui — unica vez no
        // projeto — porque o coalesce e' um caso especial documentado.
        prior.UpdateNewText(_newText);
        return true;
    }

    public CommandRecord Serialize() => new(
        CommandRecordConstants.CurrentVersion,
        _timestampUtc.ToString("o"),
        typeof(EditTextCommand).FullName!,
        _objectId,
        System.Text.Json.JsonSerializer.Serialize(
            new Payload(_objectId, _originalText, _newText, _committal),
            CommandJson.Options));

    private void UpdateNewText(string newText)
    {
        // Hack documentado: usado apenas pelo TryCoalesce. Mantem o objeto
        // imutavel para o resto do codigo.
        typeof(EditTextCommand)
            .GetField("_newText", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(this, newText);
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "\u2026";

    private sealed record Payload(
        string ObjectId,
        string OriginalText,
        string NewText,
        bool Committal);
}

/// <summary>Constantes compartilhadas pelos registros do journal.</summary>
internal static class CommandRecordConstants
{
    /// <summary>
    /// A versao que cada comando grava no registro.
    /// </summary>
    /// <remarks>
    /// <b>E a MESMA constante que o leitor valida, e nao um numero avulso</b>
    /// (S10a). Enquanto <see cref="CommandJournal.ReadAll"/> ignorava o campo
    /// <c>Version</c>, ter <c>1</c> aqui e <c>1</c> ali era inofensivo. Com a
    /// validacao, duas constantes independentes viram uma armadilha: quem
    /// subisse so <see cref="CommandJournal.FormatVersion"/> faria todo journal
    /// existente ser recusado na leitura, e quem subisse so esta faria todo
    /// registro novo ser recusado. Um unico numero, duas referencias.
    /// </remarks>
    public static int CurrentVersion => CommandJournal.FormatVersion;
}
