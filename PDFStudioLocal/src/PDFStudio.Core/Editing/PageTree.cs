namespace PDFStudio.Core.Editing;

/// <summary>
/// Acesso somente-leitura aos objetos do PDF, indexados por numero.
/// </summary>
/// <remarks>
/// <b>S15.</b> A leitura da arvore de paginas nao precisa saber de xref, nem de
/// offset, nem de <c>/Prev</c> — so precisa do dicionario de um objeto. Essa e a
/// unica dependencia que o leitor tem, e e injetada para que o teste possa
/// montar uma arvore sem um arquivo real.
/// </remarks>
public interface IPdfObjectReader
{
    /// <summary>Texto do dicionario do objeto (<c>&lt;&lt; ... &gt;&gt;</c>), ou nulo.</summary>
    string? DictionaryOf(int objectNumber);

    /// <summary>Read an indirect PDF value, including an array of annotation references.</summary>
    string? ObjectBodyOf(int objectNumber) => DictionaryOf(objectNumber);

    /// <summary>
    /// Dicionario e bytes <b>crus</b> (como estao no arquivo, com o filtro
    /// aplicado) do stream de um objeto, ou nulo se nao for stream.
    /// </summary>
    (string Dictionary, byte[] Data)? RawStreamOf(int objectNumber);
}

/// <summary>Um no interior da arvore (<c>/Type /Pages</c>).</summary>
public sealed class PagesNodeInfo
{
    public required int ObjectNumber { get; init; }

    /// <summary>Numero do objeto do <c>/Parent</c>; <c>-1</c> no no raiz.</summary>
    public required int ParentObjectNumber { get; init; }

    /// <summary>Numeros de objeto dos filhos, na ordem do <c>/Kids</c>.</summary>
    public required List<int> Kids { get; init; }

    /// <summary><c>/Count</c> declarado (total de folhas abaixo deste no).</summary>
    public required int Count { get; init; }

    /// <summary>Dicionario como esta no arquivo (usado para remontar o objeto).</summary>
    public required string Dictionary { get; init; }

    /// <summary>
    /// <c>/Rotate</c> declarado <b>neste no</b>. Fora do padrao (a especificacao
    /// diz que <c>/Rotate</c> e atributo de pagina), mas produtores reais o
    /// colocam em <c>/Pages</c> para valer para as filhas — lemos e respeitamos.
    /// </summary>
    public int? Rotate { get; init; }
}

/// <summary>Uma folha da arvore (<c>/Type /Page</c>).</summary>
public sealed class PageNodeInfo
{
    public required int ObjectNumber { get; init; }
    public required int ParentObjectNumber { get; init; }
    public required string Dictionary { get; init; }
    public int? Rotate { get; init; }

    /// <summary>Objetos do <c>/Contents</c> (um, ou varios quando e array).</summary>
    public required List<int> ContentObjectNumbers { get; init; }

    /// <summary>A pagina declara <c>/Annots</c> (a duplicata tem de clonar).</summary>
    public required bool HasAnnots { get; init; }
}

/// <summary>
/// A arvore de paginas do documento: nos interiores, folhas e a ordem de leitura.
/// </summary>
public sealed class PdfPageTree
{
    public required int RootObjectNumber { get; init; }
    public required IReadOnlyDictionary<int, PagesNodeInfo> Interior { get; init; }
    public required IReadOnlyDictionary<int, PageNodeInfo> Leaves { get; init; }

    /// <summary>Numeros de objeto das paginas, na ordem em que o leitor as ve.</summary>
    public required IReadOnlyList<int> PageOrder { get; init; }

    public int PageCount => PageOrder.Count;

    /// <summary>A pagina na posicao <paramref name="index"/> da ordem de leitura.</summary>
    public PageNodeInfo PageAt(int index) => Leaves[PageOrder[index]];

    /// <summary>
    /// Rotacao efetiva da pagina: a propria, senao a do ancestral mais proximo,
    /// senao 0.
    /// </summary>
    /// <remarks>
    /// <b>Armadilha nº 16 da S15.</b> A escrita vai sempre na <b>pagina</b>, nunca
    /// no ancestral — gravar no <c>/Pages</c> mudaria a rotacao de paginas que o
    /// usuario nao pediu para girar.
    /// </remarks>
    public int EffectiveRotation(int pageObjectNumber)
    {
        var node = Leaves[pageObjectNumber];
        if (node.Rotate is { } own)
        {
            return own;
        }

        var parent = node.ParentObjectNumber;
        var guard = 0;
        while (parent > 0 && Interior.TryGetValue(parent, out var interior) && guard++ < 64)
        {
            if (interior.Rotate is { } inherited)
            {
                return inherited;
            }

            parent = interior.ParentObjectNumber;
        }

        return 0;
    }

    /// <summary>
    /// Le a arvore a partir do no <c>/Pages</c> raiz.
    /// </summary>
    /// <remarks>
    /// A varredura e em profundidade e <b>iterativa por fila</b>: uma arvore
    /// aninhada por recursao estouraria a pilha num documento grande o bastante,
    /// e o teste de 500 paginas existe exatamente para isso.
    /// </remarks>
    public static PdfPageTree Read(int rootObjectNumber, IPdfObjectReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);

        var interior = new Dictionary<int, PagesNodeInfo>();
        var leaves = new Dictionary<int, PageNodeInfo>();
        var order = new List<int>();
        var pending = new Queue<(int objectNumber, int parent)>();
        pending.Enqueue((rootObjectNumber, -1));

        var guard = 0;
        while (pending.Count > 0)
        {
            if (guard++ > 1 << 20)
            {
                throw new InvalidDataException("Arvore de paginas ciclica ou excessivamente grande.");
            }

            var (objectNumber, parent) = pending.Dequeue();
            if (objectNumber <= 0 || interior.ContainsKey(objectNumber) || leaves.ContainsKey(objectNumber))
            {
                continue;
            }

            var dict = reader.DictionaryOf(objectNumber);
            if (dict is null)
            {
                continue;
            }

            if (IsPageNode(dict))
            {
                leaves[objectNumber] = new PageNodeInfo
                {
                    ObjectNumber = objectNumber,
                    ParentObjectNumber = parent,
                    Dictionary = dict,
                    Rotate = ReadInt(dict, "/Rotate"),
                    ContentObjectNumbers = ReadReferences(dict, "Contents"),
                    HasAnnots = PdfDictionaryText.FindTopLevelKey(dict, "Annots") >= 0,
                };
                order.Add(objectNumber);
                continue;
            }

            var kids = ReadReferences(dict, "Kids");
            interior[objectNumber] = new PagesNodeInfo
            {
                ObjectNumber = objectNumber,
                ParentObjectNumber = parent,
                Kids = kids,
                Count = ReadInt(dict, "/Count") ?? kids.Count,
                Dictionary = dict,
                Rotate = ReadInt(dict, "/Rotate"),
            };

            foreach (var kid in kids)
            {
                pending.Enqueue((kid, objectNumber));
            }
        }

        return new PdfPageTree
        {
            RootObjectNumber = rootObjectNumber,
            Interior = interior,
            Leaves = leaves,
            PageOrder = order,
        };
    }

    private static bool IsPageNode(string dict) =>
        PdfDictionaryText.FindTopLevelKey(dict, "Kids") < 0;

    internal static int? ReadInt(string dict, string key)
    {
        // FindTopLevelKey ja devolve a posicao logo DEPOIS do nome da chave —
        // somar key.Length aqui atrasaria a leitura para dentro do valor e o
        // numero nunca seria encontrado (medido: /Count saia 0 em todo arquivo).
        var i = PdfDictionaryText.FindTopLevelKey(dict, key.TrimStart('/'));
        if (i < 0)
        {
            return null;
        }

        i = PdfDictionaryText.SkipWhitespace(dict, i);
        var sign = 1;
        if (i < dict.Length && (dict[i] == '-' || dict[i] == '+'))
        {
            sign = dict[i] == '-' ? -1 : 1;
            i++;
        }

        var start = i;
        while (i < dict.Length && dict[i] >= '0' && dict[i] <= '9') i++;
        return i == start
            ? null
            : sign * int.Parse(dict[start..i], System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Le um array de referencias (<c>[3 0 R 4 0 R]</c>) de uma chave de dicionario.
    /// </summary>
    /// <remarks>
    /// Um <c>/Contents</c> ou <c>/Kids</c> <b>direto</b> (sem referencia indireta)
    /// tambem e valido em PDF; nesse caso nao ha numero de objeto e a entrada e
    /// ignorada — o writer nao pode redefinir o que nao e indireto.
    /// </remarks>
    internal static List<int> ReadReferences(string dict, string key)
    {
        var result = new List<int>();
        var i = PdfDictionaryText.FindTopLevelKey(dict, key.TrimStart('/'));
        if (i < 0)
        {
            return result;
        }

        i = PdfDictionaryText.SkipWhitespace(dict, i);

        // /Contents e /Kids admitem valor unico sem array ("8 0 R"), nao so
        // "[8 0 R]". Tratar so o array deixava TODA pagina de stream unico sem
        // content stream — e a duplicata sairia sem o que copiar.
        if (i >= dict.Length || dict[i] != '[')
        {
            TryReadReference(dict, ref i, result);
            return result;
        }

        i++;
        while (i < dict.Length && dict[i] != ']')
        {
            i = PdfDictionaryText.SkipWhitespace(dict, i);
            if (i >= dict.Length || dict[i] == ']')
            {
                break;
            }

            if (dict[i] == 'R')
            {
                i++;
                continue;
            }

            if (!TryReadReference(dict, ref i, result))
            {
                // Nao e numero nem referencia (nome, dicionario aninhado).
                i = PdfDictionaryText.SkipValue(dict, i);
            }
        }

        return result;
    }

    /// <summary>
    /// Tenta ler <c>N G R</c> a partir de <paramref name="i"/>. Devolve falso e
    /// nao avanca quando ali nao ha uma referencia.
    /// </summary>
    private static bool TryReadReference(string dict, ref int i, List<int> result)
    {
        var start = i;
        while (i < dict.Length && dict[i] >= '0' && dict[i] <= '9') i++;
        if (i == start)
        {
            return false;
        }

        var number = int.Parse(dict[start..i], System.Globalization.CultureInfo.InvariantCulture);
        var generation = i;
        i = PdfDictionaryText.SkipWhitespace(dict, i);
        var genStart = i;
        while (i < dict.Length && dict[i] >= '0' && dict[i] <= '9') i++;
        if (i == genStart)
        {
            i = generation;
            return false;
        }

        i = PdfDictionaryText.SkipWhitespace(dict, i);
        if (i >= dict.Length || dict[i] != 'R')
        {
            i = generation;
            return false;
        }

        i++;
        result.Add(number);
        return true;
    }
}
