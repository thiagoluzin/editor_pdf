namespace PDFStudio.Batch;

/// <summary>
/// Decide o que entra no lote e para onde vai cada saída.
/// </summary>
/// <remarks>
/// <b>A regra que sustenta a sessão: a saída NUNCA é o arquivo de origem.</b>
/// A tarefa 3 da S26 diz "nunca sobrescrever originais: sufixo ou pasta de
/// saída". Aqui isso vale por <b>construção</b>, não por conferência do
/// chamador: sem pasta de saída a saída ganha sufixo, e com pasta de saída ela
/// cai no mesmo caminho do original apenas se o usuário pedir o diretório de
/// origem — caso em que o item é <b>recusado</b>, não sobrescrito.
/// <para>
/// Um lote de 100 arquivos é a operação mais destrutiva do aplicativo: um
/// planejador permissivo transforma "comprimir" em "perder o original" em
/// segundos, e o usuário só descobre quando abre o arquivo.
/// </para>
/// </remarks>
public static class BatchPlanner
{
    /// <summary>
    /// Monta o plano a partir dos arquivos escolhidos.
    /// </summary>
    /// <param name="sources">Caminhos (arquivos soltos ou de uma pasta).</param>
    /// <param name="operation">Operação pedida.</param>
    /// <param name="outputDirectory">
    /// Pasta de saída. Nula significa "ao lado do original, com sufixo".
    /// </param>
    public static BatchPlan Plan(
        IReadOnlyList<string> sources,
        BatchOperation operation,
        string? outputDirectory = null, PDFStudio.Office.OfficeExportFormat officeFormat = PDFStudio.Office.OfficeExportFormat.Word,
        CancellationToken cancellationToken = default, bool includeSubfolders = false)
    {
        ArgumentNullException.ThrowIfNull(sources);

        var items = new List<BatchItem>();
        var skipped = new List<(string, string)>();
        var vistos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var destinos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mergeSources = new List<string>();

        // A expansao das pastas acontece ANTES do laco: assim o laco continua
        // sabendo lidar com uma coisa so — um caminho de arquivo candidato.
        foreach (var source in Expandir(sources, skipped, includeSubfolders, outputDirectory, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(source))
            {
                continue;
            }

            if (!File.Exists(source))
            {
                skipped.Add((source, "o arquivo não existe."));
                continue;
            }

            // So PDF: o lote nao converte "qualquer coisa". Um .docx aqui
            // chegaria na operacao e falharia la, com uma mensagem que nada tem
            // a ver com a escolha do usuario.
            if (!".pdf".Equals(Path.GetExtension(source), StringComparison.OrdinalIgnoreCase))
            {
                skipped.Add((source, "não é um PDF."));
                continue;
            }

            var cheio = Path.GetFullPath(source);
            if (!vistos.Add(cheio))
            {
                // Duplicado e silencioso seria pior: o usuario arrastou duas
                // vezes e o arquivo seria processado duas, com a segunda
                // sobrescrevendo a saida da primeira.
                skipped.Add((source, "já está no lote."));
                continue;
            }

            if (operation == BatchOperation.Mesclar)
            {
                mergeSources.Add(cheio);
                continue;
            }
            var (saida, motivo) = SaidaDe(cheio, operation, outputDirectory, officeFormat);
            if (saida is null)
            {
                skipped.Add((source, motivo!));
                continue;
            }

            items.Add(new BatchItem(cheio, ReservarDestino(saida, destinos), operation));
        }

        if (mergeSources.Count > 0 && skipped.Count == 0)
        {
            var first = mergeSources[0];
            var directory = string.IsNullOrWhiteSpace(outputDirectory) ? Path.GetDirectoryName(first)! : Path.GetFullPath(outputDirectory);
            var output = Path.Combine(directory, Path.GetFileNameWithoutExtension(first) + BatchCatalog.SufixoDe(operation) + ".pdf");
            items.Add(new BatchItem(first, ReservarDestino(output, destinos), operation) { MergeSources = mergeSources });
        }
        return new BatchPlan(items, skipped);
    }

    private static string ReservarDestino(string path, HashSet<string> reservados)
    {
        var candidate = path;
        for (int copy = 2; File.Exists(candidate) || Directory.Exists(candidate) || !reservados.Add(candidate); copy++)
        {
            candidate = Path.Combine(Path.GetDirectoryName(path)!,
                $"{Path.GetFileNameWithoutExtension(path)} ({copy}){Path.GetExtension(path)}");
        }
        return candidate;
    }

    /// <summary>
    /// Troca cada pasta pelos PDFs que estão dentro dela.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A busca nas subpastas depende da escolha na tela. A pasta de saída e
    /// os links para diretórios ficam fora dessa busca.
    /// </para>
    /// <para>
    /// <b>Uma pasta ilegível não derruba o arrasto.</b> Acontece com pasta de
    /// rede fora do ar e com pasta de outro usuário. Sem o <c>catch</c>, o
    /// <c>EnumerateFiles</c> estoura dentro do evento de <c>Drop</c> e o
    /// aplicativo cai — por causa de uma pasta que o usuário nem queria.
    /// </para>
    /// <para>
    /// <b>A ordenação é defensiva e não tem mutação correspondente.</b> No NTFS
    /// o <c>GetFiles</c> já volta em ordem alfabética (a árvore B do índice de
    /// diretório é ordenada), então desligar o <c>Sort</c> não muda nada
    /// observável aqui: seria um mutante equivalente, imortal, aparecendo no
    /// relatório como lacuna de teste. Numa pasta de rede ou num volume FAT a
    /// ordem não é garantida, e é por isso que a linha fica.
    /// </para>
    /// </remarks>
    private static IEnumerable<string> Expandir(
        IReadOnlyList<string> sources, List<(string, string)> skipped, bool recursive, string? outputDirectory,
        CancellationToken token)
    {
        var output = string.IsNullOrWhiteSpace(outputDirectory) ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        foreach (var source in sources)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(source))
            {
                continue;
            }

            if (!Directory.Exists(source))
            {
                yield return source;
                continue;
            }

            var folders = new Stack<string>();
            folders.Push(source);
            int previousSkipped = skipped.Count;
            bool found = false;
            while (folders.TryPop(out var folder))
            {
                token.ThrowIfCancellationRequested();
                string[] files;
                try
                {
                    files = Directory.GetFiles(folder, "*.pdf");
                    if (recursive)
                    {
                        var children = new DirectoryInfo(folder).GetDirectories()
                            .Where(d => !d.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                                !string.Equals(d.FullName, output, StringComparison.OrdinalIgnoreCase));
                        foreach (var child in children.OrderByDescending(d => d.Name, StringComparer.OrdinalIgnoreCase))
                            folders.Push(child.FullName);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    skipped.Add((folder, $"não foi possível ler a pasta: {ex.Message}"));
                    continue;
                }
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                foreach (var file in files)
                {
                    found = true;
                    yield return file;
                }
            }

            if (!found && skipped.Count == previousSkipped)
            {
                // Uma pasta que nao rende nada tem de DIZER isso. Silencio aqui
                // e o usuario arrastando a pasta certa e nao vendo nada
                // acontecer, sem saber se o programa travou.
                skipped.Add((source, "a pasta não tem nenhum PDF."));
            }
        }
    }

    /// <summary>
    /// A saída de um arquivo, ou o motivo da recusa.
    /// </summary>
    private static (string? Saida, string? Motivo) SaidaDe(
        string source, BatchOperation operation, string? outputDirectory, PDFStudio.Office.OfficeExportFormat officeFormat)
    {
        var sufixo = BatchCatalog.SufixoDe(operation);
        var nome = Path.GetFileNameWithoutExtension(source);
        var extensao = operation == BatchOperation.Converter ? OfficeExtension(officeFormat) : Path.GetExtension(source);

        var destino = string.IsNullOrWhiteSpace(outputDirectory)
            ? Path.Combine(
                Path.GetDirectoryName(source) ?? ".",
                nome + sufixo + extensao)
            : Path.Combine(outputDirectory, nome + extensao);

        var cheio = Path.GetFullPath(destino);

        if (string.Equals(cheio, source, StringComparison.OrdinalIgnoreCase))
        {
            return (null,
                "a pasta de saída é a pasta do original: o resultado " +
                "sobrescreveria a origem.");
        }

        return (cheio, null);
    }

    public static string OfficeExtension(PDFStudio.Office.OfficeExportFormat format) => format switch
    {
        PDFStudio.Office.OfficeExportFormat.Word => ".docx",
        PDFStudio.Office.OfficeExportFormat.Excel => ".xlsx",
        PDFStudio.Office.OfficeExportFormat.PowerPoint => ".pptx",
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };
}
