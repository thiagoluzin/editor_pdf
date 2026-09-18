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
        string? outputDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(sources);

        var items = new List<BatchItem>();
        var skipped = new List<(string, string)>();
        var vistos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // A expansao das pastas acontece ANTES do laco: assim o laco continua
        // sabendo lidar com uma coisa so — um caminho de arquivo candidato.
        foreach (var source in Expandir(sources, skipped))
        {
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

            var (saida, motivo) = SaidaDe(cheio, operation, outputDirectory);
            if (saida is null)
            {
                skipped.Add((source, motivo!));
                continue;
            }

            items.Add(new BatchItem(cheio, saida, operation));
        }

        return new BatchPlan(items, skipped);
    }

    /// <summary>
    /// Troca cada pasta pelos PDFs que estão dentro dela.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Não é recursivo, de propósito.</b> Arrastar a pasta "Documentos" de
    /// alguém traria o disco inteiro para a fila — e a primeira coisa que o
    /// usuário veria seria uma barra de progresso de horas que ele não pediu.
    /// Uma pasta, um nível: se ele quiser o resto, arrasta a subpasta.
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
        IReadOnlyList<string> sources, List<(string, string)> skipped)
    {
        foreach (var source in sources)
        {
            if (string.IsNullOrWhiteSpace(source))
            {
                continue;
            }

            if (!Directory.Exists(source))
            {
                yield return source;
                continue;
            }

            string[] dentro;
            try
            {
                dentro = Directory.GetFiles(
                    source, "*.pdf", SearchOption.TopDirectoryOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped.Add((source, $"não foi possível ler a pasta: {ex.Message}"));
                continue;
            }

            if (dentro.Length == 0)
            {
                // Uma pasta que nao rende nada tem de DIZER isso. Silencio aqui
                // e o usuario arrastando a pasta certa e nao vendo nada
                // acontecer, sem saber se o programa travou.
                skipped.Add((source, "a pasta não tem nenhum PDF."));
                continue;
            }

            Array.Sort(dentro, StringComparer.OrdinalIgnoreCase);
            foreach (var arquivo in dentro)
            {
                yield return arquivo;
            }
        }
    }

    /// <summary>
    /// A saída de um arquivo, ou o motivo da recusa.
    /// </summary>
    private static (string? Saida, string? Motivo) SaidaDe(
        string source, BatchOperation operation, string? outputDirectory)
    {
        var sufixo = BatchCatalog.SufixoDe(operation);
        var nome = Path.GetFileNameWithoutExtension(source);
        var extensao = Path.GetExtension(source);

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
}
