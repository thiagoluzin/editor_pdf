using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;

namespace PDFStudio.Compression;

/// <summary>
/// O resultado de uma compressão que chegou até o arquivo.
/// </summary>
/// <param name="Profile">Perfil pedido.</param>
/// <param name="OutputPath">Arquivo gravado (sempre existe ao retornar).</param>
/// <param name="FileBytesBefore">Tamanho do arquivo antes.</param>
/// <param name="FileBytesAfter">Tamanho do arquivo depois.</param>
/// <param name="StreamBytesBefore">Soma dos streams de imagem antes.</param>
/// <param name="StreamBytesAfter">Soma dos streams de imagem depois.</param>
/// <param name="ImagesResampled">Quantas imagens realmente foram reamostradas.</param>
/// <param name="Skipped">Imagens não mexidas, cada uma com o motivo.</param>
/// <param name="Compacted">Se o arquivo foi reescrito pelo qpdf no final.</param>
/// <param name="CompactionNote">
/// Por que não compactou, quando foi pedido e não compactou.
/// </param>
public sealed record CompressionResult(
    CompressionProfile Profile,
    string OutputPath,
    long FileBytesBefore,
    long FileBytesAfter,
    long StreamBytesBefore,
    long StreamBytesAfter,
    int ImagesResampled,
    IReadOnlyList<(string Id, string Motivo)> Skipped,
    bool Compacted,
    string? CompactionNote,
    int DuplicatesRemoved = 0,
    long DuplicateBytesSaved = 0)
{
    /// <summary>Bytes economizados no arquivo (negativo se cresceu).</summary>
    public long FileBytesSaved => FileBytesBefore - FileBytesAfter;

    /// <summary>Bytes economizados nos streams de imagem reamostrados.</summary>
    public long StreamBytesSaved => StreamBytesBefore - StreamBytesAfter;

    /// <summary>
    /// Fração economizada, de 0 a 1.
    /// </summary>
    /// <remarks>
    /// Zero quando não havia nada a medir, e <b>não</b> negativo quando o
    /// arquivo cresceu: crescer é um resultado legítimo (reamostrar acrescenta
    /// uma revisão incremental), e devolver número negativo aqui faria a UI
    /// mostrar "economia negativa" como se fosse um desconto.
    /// </remarks>
    public double FileReductionRatio =>
        FileBytesBefore <= 0 ? 0.0 : Math.Max(0.0, (double)FileBytesSaved / FileBytesBefore);
}

/// <summary>
/// Comprime um PDF: reamostra as imagens que compensam e grava o resultado.
/// </summary>
public interface ICompressionWriter
{
    /// <summary>
    /// Prepara e grava. O <paramref name="outputPath"/> existe ao retornar,
    /// mesmo quando nada foi reamostrado.
    /// </summary>
    /// <param name="sourcePath">PDF de origem (nunca é modificado).</param>
    /// <param name="outputPath">Arquivo de saída.</param>
    /// <param name="pages">Modelo das páginas.</param>
    /// <param name="profile">Perfil de qualidade.</param>
    /// <param name="tempDirectory">Diretório temporário (opcional).</param>
    /// <param name="compact">
    /// Reescrever o arquivo no final, descartando os objetos órfãos que a
    /// atualização incremental deixa para trás. <b>Sem isso o arquivo
    /// cresce</b> — veja os comentários no corpo do método.
    /// </param>
    /// <param name="compactor">Compactador (o padrão usa o qpdf).</param>
    /// <param name="compactionOptions">Ajustes da compactação.</param>
    CompressionResult Write(
        string sourcePath,
        string outputPath,
        IReadOnlyList<PageModel> pages,
        CompressionProfile profile,
        string? tempDirectory = null,
        bool compact = false,
        IPdfCompactor? compactor = null,
        CompactionOptions? compactionOptions = null,
        bool dedupe = true,
        IImageDeduplicator? deduplicator = null);
}

/// <inheritdoc cref="ICompressionWriter"/>
public sealed class CompressionWriter : ICompressionWriter
{
    private readonly ICompressionPipeline _pipeline;

    public CompressionWriter()
        : this(new CompressionPipeline())
    {
    }

    public CompressionWriter(ICompressionPipeline pipeline) => _pipeline = pipeline;

    /// <inheritdoc />
    public CompressionResult Write(
        string sourcePath,
        string outputPath,
        IReadOnlyList<PageModel> pages,
        CompressionProfile profile,
        string? tempDirectory = null,
        bool compact = false,
        IPdfCompactor? compactor = null,
        CompactionOptions? compactionOptions = null,
        bool dedupe = true,
        IImageDeduplicator? deduplicator = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(pages);

        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("O PDF de origem não existe.", sourcePath);
        }

        var donoDoTemp = tempDirectory is null;
        var temp = tempDirectory ?? Path.Combine(
            Path.GetTempPath(), $"pdfstudio-compress-{Guid.NewGuid():N}");

        var fileBefore = new FileInfo(sourcePath).Length;

        try
        {
            var staging = _pipeline.Stage(sourcePath, pages, profile, temp);

            // Por id: o plano de decisão e as páginas são coleções distintas, e
            // casar por posição aqui trocaria uma imagem por outra.
            var porId = pages.SelectMany(p => p.ImageObjects).ToDictionary(i => i.Id);

            var plans = new List<TextEditPlan>();
            var skipped = new List<(string, string)>(staging.Skipped);

            // Deduplicar vem ANTES de reamostrar: uma imagem que vai apontar
            // para outra tem o XObject abandonado, entao reamostrar os pixels
            // dela seria trabalho e bytes jogados fora.
            var duplicatas = dedupe
                ? (deduplicator ?? new ImageDeduplicator())
                    .Analyze(sourcePath, staging.DuplicateGroups, pages)
                : null;

            if (duplicatas is not null)
            {
                skipped.AddRange(duplicatas.Skipped);
            }

            var redirecionadas = duplicatas?.Redirects
                .ToDictionary(r => r.DuplicateId, StringComparer.Ordinal)
                ?? [];

            foreach (var staged in staging.Staged)
            {
                if (redirecionadas.TryGetValue(staged.Id, out var redirect))
                {
                    if (porId.TryGetValue(staged.Id, out var redundante))
                    {
                        // Reamostrar seria trabalho jogado fora: o XObject
                        // deixa de ser desenhado.
                        redundante.Replacement = null;

                        // Mas abandonar o stream nao adianta nada: o nome
                        // continua no dicionario de recursos e a compactacao
                        // mantem o objeto. Um pixel e o menor stream valido.
                        if (redirect.ShrinkSource)
                        {
                            redundante.Replacement = new ImageReplacement(PixelUnico(temp));
                        }
                    }

                    if (!redirect.ShrinkSource)
                    {
                        continue;
                    }
                }

                if (!porId.TryGetValue(staged.Id, out var image))
                {
                    skipped.Add((staged.Id, "a imagem saiu do modelo antes de gravar."));
                    continue;
                }

                // Contagem no DOCUMENTO INTEIRO, não na página: trocar um
                // XObject é global (armadilha nº 2 da S14b). Um XObject
                // desenhado em duas páginas só é trocado com AllowShared.
                var compartilhamentos = EditPlanBuilder.SharedReferenceCount(pages, image);
                var plan = ImageEngine.PlanReplacement(image, compartilhamentos);

                if (!plan.CanApply)
                {
                    skipped.Add((staged.Id, plan.Warning ?? "a troca não foi aceita."));
                    continue;
                }

                plans.Add(Carrier(plan));
            }

            // Redirecionar a duplicata para o XObject que ficou: o stream
            // abandonado vira orfao e sai na compactacao.
            if (duplicatas is not null)
            {
                foreach (var redirect in duplicatas.Redirects)
                {
                    if (!porId.TryGetValue(redirect.DuplicateId, out var duplicata))
                    {
                        continue;
                    }

                    plans.Add(Carrier(new ImageEditPlan(
                        duplicata, ImageEditKind.Delete, CanApply: true, Warning: null)
                    {
                        ReplaceRange = duplicata.Range,
                        ReplacementOperator = redirect.Operator,
                    }));
                }
            }

            // Com compactação, a atualização incremental vai para um
            // intermediário: o qpdf não lê e escreve o mesmo arquivo, e o
            // resultado final precisa sair da reescrita.
            var intermediario = compact
                ? Path.Combine(temp, "incremental.pdf")
                : outputPath;

            if (plans.Count == 0)
            {
                Copiar(sourcePath, intermediario);
            }
            else
            {
                try
                {
                    GravadorComResgate.Aplicar(
                        sourcePath,
                        input => new IncrementalPatchWriter().Apply(input, intermediario, plans));
                }
                finally
                {
                    LimparPedidos(staging, porId);
                }
            }

            // AQUI ESTA O MOTIVO DA COMPACTACAO EXISTIR: a atualizacao
            // incremental anexa os streams novos e deixa os antigos no prefixo,
            // entao o arquivo so cresce. So a reescrita descarta os objetos
            // orfaos e transforma a economia de streams em economia de disco.
            var compactado = false;
            string? nota = null;

            if (compact)
            {
                var r = (compactor ?? new PdfCompactor())
                    .Compact(intermediario, outputPath, compactionOptions);

                if (r.Applied)
                {
                    compactado = true;
                }
                else
                {
                    // Compactar era o pedido: falhar em silencio deixaria um
                    // arquivo MAIOR sem explicacao. O motivo vai no resultado.
                    nota = r.Motivo;
                    Copiar(intermediario, outputPath);
                }
            }

            return new CompressionResult(
                profile,
                outputPath,
                fileBefore,
                new FileInfo(outputPath).Length,
                staging.BytesBefore,
                staging.BytesAfter,
                plans.Count,
                skipped,
                compactado,
                nota,
                duplicatas?.Redirects.Count ?? 0,
                duplicatas?.BytesSaved ?? 0);
        }
        finally
        {
            if (donoDoTemp && Directory.Exists(temp))
            {
                Directory.Delete(temp, recursive: true);
            }
        }
    }

    /// <summary>
    /// Um arquivo de imagem de 1x1 pixel, para o XObject que deixou de ser
    /// desenhado mas continua referenciado pelos recursos da página.
    /// </summary>
    /// <remarks>
    /// O stream abandonado só é recuperado se perder os bytes: o dicionário de
    /// recursos continua apontando para ele, então a compactação o preserva
    /// inteiro. Um pixel é o menor stream que ainda é uma imagem válida — e
    /// como o <c>Do</c> foi redirecionado, ninguém o desenha.
    /// </remarks>
    private static string PixelUnico(string tempDirectory)
    {
        var caminho = Path.Combine(tempDirectory, "pixel-unico.png");
        if (File.Exists(caminho))
        {
            return caminho;
        }

        // Rgb888x + Opaque de proposito: um bitmap comum sai com canal alfa no
        // PNG, e o construtor do XObject recusa alfa (o PDF exige /SMask
        // separado) — a recusa derrubaria a deduplicacao inteira.
        using var bitmap = new SkiaSharp.SKBitmap(
            new SkiaSharp.SKImageInfo(
                1, 1, SkiaSharp.SKColorType.Rgb888x, SkiaSharp.SKAlphaType.Opaque));
        bitmap.SetPixel(0, 0, new SkiaSharp.SKColor(255, 255, 255));

        using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);

        File.WriteAllBytes(caminho, data.ToArray());
        return caminho;
    }

    /// <summary>
    /// Garante que a saída existe quando não havia o que comprimir.
    /// </summary>
    /// <remarks>
    /// Quem chama reabre o <c>outputPath</c> (a UI faz isso depois de salvar).
    /// Devolver sem criar o arquivo deixaria o chamador apontando para um
    /// caminho inexistente — e "nada a comprimir" é um resultado válido, não
    /// um erro.
    /// </remarks>
    private static void Copiar(string sourcePath, string outputPath)
    {
        if (MesmoArquivo(sourcePath, outputPath))
        {
            return;
        }

        File.Copy(sourcePath, outputPath, overwrite: true);
    }

    private static bool MesmoArquivo(string a, string b) =>
        string.Equals(
            Path.GetFullPath(a),
            Path.GetFullPath(b),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Remove o pedido de troca do modelo depois de gravar.
    /// </summary>
    /// <remarks>
    /// <b>O pedido aponta para um arquivo temporário que deixa de existir.</b>
    /// Deixá-lo no modelo faria um save posterior falhar com "arquivo não
    /// encontrado" — um erro que aparece longe da causa. A troca já está no
    /// arquivo gravado; o pedido era só o meio de transporte.
    /// <para>
    /// Roda mesmo quando a gravação falha, pelo mesmo motivo: modelo sujo com
    /// caminho morto é pior que modelo limpo.
    /// </para>
    /// </remarks>
    private static void LimparPedidos(
        CompressionStaging staging, Dictionary<string, ImageObject> porId)
    {
        foreach (var staged in staging.Staged)
        {
            if (porId.TryGetValue(staged.Id, out var image) && image.Replacement is not null)
            {
                image.Replacement = null;
            }
        }
    }

    /// <summary>
    /// Envolve o plano de imagem no plano que o writer recebe.
    /// </summary>
    /// <remarks>
    /// Espelha o <c>Carrier</c> do <see cref="EditPlanBuilder"/>, que é privado.
    /// Os campos de texto vão neutros pelo mesmo motivo de lá: o writer lê só
    /// <c>Image</c> de um plano de imagem, e inventar valores de texto seria
    /// pior que deixá-los vazios.
    /// </remarks>
    private static TextEditPlan Carrier(ImageEditPlan image) => new(
        TextEditLevel.Native,
        CanApply: true,
        NewText: string.Empty,
        State: new TextEditState(
            ObjectId: image.Image.Id,
            SourceStreamId: image.Image.SourceStreamId,
            OperatorRange: image.Image.Range,
            FontBaseFont: null,
            FontWeight: 0,
            FontIsItalic: false,
            FontSize: 0,
            HorizScale: 100,
            Rise: 0,
            RotationDegrees: 0,
            BaselineX: 0,
            BaselineY: 0,
            FillColor: ModelColor.Black,
            FillColorUnresolved: false),
        MissingGlyphs: [],
        Warning: image.Warning,
        Confidence: 1.0,
        EncodedBytes: [],
        EncodingKind: TextEncodingKind.Literal,
        MeasuredWidthPt: 0,
        AvailableWidthPt: 0,
        DropKerning: false,
        Image: image);
}
