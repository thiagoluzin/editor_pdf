namespace PDFStudio.Batch;

/// <summary>Operações que o lote sabe aplicar.</summary>
public enum BatchOperation
{
    Comprimir,
    Ocr,
    Converter,
    Proteger,
    Mesclar,
    TarjarTexto,
    Otimizar,
}

/// <summary>
/// Um arquivo do lote, com a saída já decidida.
/// </summary>
/// <param name="SourcePath">Arquivo de origem (nunca é modificado).</param>
/// <param name="OutputPath">Saída, decidida pelo planejador.</param>
/// <param name="Operation">O que fazer.</param>
public sealed record BatchItem(string SourcePath, string OutputPath, BatchOperation Operation)
{
    public IReadOnlyList<string> MergeSources { get; init; } = [];
}

/// <summary>
/// O que o planejador aceitou e o que recusou.
/// </summary>
/// <param name="Items">Itens prontos para executar.</param>
/// <param name="Skipped">Arquivos de fora, cada um com o motivo.</param>
public sealed record BatchPlan(
    IReadOnlyList<BatchItem> Items,
    IReadOnlyList<(string Path, string Motivo)> Skipped)
{
    /// <summary>
    /// Os arquivos que ficaram de fora, com o motivo — ou string vazia.
    /// </summary>
    /// <remarks>
    /// <b>O que não entrou no lote também é resultado.</b> O usuário arrastou
    /// uma pasta com um <c>.docx</c> no meio: se o programa só disser "97 de 97
    /// concluídos", ele vai acreditar que o <c>.docx</c> foi processado e
    /// descobrir o contrário quando precisar dele. A recusa precisa de nome e
    /// motivo tanto quanto a falha.
    /// </remarks>
    public string ToDisplayText()
    {
        if (Skipped.Count == 0)
        {
            return string.Empty;
        }

        var linhas = new List<string> { $"{Skipped.Count} arquivo(s) ficaram de fora:" };
        foreach (var (caminho, motivo) in Skipped)
        {
            linhas.Add($"  {Path.GetFileName(caminho)}: {motivo}");
        }

        return string.Join(Environment.NewLine, linhas);
    }
}

/// <summary>
/// Progresso do lote.
/// </summary>
/// <param name="Concluidas">Itens já terminados (bom ou com falha).</param>
/// <param name="Total">Total de itens.</param>
/// <param name="Atual">Arquivo em curso, para a barra não ficar muda.</param>
public sealed record BatchProgress(int Concluidas, int Total, string? Atual)
{
    /// <summary>Fração concluída, de 0 a 1.</summary>
    public double Fracao => Total <= 0 ? 1.0 : Concluidas / (double)Total;
}

/// <summary>
/// O resultado de rodar o lote.
/// </summary>
/// <param name="Concluidos">Quantos terminaram bem.</param>
/// <param name="Falhas">Cada falha com o motivo — o relatório final.</param>
/// <param name="Cancelado">Se o lote parou porque foi cancelado.</param>
public sealed record BatchReport(
    int Concluidos,
    IReadOnlyList<(string Path, string Motivo)> Falhas,
    bool Cancelado)
{
    /// <summary>Verdadeiro quando nada falhou e nada foi cancelado.</summary>
    public bool Ok => Falhas.Count == 0 && !Cancelado;
    public IReadOnlyList<string> Publicados { get; init; } = [];

    /// <summary>
    /// O relatório como o usuário lê no fim.
    /// </summary>
    /// <remarks>
    /// <b>Cada falha vem com o nome do arquivo e o motivo.</b> "3 falha(s)" não
    /// é um relatório: num lote de cem arquivos, o usuário precisa saber
    /// <i>quais</i> três e <i>por quê</i> para decidir o que fazer com eles —
    /// refazer, corrigir ou aceitar. É a mesma regra do progresso por arquivo
    /// da S16 (armadilha 19): a barra sozinha não diz onde travou.
    /// <para>
    /// Fica aqui, e não na tela, porque o relatório é o <b>único</b> produto do
    /// lote que sobrevive ao fechamento da janela: quem copia o texto para um
    /// e-mail está levando esta string.
    /// </para>
    /// </remarks>
    public string ToDisplayText()
    {
        var linhas = new List<string> { $"{Concluidos} arquivo(s) concluído(s)." };
        linhas.AddRange(Publicados);

        if (Falhas.Count > 0)
        {
            linhas.Add($"{Falhas.Count} falha(s):");
            foreach (var (caminho, motivo) in Falhas)
            {
                linhas.Add($"  {Path.GetFileName(caminho)}: {motivo}");
            }
        }

        if (Cancelado)
        {
            // Dizer que cancelou NAO basta: o usuario precisa saber o que isso
            // significa para os arquivos que ele nao ve na lista acima.
            linhas.Add(
                "Cancelado pelo usuário. Os arquivos que não aparecem nesta " +
                "lista não foram gravados; nenhum deles ficou pela metade.");
        }

        return string.Join(Environment.NewLine, linhas);
    }
}

/// <summary>
/// Ajustes da execução.
/// </summary>
/// <param name="Parallelism">
/// Quantos arquivos em paralelo. O padrão é metade dos núcleos: mais que isso
/// briga por disco e memória sem ganhar tempo, porque cada item é
/// predominantemente E/S.
/// </param>
public sealed record BatchOptions(int? Parallelism = null)
{
    /// <summary>
    /// Paralelismo padrão: metade dos núcleos, no mínimo 1.
    /// </summary>
    public int Efetivo => Parallelism is null or <= 0
        ? Math.Max(1, Environment.ProcessorCount / 2)
        : Parallelism.Value;
}
