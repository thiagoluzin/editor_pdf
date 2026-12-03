using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Split;

namespace PDFStudio.Core.Merge;

/// <summary>Progresso de um item. "3 de 50: nota-fiscal.pdf" (armadilha 19).</summary>
public sealed record MergeProgress(int Current, int Total, string FileName);

/// <summary>
/// Pipeline do merge: entrada → normalização → PDF intermediário → merge → PDF final.
/// </summary>
public interface IMergePipeline
{
    Task<MergeReport> RunAsync(
        IReadOnlyList<MergeItem> items,
        string outputPath,
        MergeOptions options,
        IProgress<MergeProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Orquestra o merge de vários arquivos em um PDF.
/// </summary>
/// <remarks>
/// <para>
/// <b>S16.</b> Um item que falha <b>não derruba o lote</b> (armadilha 22): a
/// falha fica no item, com motivo legível, e o merge continua com o resto. O
/// relatório final lista o que não entrou.
/// </para>
/// <para>
/// Cancelamento e falha passam pelo <b>mesmo</b> <c>finally</c> de limpeza
/// (armadilha 26): um <c>.tmp</c> deixado para trás é indistinguível, para o
/// usuário, de um PDF pela metade.
/// </para>
/// </remarks>
public sealed class MergePipeline : IMergePipeline
{
    private readonly IQpdfTool _qpdf;
    private readonly IExternalConverter? _converter;
    private readonly bool _preserveStructure;

    public MergePipeline(IQpdfTool qpdf)
        : this(qpdf, converter: null)
    {
    }

    /// <param name="qpdf">Ferramenta de merge.</param>
    /// <param name="converter">
    /// Conversor Office → PDF. <c>null</c> é um estado <b>legítimo</b>, não um
    /// erro de configuração: numa máquina sem LibreOffice os itens Office são
    /// marcados como não convertidos e <b>o resto do lote segue</b> — que é a
    /// linha do DoD da S16a. Sem o parâmetro, o comportamento é o de antes.
    /// </param>
    public MergePipeline(IQpdfTool qpdf, IExternalConverter? converter, bool preserveStructure = false)
    {
        ArgumentNullException.ThrowIfNull(qpdf);
        _qpdf = qpdf;
        _converter = converter;
        _preserveStructure = preserveStructure;
    }

    private static async Task ApplyOutputOptionsAsync(string staged, string folder, MergeOptions options, CancellationToken token)
    {
        string selected = staged;
        if (options.Archival)
        {
            selected = Path.Combine(folder, "arquivo-validado.pdf");
            await Compliance.PrintCopyExporter.ExportAsync(staged, selected, "PDF/A-2b", null, token).ConfigureAwait(false);
        }
        if (options.Compact)
        {
            var compact = Path.Combine(folder, "compacto.pdf");
            var tool = new QpdfTool();
            var result = tool.Run(["--object-streams=generate", "--recompress-flate", "--compression-level=9", selected, compact], token);
            if (!result.Success) throw new IOException(result.StandardError);
            if (new FileInfo(compact).Length < new FileInfo(selected).Length)
            {
                var check = tool.Run(["--check", compact], token);
                if (!check.Success) throw new InvalidDataException(check.StandardError);
                if (!options.Archival || Compliance.PdfAEngine.Validate(compact, "PDF/A-2b").IsCompliant)
                    selected = compact;
            }
        }
        token.ThrowIfCancellationRequested();
        if (selected != staged) File.Copy(selected, staged, overwrite: true);
    }

    public async Task<MergeReport> RunAsync(
        IReadOnlyList<MergeItem> items,
        string outputPath,
        MergeOptions options,
        IProgress<MergeProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(options);

        if (items.Count == 0)
        {
            return new MergeReport
            {
                Items = items,
                Warnings = ["Nenhum arquivo na lista."],
            };
        }

        var warnings = new List<string>();
        var destination = Path.GetFullPath(outputPath);
        bool IsOutput(string path) => string.Equals(Path.GetFullPath(path), destination, StringComparison.OrdinalIgnoreCase);
        if (items.Any(i => IsOutput(i.Path) || i.OriginalPath is { } original && IsOutput(original)))
            return new MergeReport { Items = items, Warnings = ["Escolha um destino diferente dos arquivos de entrada."] };
        var tempDirectory = Path.Combine(Path.GetTempPath(), $"pdfstudio-merge-{Guid.NewGuid():N}");
        var temporaryOutput = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outputPath))!,
            $".pdfstudio-merge-{Guid.NewGuid():N}.tmp");

        try
        {
            Directory.CreateDirectory(tempDirectory);

            var merged = new List<(string Path, string Name, PageRangeParseResult? Selection)>();
            var expectedPages = 0;

            for (var i = 0; i < items.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var item = items[i];
                item.FailureReason = null;
                item.Warning = null;
                item.PageCount = 0;
                item.NormalizedPath = null;
                progress?.Report(new MergeProgress(i + 1, items.Count, item.FileName));

                string? pdfPath;
                if (item.Kind == MergeItemKind.PostScript)
                {
                    pdfPath = await PreparePostScriptAsync(item, tempDirectory, i, cancellationToken).ConfigureAwait(false);
                    if (pdfPath is null) continue;
                }
                else if (!TryPrepare(item, tempDirectory, i, options, warnings, cancellationToken, out pdfPath))
                {
                    continue;
                }

                PageRangeParseResult? selection = null;
                if (!string.IsNullOrWhiteSpace(item.PageSelection))
                {
                    if (item.PageCount <= 0)
                    {
                        item.FailureReason = "O arquivo não contém páginas para selecionar.";
                        return new MergeReport { Items = items, Warnings = [$"Confira as páginas de {item.FileName}."] };
                    }
                    selection = PageRangeParser.ParseInOrder(item.PageSelection, item.PageCount);
                    if (selection.HasErrors)
                    {
                        item.FailureReason = string.Join(" ", selection.Errors.Select(e => e.Message));
                        return new MergeReport { Items = items, Warnings = [$"Confira as páginas de {item.FileName}."] };
                    }
                    item.PageCount = selection.Pages.Count;
                }
                merged.Add((pdfPath, item.FileName, selection));
                expectedPages += item.PageCount;
            }

            if (merged.Count == 0)
            {
                return new MergeReport { Items = items, Warnings = warnings };
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (_preserveStructure || merged.Any(input => input.Selection != null))
            {
                var sources = new List<PdfFileCombination.Source>();
                try
                {
                    foreach (var input in merged)
                        sources.Add(new(File.OpenRead(input.Path), input.Selection, input.Name));
                    await PdfFileCombination.WriteAsync(sources, temporaryOutput, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    return new MergeReport { Items = items, Warnings = warnings.Append(ex.Message).ToList() };
                }
                finally { foreach (var source in sources) source.Stream.Dispose(); }
            }
            else
            {
                var result = _qpdf.Merge(merged.Select(input => input.Path).ToArray(), temporaryOutput, cancellationToken);
                if (!result.Success) return new MergeReport
                {
                    Items = items,
                    Warnings = warnings.Append($"O qpdf recusou o merge: {result.StandardError.Trim()}").ToList(),
                };
            }

            // Armadilha 25: exit code 0 nao e prova de nada. Arquivo danificado
            // faz o qpdf devolver menos paginas e sair contente.
            await ApplyOutputOptionsAsync(temporaryOutput, tempDirectory, options, cancellationToken).ConfigureAwait(false);
            var actualPages = _qpdf.PageCount(temporaryOutput);
            if (actualPages != expectedPages)
            {
                warnings.Add(
                    $"O resultado tem {actualPages} página(s) mas as entradas somam {expectedPages}. " +
                    "Algum arquivo pode estar danificado.");
                return new MergeReport { Items = items, Warnings = warnings };
            }

            // Gravacao atomica: o rename e a unica parte que nao pode falhar
            // pela metade (armadilha 16). Mesmo diretorio = mesmo volume.
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryOutput, outputPath, overwrite: true);
            temporaryOutput = null;

            return new MergeReport
            {
                OutputPath = outputPath,
                Items = items,
                Warnings = warnings,
                PageCount = actualPages,
            };
        }
        catch (OperationCanceledException)
        {
            return new MergeReport { Items = items, Warnings = warnings, Canceled = true };
        }
        finally
        {
            // Um so bloco para os tres caminhos (sucesso, falha, cancelamento).
            DeleteQuietly(temporaryOutput);
            DeleteDirectoryQuietly(tempDirectory);
        }
    }

    /// <summary>
    /// Prepara um item e devolve o PDF que entra no merge.
    /// </summary>
    private bool TryPrepare(
        MergeItem item,
        string tempDirectory,
        int index,
        MergeOptions options,
        List<string> warnings,
        CancellationToken cancellationToken,
        out string pdfPath)
    {
        pdfPath = string.Empty;

        if (!File.Exists(item.Path))
        {
            item.FailureReason = "arquivo não encontrado";
            return false;
        }

        switch (item.Kind)
        {
            case MergeItemKind.Pdf:
                return PreparePdf(item, warnings, out pdfPath);

            case MergeItemKind.Image:
                return PrepareNormalized(
                    item, tempDirectory, index, ".pdf", options, warnings, out pdfPath,
                    (target) => ImageToPdfNormalizer.Normalize(item.Path, target, options));

            case MergeItemKind.Text:
                return PrepareNormalized(
                    item, tempDirectory, index, ".pdf", options, warnings, out pdfPath,
                    (target) => TextToPdfNormalizer.Normalize(item.Path, target, options));

            case MergeItemKind.Office:
                return PrepareOffice(item, tempDirectory, index, cancellationToken, out pdfPath);

            default:
                item.FailureReason = "formato não suportado";
                return false;
        }
    }

    private async Task<string?> PreparePostScriptAsync(MergeItem item, string directory, int index, CancellationToken token)
    {
        item.FailureReason = null;
        item.PageCount = 0;
        var output = Path.Combine(directory, $"{index:D4}.pdf");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            var arguments = new List<string> { "-sDEVICE=pdfwrite", $"-sOutputFile={output}" };
            if (Path.GetExtension(item.Path).Equals(".eps", StringComparison.OrdinalIgnoreCase)) arguments.Add("-dEPSCrop");
            arguments.Add("-f");
            arguments.Add(Path.GetFullPath(item.Path));
            await GhostscriptRunner.RunAsync(directory, arguments.ToArray(), timeout.Token).ConfigureAwait(false);
            item.PageCount = _qpdf.PageCount(output);
            if (item.PageCount > 0) return output;
            item.FailureReason = "O documento PostScript não gerou páginas.";
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { item.FailureReason = "A conversão PostScript excedeu cinco minutos."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException)
        { item.FailureReason = $"Falha na conversão PostScript. {ex.Message}"; }
        return null;
    }

    private bool PreparePdf(MergeItem item, List<string> warnings, out string pdfPath)
    {
        pdfPath = item.Path;

        var info = PdfTrailerProbe.Probe(item.Path);
        if (info.IsEncrypted)
        {
            // Armadilha 7: nunca gerar arquivo com paginas faltando em silencio.
            item.FailureReason = "PDF protegido por senha";
            return false;
        }

        if (!_preserveStructure && info.HasAcroForm)
        {
            // Armadilha 2: juntar formularios com campo de mesmo nome colide.
            warnings.Add($"{item.FileName}: tem formulário; os campos não são mesclados pelo merge.");
            item.Warning ??= "tem formulário (campos não mesclados)";
        }

        if (!_preserveStructure && info.HasOutlines)
        {
            // Armadilha 3: destinos apontam para a pagina do documento original.
            warnings.Add($"{item.FileName}: tem marcadores; os destinos podem apontar para página errada.");
            item.Warning ??= "tem marcadores (destinos podem apontar errado)";
        }

        try
        {
            item.PageCount = _qpdf.PageCount(item.Path);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
        {
            item.FailureReason = $"não foi possível ler as páginas ({ex.Message})";
            return false;
        }

        return true;
    }

    private static bool PrepareNormalized(
        MergeItem item,
        string tempDirectory,
        int index,
        string extension,
        MergeOptions options,
        List<string> warnings,
        out string pdfPath,
        Func<string, NormalizationResult> normalize)
    {
        pdfPath = string.Empty;

        // O nome do intermediario nao vem do usuario: e indice + sufixo. Assim
        // um arquivo chamado "--output=x.pdf" nunca chega ao qpdf como flag.
        var target = Path.Combine(tempDirectory, $"{index:D4}{extension}");

        NormalizationResult result;
        try
        {
            result = normalize(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            item.FailureReason = $"falha ao converter ({ex.Message})";
            return false;
        }

        if (result.Failed)
        {
            item.FailureReason = result.FailureReason;
            return false;
        }

        if (result.Warning is not null)
        {
            item.Warning = result.Warning;
            warnings.Add($"{item.FileName}: {result.Warning}");
        }

        item.PageCount = result.PageCount;
        item.NormalizedPath = target;
        pdfPath = target;
        return true;
    }

    /// <summary>
    /// Converte um item Office (DOCX/XLSX/PPTX) em PDF pelo conversor externo.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>S16a.</b> O conversor é <b>opcional</b>. Sem ele o item não entra, com
    /// motivo legível, e o lote continua (armadilha 22): "não convertido por
    /// falta de conversor" é um estado previsto da máquina, não uma falha do
    /// programa, e o usuário precisa saber qual é o caso.
    /// </para>
    /// <para>
    /// <b>O timeout é do item, não do lote.</b> Uma conversão que estoura o teto
    /// vira falha <i>daquele</i> item, e os outros 99 seguem. Deixar o
    /// <see cref="TimeoutException"/> subir abortaria o merge inteiro por causa
    /// de um arquivo problemático — exatamente o que a armadilha 22 proíbe.
    /// Cancelamento, ao contrário, <b>sobe</b>: cancelar é decisão do usuário e
    /// não se confunde com um item que falhou.
    /// </para>
    /// </remarks>
    private bool PrepareOffice(
        MergeItem item,
        string tempDirectory,
        int index,
        CancellationToken cancellationToken,
        out string pdfPath)
    {
        pdfPath = string.Empty;

        if (_converter is null || !_converter.IsAvailable)
        {
            item.FailureReason = _converter is null
                ? "Nenhum conversor de Office foi configurado. Repare a instalação do PDF Studio."
                : "O conversor de Office incluído no PDF Studio está indisponível. Repare a instalação do PDF Studio.";
            return false;
        }

        var extension = Path.GetExtension(item.Path);
        if (!_converter.SupportedExtensions.Contains(extension))
        {
            item.FailureReason =
                $"não convertido: o formato {extension} não foi validado nesta versão " +
                $"(formatos disponíveis: {string.Join(", ", _converter.SupportedExtensions.Order())})";
            return false;
        }

        // O nome do intermediario nao vem do usuario: e indice + sufixo, como
        // nos demais normalizadores.
        var target = Path.Combine(tempDirectory, $"{index:D4}.pdf");

        ExternalConversionResult result;
        try
        {
            result = _converter.ConvertToPdf(item.Path, target, cancellationToken);
        }
        catch (ExternalConverterUnavailableException ex)
        {
            item.FailureReason = $"não convertido: {ex.Message}";
            return false;
        }
        catch (TimeoutException ex)
        {
            item.FailureReason = $"não convertido: {ex.Message}";
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            item.FailureReason = $"falha ao converter ({ex.Message})";
            return false;
        }

        if (!result.Success)
        {
            item.FailureReason = $"não convertido: {result.FailureReason}";
            return false;
        }

        try
        {
            item.PageCount = _qpdf.PageCount(target);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
        {
            item.FailureReason = $"converteu, mas não foi possível ler as páginas ({ex.Message})";
            return false;
        }

        item.NormalizedPath = target;
        pdfPath = target;
        return true;
    }

    private static void DeleteQuietly(string? path)
    {
        if (path is null)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nada a fazer: o arquivo ja nao existe ou esta travado.
        }
    }

    private static void DeleteDirectoryQuietly(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Idem.
        }
    }
}
