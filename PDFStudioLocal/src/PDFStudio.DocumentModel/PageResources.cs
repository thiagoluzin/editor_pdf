namespace PDFStudio.DocumentModel;

/// <summary>Um XObject declarado em <c>/Resources /XObject</c>.</summary>
/// <param name="ResourceName">Nome sem a barra, como usado em <c>Do</c>.</param>
/// <param name="Subtype">Valor de <c>/Subtype</c>: <c>Form</c>, <c>Image</c>, <c>PS</c>.</param>
/// <param name="ObjectNumber">Numero do objeto indireto (0 quando o XObject e direto).</param>
/// <param name="Generation">Geracao do objeto indireto.</param>
/// <remarks>
/// O numero do objeto indireto fica aqui, e nao so o texto da referencia,
/// porque a varredura precisa <b>resolver</b> o XObject para entrar no stream
/// dele (<c>Do</c> -&gt; Form XObject e a armadilha nº 1 da S07). A S12 tambem
/// vai precisar do numero para reescrever o objeto.
/// </remarks>
public sealed record XObjectInfo(string ResourceName, string Subtype, long ObjectNumber, int Generation)
{
    /// <summary>Referencia indireta (<c>5 0 R</c>) ou <c>null</c> quando o XObject e direto.</summary>
    public string? Reference => ObjectNumber > 0 ? $"{ObjectNumber} {Generation} R" : null;

    /// <summary>Form XObject: conteudo desenhavel que precisa ser percorrido.</summary>
    public bool IsForm => string.Equals(Subtype, "Form", StringComparison.Ordinal);

    /// <summary>Imagem XObject.</summary>
    public bool IsImage => string.Equals(Subtype, "Image", StringComparison.Ordinal);
}

/// <summary>
/// Recursos efetivos de uma pagina (ou de um Form XObject), ja com a heranca de
/// <c>/Pages</c> resolvida.
/// </summary>
/// <remarks>
/// As chaves sao os nomes <b>sem a barra</b> (<c>F1</c>), que e como o
/// <c>NameToken</c> do PdfPig entrega o operando de <c>Tf</c> e <c>Do</c>.
/// A heranca e obrigatoria: em <c>hard-07</c> a pagina nao tem
/// <c>/Resources</c> nenhum e a fonte mora no dicionario <c>/Pages</c> pai.
/// </remarks>
public sealed class PageResources
{
    public static PageResources Empty { get; } = new();

    /// <summary>Fontes por nome de recurso.</summary>
    public IReadOnlyDictionary<string, FontInfo> Fonts { get; init; } =
        new Dictionary<string, FontInfo>(StringComparer.Ordinal);

    /// <summary>XObjects por nome de recurso.</summary>
    public IReadOnlyDictionary<string, XObjectInfo> XObjects { get; init; } =
        new Dictionary<string, XObjectInfo>(StringComparer.Ordinal);

    /// <summary>Verdadeiro quando o <c>/Resources</c> veio de um <c>/Pages</c> ancestral.</summary>
    public bool InheritedFromParent { get; init; }

    /// <summary>Quantos niveis de <c>/Parent</c> foram percorridos ate achar os recursos.</summary>
    public int InheritanceDepth { get; init; }

    public FontInfo? FindFont(string? resourceName) =>
        resourceName is not null && Fonts.TryGetValue(Normalize(resourceName), out var font) ? font : null;

    public XObjectInfo? FindXObject(string? resourceName) =>
        resourceName is not null && XObjects.TryGetValue(Normalize(resourceName), out var xobject) ? xobject : null;

    /// <summary>Aceita tanto <c>/F1</c> quanto <c>F1</c>.</summary>
    public static string Normalize(string name) =>
        name.StartsWith('/') ? name[1..] : name;

    public override string ToString() =>
        $"{Fonts.Count} fonte(s), {XObjects.Count} XObject(s){(InheritedFromParent ? ", herdados" : string.Empty)}";
}
