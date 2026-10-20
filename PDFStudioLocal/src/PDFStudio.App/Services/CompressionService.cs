using System.IO;
using PDFStudio.Compression;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.UI.Compression;
using SkiaSharp;

namespace PDFStudio.App.Services;

/// <summary>
/// Liga o diálogo de compressão ao motor (S24).
/// </summary>
/// <remarks>
/// <b>Sem decisão nenhuma aqui.</b> Estimar é <see cref="CompressionPreviewer"/>,
/// medir os streams é <see cref="PdfImageStreamSizer"/>, comprimir é
/// <see cref="ICompressionWriter"/> e dizer o resultado é
/// <c>CompressionReport</c> — todos no motor e cobertos pela suíte. Esta classe
/// existe só porque o ViewModel não pode conhecer o PDFium nem o analisador.
/// </remarks>
public sealed class CompressionService : ICompressionService
{
    private readonly IPdfDocumentService _documentos;
    private readonly ICompressionWriter _escritor;
    private readonly IImageStreamSizer _medidor;

    public CompressionService(
        IPdfDocumentService documentos,
        ICompressionWriter escritor,
        IImageStreamSizer medidor)
    {
        ArgumentNullException.ThrowIfNull(documentos);
        ArgumentNullException.ThrowIfNull(escritor);
        ArgumentNullException.ThrowIfNull(medidor);

        _documentos = documentos;
        _escritor = escritor;
        _medidor = medidor;
    }

    /// <inheritdoc />
    public CompressionPreview? Estimar(string pdfPath, IReadOnlyList<PageModel> paginas)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        ArgumentNullException.ThrowIfNull(paginas);

        var tamanho = new FileInfo(pdfPath).Length;

        // O tamanho de cada stream não está no modelo: quem mede abre o arquivo.
        // Sem este mapa todos os perfis sairiam sem estimativa — o recurso
        // existiria e nunca funcionaria.
        var tamanhos = _medidor.Medir(pdfPath, paginas);

        return CompressionPreviewer.Build(paginas, tamanho, tamanhos);
    }

    /// <inheritdoc />
    public CompressionResult Comprimir(
        string pdfPath,
        IReadOnlyList<PageModel> paginas,
        string destino,
        CompressionProfile perfil,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // `compact: true` é obrigatório neste caminho: sem a reescrita final o
        // arquivo CRESCE, porque a atualização incremental deixa os objetos
        // antigos no prefixo. Um diálogo de compressão que devolvesse um arquivo
        // maior seria lido como defeito do programa.
        // The writer cannot interrupt every native operation. Stage its result
        // so closing the dialog before the commit never publishes a late output.
        var staged = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destino))!,
            $".pdfstudio-compress-{Guid.NewGuid():N}.pdf");
        try
        {
            var result = _escritor.Write(pdfPath, staged, paginas, perfil, compact: true);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(staged, destino, overwrite: true);
            return result with { OutputPath = destino };
        }
        finally
        {
            if (File.Exists(staged)) File.Delete(staged);
        }
    }

    /// <inheritdoc />
    public SKBitmap Renderizar(string pdfPath, int pageIndex, CancellationToken cancellationToken)
    {
        // O bitmap é alocado pelo Skia e o PDFium desenha dentro dele: ele
        // sobrevive ao fechamento do documento, que é o que permite abrir,
        // renderizar e fechar numa chamada só.
        using var documento = _documentos.Open(pdfPath);
        return documento.RenderPage(pageIndex, 1.0, cancellationToken);
    }
}
