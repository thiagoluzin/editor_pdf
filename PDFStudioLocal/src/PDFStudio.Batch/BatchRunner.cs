namespace PDFStudio.Batch;

/// <summary>
/// Executa o lote: fila, paralelismo, cancelamento e relatório.
/// </summary>
/// <remarks>
/// <b>A operação escreve num TEMPORÁRIO, nunca na saída final.</b> O runner
/// recebe o caminho temporário e faz o <see cref="File.Move"/> no fim. Isso
/// torna "cancelar no meio não deixa arquivos corrompidos" uma consequência do
/// contrato, e não uma promessa de quem implementa cada operação: se o item for
/// cancelado no meio, o que fica para trás é um temporário que o runner apaga,
/// nunca um PDF pela metade no lugar do resultado.
/// <para>
/// O <c>Move</c> é a única parte que não pode falhar pela metade, e por isso o
/// temporário mora no <b>mesmo diretório</b> da saída: mesmo volume, rename
/// atômico (mesma armadilha 16 da S16).
/// </para>
/// <para>
/// <b>Falha de um item não aborta o lote</b> — mesmo padrão do
/// <c>OcrBatch</c> da S19: num lote de 100, um arquivo protegido ou corrompido
/// tem de virar uma linha no relatório, não um erro que faz o usuário perder os
/// outros 99.
/// </para>
/// </remarks>
public static class BatchRunner
{
    /// <summary>
    /// Executa todos os itens.
    /// </summary>
    /// <param name="items">Itens já planejados.</param>
    /// <param name="executar">
    /// O que fazer com cada arquivo. Recebe o item, o <b>caminho temporário</b>
    /// onde escrever o resultado e o token. Não deve escrever na saída final.
    /// </param>
    /// <param name="options">Paralelismo (padrão: metade dos núcleos).</param>
    /// <param name="progress">Progresso, pode ser nulo.</param>
    /// <param name="ct">Cancelamento.</param>
    public static async Task<BatchReport> RunAsync(
        IReadOnlyList<BatchItem> items,
        Func<BatchItem, string, CancellationToken, Task> executar,
        BatchOptions? options = null,
        IProgress<BatchProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(executar);

        var opcoes = options ?? new BatchOptions();
        var total = items.Count;
        var concluidos = 0;
        var processados = 0;
        var falhas = new List<(string, string)>();
        var publicados = new List<string>();

        // A lista e escrita por varias threads ao mesmo tempo: um item que
        // falha nao pode corromper a contagem nem a lista do vizinho. Sem o
        // lock, `Add` em List<> sob concorrencia pode perder entrada ou pior.
        var trava = new object();
        var cancelado = false;

        if (total == 0)
        {
            return new BatchReport(0, falhas, false);
        }

        try
        {
            await Parallel.ForEachAsync(
                items,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = opcoes.Efetivo,
                    CancellationToken = ct,
                },
                async (item, token) =>
                {
                    var diretorio = Path.GetDirectoryName(item.OutputPath) ?? ".";
                    var temporario = Path.Combine(
                        diretorio, $".pdfstudio-{Guid.NewGuid():N}.tmp");

                    try
                    {
                        Directory.CreateDirectory(diretorio);
                        await executar(item, temporario, token).ConfigureAwait(false);

                        if (!File.Exists(temporario))
                        {
                            lock (trava)
                            {
                                falhas.Add((item.SourcePath,
                                    "a operação não produziu arquivo de saída."));
                            }

                            return;
                        }

                        token.ThrowIfCancellationRequested();
                        File.Move(temporario, item.OutputPath, overwrite: false);
                        temporario = string.Empty;
                        Interlocked.Increment(ref concluidos);
                        lock (trava) publicados.Add(item.OutputPath);
                    }
                    catch (OperationCanceledException)
                    {
                        // Nao entra como falha: cancelar e uma decisao do
                        // usuario, nao um defeito do arquivo.
                        throw;
                    }
                    catch (Exception ex)
                    {
                        lock (trava)
                        {
                            falhas.Add((item.SourcePath, ex.Message));
                        }
                    }
                    finally
                    {
                        // O temporario que sobrou e lixo: cancelamento, falha
                        // ou saida ausente. Nunca e o resultado.
                        if (temporario.Length > 0)
                        {
                            Apagar(temporario);
                        }

                        var feitos = Interlocked.Increment(ref processados);
                        progress?.Report(new BatchProgress(feitos, total, item.SourcePath));
                    }
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            cancelado = true;
        }

        // `falhas` e `concluidos` sao escritos de varias threads; o
        // Parallel.ForEachAsync so retorna quando todos terminaram, entao a
        // leitura aqui acontece depois da ultima escrita.
        return new BatchReport(concluidos, falhas, cancelado) { Publicados = publicados.Order(StringComparer.OrdinalIgnoreCase).ToArray() };
    }

    private static void Apagar(string caminho)
    {
        try
        {
            if (File.Exists(caminho))
            {
                File.Delete(caminho);
            }
        }
        catch (IOException)
        {
            // Lixo de temporario nao pode derrubar o relatorio do lote.
        }
        catch (UnauthorizedAccessException)
        {
            // Idem: o arquivo pode estar preso por antivirus ou preview.
        }
    }
}
