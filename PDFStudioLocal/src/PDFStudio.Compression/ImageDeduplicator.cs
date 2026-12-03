using PDFStudio.Security;
using System.Security.Cryptography;
using System.Text;
using PDFStudio.DocumentModel;
using UglyToad.PdfPig;

namespace PDFStudio.Compression;

/// <summary>
/// Um grupo de imagens cujos pixels são <b>iguais</b> — confirmado por bytes,
/// não por dimensão.
/// </summary>
/// <param name="Hash">Assinatura dos pixels ( mesma para todas do grupo).</param>
/// <param name="Width">Largura em amostras.</param>
/// <param name="Height">Altura em amostras.</param>
/// <param name="Ids">Ids das imagens, na ordem em que aparecem.</param>
/// <param name="BytesEach">Tamanho do stream de uma imagem do grupo.</param>
public sealed record DuplicateGroup(
    string Hash,
    int Width,
    int Height,
    IReadOnlyList<string> Ids,
    long BytesEach)
{
    /// <summary>
    /// O que a deduplicação devolve: uma imagem fica, as outras saem.
    /// </summary>
    public long BytesSaved => (Ids.Count - 1) * BytesEach;
}

/// <summary>
/// Uma duplicata que passa a apontar para o XObject que ficou.
/// </summary>
/// <param name="DuplicateId">A imagem redundante.</param>
/// <param name="SurvivorId">A imagem que fica.</param>
/// <param name="Operator">
/// Bytes que entram no lugar do <c>Do</c> da duplicata.
/// </param>
/// <param name="ShrinkSource">
/// Se o XObject abandonado pode ser reduzido a um pixel sem risco.
/// </param>
/// <remarks>
/// <b>Redirecionar o <c>Do</c> não basta para o arquivo encolher.</b> O nome
/// continua no dicionário de recursos da página (<c>/Im2 6 0 R</c>), portanto o
/// stream abandonado <b>não vira órfão</b> e a compactação o mantém. Para o
/// ganho aparecer, o XObject precisa perder os bytes — e isso só é seguro se
/// ele for desenhado uma única vez, senão outro <c>Do</c> passaria a mostrar o
/// pixel solitário.
/// </remarks>
public sealed record DuplicateRedirect(
    string DuplicateId, string SurvivorId, byte[] Operator, bool ShrinkSource);

/// <summary>
/// O que a deduplicação decidiu.
/// </summary>
/// <param name="Groups">Grupos confirmados por bytes.</param>
/// <param name="Redirects">Redirecionamentos que a gravação vai aplicar.</param>
/// <param name="Skipped">Por que cada imagem não entrou, quando não entrou.</param>
public sealed record DeduplicationPlan(
    IReadOnlyList<DuplicateGroup> Groups,
    IReadOnlyList<DuplicateRedirect> Redirects,
    IReadOnlyList<(string Id, string Motivo)> Skipped)
{
    /// <summary>Total que os grupos redundantes ocupam.</summary>
    public long BytesSaved => Groups.Sum(g => g.BytesSaved);
}

/// <summary>
/// Confirma duplicatas por bytes e decide quais podem ser redirecionadas.
/// </summary>
public interface IImageDeduplicator
{
    /// <summary>
    /// Confirma os grupos candidatos lendo os pixels e assinando o conteúdo.
    /// </summary>
    DeduplicationPlan Analyze(
        string pdfPath,
        IReadOnlyList<DuplicateImageGroup> candidates,
        IReadOnlyList<PageModel> pages);
}

/// <inheritdoc cref="IImageDeduplicator"/>
/// <remarks>
/// <b>Por que assinar os pixels e não o stream:</b> a mesma foto pode estar
/// gravada com codecs diferentes (uma em JPEG, outra em Flate) ou com
/// dicionários diferentes — o stream seria diferente, mas o conteúdo é o mesmo
/// e a deduplicação continua válida. Comparar o stream perderia esses casos.
/// <para>
/// <b>O redirecionamento só vale dentro do mesmo content stream.</b> O nome do
/// recurso (<c>/Im1</c>) é resolvido no dicionário de recursos de quem desenha.
/// Redirecionar a <c>/Im1</c> de outra página apontaria para um nome que pode
/// não existir lá — ou pior, existir e ser <b>outra</b> imagem. Daí a condição
/// de igualdade de <c>SourceStreamId</c>.
/// </para>
/// </remarks>
public sealed class ImageDeduplicator : IImageDeduplicator
{
    private readonly IImagePixelReader _reader;

    public ImageDeduplicator()
        : this(new ImagePixelReader())
    {
    }

    public ImageDeduplicator(IImagePixelReader reader) => _reader = reader;

    /// <inheritdoc />
    public DeduplicationPlan Analyze(
        string pdfPath,
        IReadOnlyList<DuplicateImageGroup> candidates,
        IReadOnlyList<PageModel> pages)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(pages);

        var grupos = new List<DuplicateGroup>();
        var redirects = new List<DuplicateRedirect>();
        var skipped = new List<(string, string)>();

        if (candidates.Count == 0)
        {
            return new DeduplicationPlan(grupos, redirects, skipped);
        }

        var porId = pages.SelectMany(p => p.ImageObjects).ToDictionary(i => i.Id);

        using var pdfStream = File.OpenRead(pdfPath);
        using var document = PdfDocument.Open(pdfStream, PdfReadOptions.Create());

        foreach (var candidate in candidates)
        {
            var assinaturas = new Dictionary<string, List<ImageObject>>(StringComparer.Ordinal);

            foreach (var id in candidate.MemberIds)
            {
                if (!porId.TryGetValue(id, out var image))
                {
                    skipped.Add((id, "imagem não está mais no modelo."));
                    continue;
                }

                // O mesmo XObject desenhado duas vezes já é compartilhado: não
                // há o que deduplicar, e redirecionar não mudaria nada.
                if (assinaturas.Values.Any(v => v.Any(o => MesmoXObject(o, image))))
                {
                    skipped.Add((id, "já é o mesmo XObject de outra imagem do grupo."));
                    continue;
                }

                var pixels = _reader.Read(document, image);
                if (!pixels.CanRead || pixels.Rgb is not { } rgb)
                {
                    skipped.Add((id, pixels.Reason ?? "não foi possível ler os pixels."));
                    continue;
                }

                var hash = Assinar(rgb, pixels.Width, pixels.Height);
                if (!assinaturas.TryGetValue(hash, out var lista))
                {
                    lista = [];
                    assinaturas[hash] = lista;
                }

                lista.Add(image);
            }

            foreach (var (hash, imagens) in assinaturas)
            {
                if (imagens.Count < 2)
                {
                    continue;
                }

                var primeira = imagens[0];
                var grupo = new DuplicateGroup(
                    hash,
                    candidate.WidthInSamples,
                    candidate.HeightInSamples,
                    imagens.Select(i => i.Id).ToList(),
                    TamanhoDoStream(document, primeira));

                grupos.Add(grupo);

                var sobrevivente = primeira;
                var todas = pages.SelectMany(p => p.ImageObjects).ToList();

                foreach (var duplicata in imagens.Skip(1))
                {
                    var (pode, motivo) = PodeRedirecionar(sobrevivente, duplicata);
                    if (!pode)
                    {
                        skipped.Add((duplicata.Id, motivo!));
                        continue;
                    }

                    // Quantas vezes o XObject abandonado e desenhado no
                    // documento inteiro (nao so nesta pagina): se for mais de
                    // uma, reduzir o stream apareceria em outro lugar.
                    var desenhos = todas.Count(o =>
                        o.XObjectObjectNumber > 0 &&
                        o.XObjectObjectNumber == duplicata.XObjectObjectNumber);

                    redirects.Add(new DuplicateRedirect(
                        duplicata.Id,
                        sobrevivente.Id,
                        OperatorDe(sobrevivente),
                        ShrinkSource: desenhos == 1));
                }
            }
        }

        return new DeduplicationPlan(grupos, redirects, skipped);
    }

    /// <summary>
    /// Se a duplicata pode apontar para o sobrevivente.
    /// </summary>
    private static (bool Pode, string? Motivo) PodeRedirecionar(
        ImageObject sobrevivente, ImageObject duplicata)
    {
        if (!duplicata.Range.IsValid)
        {
            return (false, "o operador Do não foi localizado no content stream.");
        }

        if (string.IsNullOrEmpty(sobrevivente.ResourceName))
        {
            return (false, "a imagem que fica não tem nome de recurso conhecido.");
        }

        // Mesmo content stream = mesmo dicionário de recursos. É o que torna o
        // nome do sobrevivente resolvível no lugar da duplicata.
        if (!string.Equals(
                sobrevivente.SourceStreamId, duplicata.SourceStreamId, StringComparison.Ordinal))
        {
            return (false,
                "está em outro content stream: o nome do recurso pode não " +
                "existir lá (ou ser outra imagem).");
        }

        if (duplicata.InsideFormXObject || sobrevivente.InsideFormXObject)
        {
            return (false,
                "está dentro de um Form XObject compartilhado: redirecionar " +
                "mudaria todas as páginas que o invocam.");
        }

        if (duplicata.IsInline)
        {
            return (false, "é inline (BI/ID/EI): não há operador Do para trocar.");
        }

        return (true, null);
    }

    /// <summary>
    /// Os bytes do <c>Do</c> do sobrevivente, no formato que o content stream
    /// usava.
    /// </summary>
    /// <remarks>
    /// <b>A barra é nossa, não do modelo.</b> <c>ResourceName</c> vem como
    /// <c>Im1</c> — o writer da S14b monta <c>'/' + ResourceName</c> quando
    /// desenha. Escrever <c>Im1 Do</c> sem a barra grava um operador inválido,
    /// e o arquivo continua abrindo: o conteúdo simplesmente não aparece.
    /// </remarks>
    private static byte[] OperatorDe(ImageObject sobrevivente)
    {
        var nome = sobrevivente.ResourceName!;
        if (!nome.StartsWith('/'))
        {
            nome = "/" + nome;
        }

        return Encoding.Latin1.GetBytes($"{nome} Do\n");
    }

    private static bool MesmoXObject(ImageObject a, ImageObject b) =>
        a.XObjectObjectNumber > 0 &&
        a.XObjectObjectNumber == b.XObjectObjectNumber;

    /// <summary>
    /// Assina os pixels. Incremental para não copiar o buffer inteiro só para
    /// concatenar largura e altura.
    /// </summary>
    private static string Assinar(byte[] rgb, int width, int height)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        var cabecalho = new byte[8];
        BitConverter.TryWriteBytes(cabecalho.AsSpan(0, 4), width);
        BitConverter.TryWriteBytes(cabecalho.AsSpan(4, 4), height);

        sha.AppendData(cabecalho);
        sha.AppendData(rgb);

        return Convert.ToHexString(sha.GetHashAndReset());
    }

    private static long TamanhoDoStream(PdfDocument document, ImageObject image)
    {
        if (image.PageIndex < 0 || image.PageIndex >= document.NumberOfPages)
        {
            return 0;
        }

        var imagens = document.GetPage(image.PageIndex + 1).GetImages().ToList();
        return image.ImageIndex >= 0 && image.ImageIndex < imagens.Count
            ? imagens[image.ImageIndex].RawMemory.Length
            : 0;
    }
}
