using System.Globalization;

namespace PDFStudio.DocumentModel;

/// <summary>
/// Intervalo de bytes <c>[Start, End)</c> de um operador dentro do content
/// stream <b>ja decodificado</b> identificado por
/// <see cref="TextObject.SourceStreamId"/>.
/// </summary>
/// <remarks>
/// <para>
/// O intervalo cobre os <b>operandos e o operador</b> (por exemplo, do
/// <c>(</c> de <c>(Total) Tj</c> ate o fim do <c>Tj</c>), porque e exatamente
/// isso que a S12 precisa substituir para trocar o texto sem tocar em mais nada.
/// </para>
/// <para>
/// Os deslocamentos sao do stream <b>decodificado</b> (apos FlateDecode etc.).
/// Nao sao offsets do arquivo: a S12 vai reescrever o stream, nao o arquivo
/// comprimido, e e por isso que esta escolha esta documentada aqui.
/// </para>
/// </remarks>
public readonly record struct OperatorRange(long Start, long End)
{
    /// <summary>Intervalo vazio — usado quando o operador nao foi localizado.</summary>
    public static OperatorRange Empty => new(-1, -1);

    public long Length => End - Start;

    public bool IsValid => Start >= 0 && End >= Start;

    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture,
        $"[{Start}..{End})");
}

/// <summary>One invocation of a Form XObject, located in its parent content stream.</summary>
public sealed record FormInvocation(int ObjectNumber, OperatorRange Range, ModelMatrix ParentTransform)
{
    public bool HasStructureParent { get; set; }
    public bool IsOnlyInvocation { get; set; }
    public ModelBounds LocalBounds { get; set; }
    public ModelMatrix FormToPage { get; set; }

    public bool ContainsPageBounds(ModelBounds bounds)
    {
        if (LocalBounds.IsEmpty || !FormToPage.TryInvert(out var inverse)) return false;
        var local = inverse.TransformBounds(bounds);
        return LocalBounds.Contains(local.Left, local.Bottom) && LocalBounds.Contains(local.Right, local.Top);
    }
    public List<OperatorRange> ChildCalls { get; } = [];
    public Dictionary<OperatorRange, string> SilentOperators { get; } = [];
    public bool CanSeparatePaint { get; private set; } = true;
    public int TextShows { get; internal set; }
    public bool HasOtherPaint { get; internal set; }

    public void RecordOperator(string op, OperatorRange range)
    {
        switch (op)
        {
            case "Do": ChildCalls.Add(range); break;
            case "Tj": case "TJ": case "'": case "\"": TextShows++; break;
            case "S": case "s": case "f": case "F": case "f*": case "B": case "B*": case "b": case "b*":
                HasOtherPaint = true; SilentOperators[range] = "n\n"; break;
            case "sh": HasOtherPaint = true; SilentOperators[range] = ""; break;
            case "BI": case "ID": HasOtherPaint = true; break;
            case "PS": HasOtherPaint = true; CanSeparatePaint = false; break;
        }
    }

    public void RecordText(OperatorRange range, string? replacement)
    {
        if (replacement is null) CanSeparatePaint = false;
        else SilentOperators[range] = replacement;
    }
}
