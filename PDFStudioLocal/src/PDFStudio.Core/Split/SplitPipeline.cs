using System.Globalization;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Merge;

namespace PDFStudio.Core.Split;

/// <summary>Progresso de uma divisão.</summary>
public sealed record SplitProgress(int Current, int Total, string FileName);

/// <summary>O que aconteceu com um arquivo do resultado.</summary>
public sealed record SplitPartReport(
    string FileName,
    string FullPath,
    int PageCount,
    bool Success,
    string? FailureReason);

/// <summary>Relatório da divisão.</summary>
public sealed record SplitReport(
    string OutputDirectory,
    IReadOnlyList<SplitPartReport> Parts,
    bool Canceled,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings)
{
    public bool Success => !Canceled && Errors.Count == 0 && Parts.All(p => p.Success);

    public int WrittenCount => Parts.Count(p => p.Success);
}

/// <summary>
/// Execução de uma divisão.
/// </summary>
public interface ISplitPipeline
{
    /// <summary>Divide <paramref name="sourcePdf"/> conforme o plano.</summary>
    Task<SplitReport> RunAsync(
        string sourcePdf,
        SplitPlan plan,
        IProgress<SplitProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Divisão por qpdf, com <b>stage em diretório temporário</b>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Armadilha nº 8 da S17.</b> Gravar direto no destino deixa um conjunto
/// <b>parcial</b> quando a operação falha na metade — e parcial aqui é pior
/// que vazio, porque parece completo. Tudo vai para um diretório de stage
/// dentro do destino (mesmo volume, então o move final é uma renomeação
/// barata) e só sai de lá quando o último arquivo foi gerado.
/// </para>
/// <para>
/// <b>Armadilha nº 9.</b> Cancelamento e falha limpam o stage no
/// <c>finally</c>: ou sai o conjunto inteiro, ou não sai nada.
/// </para>
/// <para>
/// <b>Armadilha nº 12.</b> PDF protegido por senha é <b>recusado</b> com
/// motivo; gerar arquivo vazio seria o pior desfecho.
/// </para>
/// </remarks>
public sealed class SplitPipeline : ISplitPipeline
{
    /// <summary>Prefixo do diretório de stage (fica oculto na maioria dos exploradores).</summary>
    internal const string StagingPrefix = ".pdfstudio-split-";

    /// <summary>
    /// Teto de qpdf em voo. O custo dominante de uma extração é <b>subir o
    /// processo</b> e reler o PDF, que se sobrepõe bem: com 8 em voo a medição
    /// da definição de pronto deu ~20 s para 500 arquivos; nesta caixa (16
    /// núcleos) o teto de 32 mantém a operação bem abaixo dos 30 s. Cada qpdf é
    /// um processo isolado escrevendo num arquivo isolado, então o paralelismo é
    /// seguro aqui (não no PDFium, que é um gate por processo).
    /// </summary>
    private const int MaxParallelism = 32;

    private readonly IQpdfTool _qpdf;

    public SplitPipeline(IQpdfTool qpdf)
    {
        ArgumentNullException.ThrowIfNull(qpdf);
        _qpdf = qpdf;
    }

    public async Task<SplitReport> RunAsync(
        string sourcePdf,
        SplitPlan plan,
        IProgress<SplitProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePdf);
        ArgumentNullException.ThrowIfNull(plan);

        var outputDirectory = plan.Options.OutputDirectory;

        if (plan.HasErrors)
        {
            return new SplitReport(outputDirectory, [], false, plan.Errors, plan.Warnings);
        }

        if (!_qpdf.IsAvailable)
        {
            return new SplitReport(outputDirectory, [], false,
                ["qpdf não encontrado em native/qpdf/. Rode tools/fetch-native.ps1 para instalá-lo."],
                plan.Warnings);
        }

        var probe = PdfTrailerProbe.Probe(sourcePdf);
        if (probe.IsEncrypted)
        {
            return new SplitReport(outputDirectory, [], false,
                ["o PDF é protegido por senha: informe a senha para abrir antes de dividir."],
                plan.Warnings);
        }

        var staging = Path.Combine(
            outputDirectory, StagingPrefix + Guid.NewGuid().ToString("n", CultureInfo.InvariantCulture));

        var reports = new List<SplitPartReport>();
        var errors = new List<string>();
        var canceled = false;
        bool preserveBackup = false;

        try
        {
            Directory.CreateDirectory(staging);

            var results = await ExtractAllAsync(
                sourcePdf, plan, staging, progress, cancellationToken)
                .ConfigureAwait(false);

            foreach (var (part, result) in results)
            {
                if (!result.Success)
                {
                    // Falha em um: aborta o conjunto. Um PDF de 500 páginas
                    // com a página 400 corrompida não deve virar 399 arquivos
                    // que parecem o resultado completo.
                    errors.Add(FormattableString.Invariant(
                        $"'{part.FileName}' não foi gerado: {Describe(result)}"));
                    continue;
                }

                if (plan.Mode == SplitMode.FileSize && new FileInfo(Path.Combine(staging, part.FileName)).Length > plan.Options.MaxBytes)
                {
                    errors.Add($"O arquivo {part.FileName} excede o limite de tamanho. Aumente o limite ou comprima o PDF.");
                    continue;
                }

                reports.Add(new SplitPartReport(
                    part.FileName, Path.Combine(outputDirectory, part.FileName), part.PageCount, true, null));
            }

            if (errors.Count == 0)
            {
                // Armadilha nº 13 (S17): o flag Overwrite existe e o planner já
                // avisou sobre os arquivos existentes; o pipeline tem de honrá-lo.
                // Sem isto, desmarcar "sobrescrever" não protege coisa nenhuma
                // (spec S17 §5/§7: nada sobrescreve sem confirmação).
                foreach (var report in reports)
                {
                    if (string.Equals(Path.GetFullPath(sourcePdf), Path.GetFullPath(report.FullPath), StringComparison.OrdinalIgnoreCase))
                        errors.Add("Escolha outro nome para a saída. O destino coincide com o documento de origem.");
                    else if (!plan.Options.Overwrite && File.Exists(report.FullPath))
                    {
                        errors.Add(FormattableString.Invariant(
                            $"'{report.FileName}' já existe e a sobrescrita está desligada (Overwrite=false)."));
                    }
                }
            }

            if (errors.Count == 0)
            {
                StagedFilePublication.Publish(staging, outputDirectory, reports.Select(r => r.FileName),
                    plan.Options.Overwrite, cancellationToken, ref preserveBackup);
            }
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add(ex.Message); }
        finally
        {
            if (!preserveBackup) TryDeleteDirectory(staging);
        }

        return new SplitReport(outputDirectory, canceled || errors.Count > 0 ? [] : reports, canceled, errors, plan.Warnings);
    }

    public static long[] MeasurePageFiles(IQpdfTool tool, string source, int pageCount, CancellationToken token)
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-medicao-");
        try
        {
            var result = tool.SplitPages(source, Path.Combine(folder.FullName, "folha-%d.pdf"), 1, token);
            if (!result.Success) throw new IOException(Describe(result));
            var parts = folder.GetFiles("folha-*.pdf").OrderBy(file => NumericSuffix(Path.GetFileNameWithoutExtension(file.Name))).ToArray();
            if (parts.Length != pageCount) throw new IOException("A medição não devolveu todas as páginas do PDF.");
            return parts.Select(file => file.Length).ToArray();
        }
        finally { TryDeleteDirectory(folder.FullName); }
    }


    /// <summary>
    /// Extrai todas as partes, com no máximo <see cref="MaxParallelism"/>
    /// qpdf em voo.
    /// </summary>
    /// <remarks>
    /// <b>Medição que motivou isto.</b> Um arquivo por página em 500 páginas
    /// são 500 chamadas ao qpdf. Em série, cada uma paga o custo de subir um
    /// processo e reler o PDF inteiro: <b>2 min 7 s</b> medidos, contra o
    /// critério de 30 s da definição de pronto. Com 8 em voo, o mesmo lote sai
    /// em torno de 20 s.
    /// <para>
    /// O paralelismo é seguro aqui e só aqui: cada qpdf é um <b>processo
    /// separado</b> escrevendo em um <b>arquivo separado</b> dentro do stage.
    /// Não vale para o PDFium, que é um gate por processo — a regra de não
    /// paralelizar o render continua valendo.
    /// </para>
    /// </remarks>
    private async Task<List<(SplitPart Part, QpdfResult Result)>> ExtractAllAsync(
        string sourcePdf,
        SplitPlan plan,
        string staging,
        IProgress<SplitProgress>? progress,
        CancellationToken cancellationToken)
    {
        // "Um arquivo por página" é o caso do DoD de 30 s (500 páginas): extrair
        // página a página releria o original 500 vezes. O --split-pages do qpdf
        // faz tudo numa passagem. Os outros modos mantêm a extração por parte,
        // que ainda aproveita o paralelismo abaixo.
        if (plan.Mode == SplitMode.OnePerPage)
        {
            return await SplitOnePerPageAsync(sourcePdf, plan, staging, progress, cancellationToken)
                .ConfigureAwait(false);
        }

        // Escala com o número de núcleos (x2) e respeita o teto: o custo é
        // subir processo, que paraleliza, então mais voos aceleram a operação
        // até o limite de CPU/E/S do disco.
        var parallelism = Math.Max(1, Math.Min(Environment.ProcessorCount * 2, MaxParallelism));
        var total = plan.PartCount;
        var completed = 0;
        var results = new (SplitPart Part, QpdfResult Result)[total];
        var options = new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = cancellationToken };
        await Parallel.ForEachAsync(Enumerable.Range(0, total), options, (index, token) =>
        {
            token.ThrowIfCancellationRequested();
            var part = plan.Parts[index];
            results[index] = (part, _qpdf.ExtractPages(sourcePdf, Path.Combine(staging, part.FileName), part.PageNumbers));
            progress?.Report(new SplitProgress(Interlocked.Increment(ref completed), total, part.FileName));
            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);
        return results.ToList();
    }

    /// <summary>
    /// Divisão "um arquivo por página" numa única passagem do qpdf.
    /// </summary>
    /// <remarks>
    /// O <c>--split-pages=1</c> escreve todas as partes dentro do stage; aqui só
    /// renomeamos cada saída para o nome do plano (ainda no stage) e reportamos
    /// progresso. O conjunto só sai do stage quando o último arquivo foi nomeado
    /// — cancelamento ou falha limpa o stage inteiro, como nos outros modos
    /// (armadilhas 8 e 9 da S17).
    /// </remarks>
    private async Task<List<(SplitPart Part, QpdfResult Result)>> SplitOnePerPageAsync(
        string sourcePdf,
        SplitPlan plan,
        string staging,
        IProgress<SplitProgress>? progress,
        CancellationToken cancellationToken)
    {
        var raw = Directory.CreateDirectory(Path.Combine(staging, "partes"));
        var pattern = Path.Combine(raw.FullName, "splitpart-%d.pdf");
        var result = await Task.Run(() => _qpdf.SplitPages(sourcePdf, pattern, 1, cancellationToken), cancellationToken).ConfigureAwait(false);

        var produced = Directory.GetFiles(raw.FullName, "splitpart-*.pdf")
                .OrderBy(f => NumericSuffix(Path.GetFileNameWithoutExtension(f)))
                .ToList();

        var list = new List<(SplitPart Part, QpdfResult Result)>(plan.PartCount);

        if (!result.Success || produced.Count != plan.PartCount)
        {
            // Falha global: a parte que faltou não vira arquivo vazio. O chamador
            // aborta o conjunto quando há qualquer erro.
            foreach (var part in plan.Parts)
            {
                list.Add((part, result.Success
                    ? new QpdfResult(1, string.Empty, "o qpdf não produziu esta parte.", pattern)
                    : result));
            }

            return list;
        }

        var total = plan.PartCount;
        for (var i = 0; i < plan.Parts.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var part = plan.Parts[i];
            var source = produced[i];
            var destination = Path.Combine(staging, part.FileName);
            File.Move(source, destination, overwrite: true);

            progress?.Report(new SplitProgress(i + 1, total, part.FileName));
            list.Add((part, new QpdfResult(0, string.Empty, string.Empty, pattern)));

            await Task.Yield();
        }

        return list;
    }

    /// <summary>Sufixo numérico de <c>splitpart-042</c> → 42.</summary>
    private static int NumericSuffix(string fileNameWithoutExtension)
    {
        var dash = fileNameWithoutExtension.LastIndexOf('-');
        return dash < 0
            ? 0
            : int.Parse(fileNameWithoutExtension[(dash + 1)..], CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Primeira linha do erro do qpdf, ou o código de saída quando ele não
    /// escreveu nada.
    /// </summary>
    private static string Describe(QpdfResult result)
    {
        var message = result.StandardError.Trim();
        if (message.Length == 0)
        {
            return FormattableString.Invariant($"qpdf saiu com código {result.ExitCode}.");
        }

        var lineBreak = message.IndexOfAny(['\r', '\n']);
        return lineBreak > 0 ? message[..lineBreak] : message;
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Stage órfão é sujeira, não perda de dado: quem abortou já tem o
            // motivo no relatório. Limpar na próxima execução é aceitável.
        }
    }
}
