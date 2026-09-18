namespace PDFStudio.DocumentModel;

/// <summary>
/// O documento inteiro, ja transformado em objetos internos.
/// </summary>
/// <remarks>
/// Este e o <b>Document Object Model</b> da arquitetura: tudo depois da S07
/// (classificacao, overlay, edicao, exportacao) consome este modelo, e nao o
/// PdfPig. Nenhuma UI, nenhuma escrita e nenhuma classificacao de pagina nesta
/// sessao — a classificacao e a S08.
/// </remarks>
public sealed class PdfDocumentModel
{
    /// <summary>Caminho do arquivo analisado.</summary>
    public required string FilePath { get; init; }

    /// <summary>Numero de paginas (0 quando o documento nao pode ser aberto).</summary>
    public int PageCount { get; init; }

    public IReadOnlyList<PageModel> Pages { get; init; } = [];

    /// <summary>Versao declarada no cabecalho do PDF (ex.: 1.7).</summary>
    public double PdfVersion { get; init; }

    /// <summary>
    /// Verdadeiro quando o arquivo esta criptografado e nenhuma senha foi
    /// fornecida. Nesse caso <see cref="Pages"/> vem vazio: o PdfPig lanca
    /// <c>PdfDocumentEncryptedException</c> na abertura (medido em
    /// <c>sample-04-protegido.pdf</c>) e o analyzer <b>nao</b> pode derrubar.
    /// A leitura com senha e escopo da S25.
    /// </summary>
    public bool IsEncrypted { get; init; }

    /// <summary>Diagnosticos do documento (sem pagina associada).</summary>
    public IReadOnlyList<AnalysisDiagnostic> Diagnostics { get; init; } = [];

    /// <summary>Tempo gasto na analise, em milissegundos.</summary>
    public double ElapsedMilliseconds { get; init; }

    /// <summary>Todos os objetos de texto do documento, em ordem de pagina.</summary>
    public IEnumerable<TextObject> AllTextObjects => Pages.SelectMany(p => p.TextObjects);

    /// <summary>Todos os diagnosticos (documento + paginas).</summary>
    public IEnumerable<AnalysisDiagnostic> AllDiagnostics =>
        Diagnostics.Concat(Pages.SelectMany(p => p.Diagnostics));

    public bool HasErrors => AllDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);

    public override string ToString() =>
        $"{Path.GetFileName(FilePath)}: {PageCount} pagina(s), " +
        $"{Pages.Sum(p => p.TextObjects.Count)} bloco(s) de texto, " +
        $"{Pages.Sum(p => p.ImageObjects.Count)} imagem(ns)" +
        (IsEncrypted ? " [criptografado]" : string.Empty);
}
