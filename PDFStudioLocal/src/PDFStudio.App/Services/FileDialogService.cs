using System.IO;
using Microsoft.Win32;
using PDFStudio.Compression;
using PDFStudio.Core.Pdf;
using PDFStudio.Office;
using PDFStudio.UI.Batch;
using PDFStudio.UI.Compression;
using PDFStudio.UI.Merge;
using PDFStudio.UI.Split;
using PDFStudio.UI.Viewing;

namespace PDFStudio.App.Services;

/// <inheritdoc cref="IFileDialogService"/>
/// <remarks>
/// Implementa também <see cref="IImageFileDialogs"/> (S14d), o
/// <see cref="IMergeFileDialog"/> (S16), o <see cref="IBatchFileDialog"/>
/// (S26), o <see cref="ICompressionTargetPicker"/> (S24) e o
/// <see cref="ISplitFileDialog"/>: os diálogos são do mesmo dono — o App é
/// quem conhece <c>Microsoft.Win32</c>, e a UI só vê a interface.
/// </remarks>
public sealed class FileDialogService
    : IFileDialogService, IImageFileDialogs, IMergeFileDialog, IBatchFileDialog,
      ICompressionTargetPicker, ISplitFileDialog
{
    private readonly Func<SaveFileDialog, bool?> _showSaveDialog;

    public FileDialogService() : this(static dialog => dialog.ShowDialog()) { }

    public PdfOptimizationOptions? ChooseOptimization(PdfOptimizationOptions current)
    {
        var owner = System.Windows.Application.Current?.Windows.OfType<BatchWindow>().FirstOrDefault(w => w.IsActive);
        var window = new OptimizeCopyWindow(current) { Owner = (System.Windows.Window?)owner ?? MainWindow.ActiveDialogOwner };
        return window.ShowDialog() == true ? window.Options : null;
    }

    internal FileDialogService(Func<SaveFileDialog, bool?> showSaveDialog)
    {
        ArgumentNullException.ThrowIfNull(showSaveDialog);
        _showSaveDialog = showSaveDialog;
    }

    public string? OpenPdf()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Abrir PDF",
            Filter = "Documentos PDF (*.pdf)|*.pdf|Todos os arquivos (*.*)|*.*",
            DefaultExt = ".pdf",
            CheckFileExists = true,
            Multiselect = false,
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? SavePdfAs(string? initialPath)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Salvar PDF",
            Filter = "Documentos PDF (*.pdf)|*.pdf",
            DefaultExt = ".pdf",
            AddExtension = true,
        };

        if (!string.IsNullOrEmpty(initialPath))
        {
            dialog.FileName = Path.GetFileName(initialPath);
            var directory = Path.GetDirectoryName(initialPath);
            if (!string.IsNullOrEmpty(directory))
            {
                dialog.InitialDirectory = directory;
            }
        }
        else
        {
            dialog.FileName = "documento.pdf";
        }

        return _showSaveDialog(dialog) == true ? dialog.FileName : null;
    }

    /// <inheritdoc cref="IImageFileDialogs.OpenImage"/>
    public string? OpenImage()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Abrir imagem",
            // Os formatos que o motor sabe converter. O filtro ajuda a escolher;
            // quem decide e o ImageStreamBuilder, pelo conteudo.
            Filter = "Imagens (*.png;*.jpg;*.jpeg;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif|" +
                "Todos os arquivos (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    /// <inheritdoc cref="IImageFileDialogs.SaveImageAs"/>
    public string? SaveImageAs(string suggestedFileName)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Extrair imagem",
            // A extração NAO converte: os bytes saem no formato em que estao no
            // PDF. O filtro lista os dois formatos possiveis, e o nome sugerido
            // ja vem com a extensao certa.
            Filter = "Imagem (*.png;*.jpg)|*.png;*.jpg|Todos os arquivos (*.*)|*.*",
            AddExtension = true,
            FileName = string.IsNullOrWhiteSpace(suggestedFileName) ? "imagem" : suggestedFileName,
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    /// <inheritdoc cref="IMergeFileDialog.SelectFiles"/>
    /// <remarks>
    /// S16: selecao multi-arquivo para o merge. O filtro so ajuda a escolher;
    /// quem decide o que cada arquivo vira (PDF/imagem/texto/Office) e o
    /// <c>MergePipeline</c>, pela extensao e pelo conteudo.
    /// </remarks>
    public IReadOnlyList<string>? SelectFiles()
    {
        var office = string.Join(";", PDFStudio.Core.Merge.MergeItem.OfficeExtensions.Order().Select(ext => "*" + ext));
        var supported = "*.pdf;*.ps;*.eps;*.png;*.jpg;*.jpeg;*.webp;*.tiff;*.tif;*.bmp;*.txt;" + office;
        var dialog = new OpenFileDialog
        {
            Title = "Adicionar arquivos ao PDF",
            Filter = $"Todos os suportados|{supported}|" +
                     "Documentos PDF (*.pdf)|*.pdf|" +
                     "PostScript (*.ps;*.eps)|*.ps;*.eps|" +
                     "Imagens (*.png;*.jpg;*.jpeg;*.webp;*.tiff;*.tif;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.tiff;*.tif;*.bmp|" +
                     "Texto (*.txt)|*.txt|" +
                     "Markdown e HTML|*.md;*.markdown;*.htm;*.html|" +
                     $"Documentos, planilhas e apresentações|{office}|" +
                     "Todos os arquivos (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = true,
        };

        return dialog.ShowDialog() == true ? dialog.FileNames : null;
    }

    /// <inheritdoc cref="IMergeFileDialog.SelectOutputPath"/>
    /// <remarks>
    /// S16: destino do PDF unificado. SaveFileDialog ja valida a extensao e
    /// propoe nome — o pipeline so grava se o usuario confirmar.
    /// </remarks>
    public string? SelectOutputPath()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Salvar PDF",
            Filter = "Documentos PDF (*.pdf)|*.pdf",
            DefaultExt = ".pdf",
            AddExtension = true,
            FileName = "documento-unificado.pdf",
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    /// <inheritdoc cref="IBatchFileDialog.SelectPdfs"/>
    /// <remarks>
    /// S26: só PDF. O filtro não é enfeite — o <c>BatchPlanner</c> recusa
    /// qualquer outra extensão, e deixar escolher um <c>.docx</c> aqui só
    /// produziria uma linha de recusa no relatório final.
    /// </remarks>
    public IReadOnlyList<string>? SelectPdfs()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Adicionar PDFs ao lote",
            Filter = "Documentos PDF (*.pdf)|*.pdf|Todos os arquivos (*.*)|*.*",
            DefaultExt = ".pdf",
            CheckFileExists = true,
            Multiselect = true,
        };

        return dialog.ShowDialog() == true ? dialog.FileNames : null;
    }

    /// <inheritdoc cref="IBatchFileDialog.SelectFolder"/>
    /// <remarks>
    /// S26: serve para dois lugares — "adicionar pasta" (o planejador troca a
    /// pasta pelos PDFs de dentro) e "pasta de saída".
    /// </remarks>
    public string? SelectFolder()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Escolher pasta",
            Multiselect = false,
        };

        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Fase 6: o destino do DOCX/XLSX/PPTX. A extensao, o filtro e o titulo saem
    /// do formato pedido — o chamador nao escolhe o que o dialogo oferece, e por
    /// isso o arquivo gravado nao pode sair com a extensao de outro formato.
    /// </remarks>
    public string? SaveOfficeAs(OfficeExportFormat format, string? filePath)
    {
        var (titulo, extensao, filtro) = format switch
        {
            OfficeExportFormat.Word =>
                ("Exportar para Word", ".docx", "Documento do Word (*.docx)|*.docx"),

            OfficeExportFormat.Excel =>
                ("Exportar para Excel", ".xlsx", "Planilha do Excel (*.xlsx)|*.xlsx"),

            OfficeExportFormat.PowerPoint =>
                ("Exportar para PowerPoint", ".pptx", "Apresentacao do PowerPoint (*.pptx)|*.pptx"),

            _ => throw new ArgumentOutOfRangeException(
                nameof(format), format, "formato de exportacao desconhecido."),
        };

        // Mesmo nome do PDF com a extensao nova: "nota-fiscal.pdf" vira
        // "nota-fiscal.docx". Nome generico obrigaria o usuario a redigitar o que
        // ele ja tinha escrito no arquivo de origem.
        var nome = string.IsNullOrWhiteSpace(filePath)
            ? "documento"
            : Path.GetFileNameWithoutExtension(filePath);

        var dialog = new SaveFileDialog
        {
            Title = titulo,
            Filter = filtro,
            DefaultExt = extensao,
            AddExtension = true,
            FileName = nome + extensao,
        };

        if (!string.IsNullOrWhiteSpace(filePath) &&
            Path.GetDirectoryName(filePath) is { Length: > 0 } pasta)
        {
            dialog.InitialDirectory = pasta;
        }

        return _showSaveDialog(dialog) == true ? dialog.FileName : null;
    }

    /// <inheritdoc cref="ICompressionTargetPicker.EscolherDestino"/>
    /// <remarks>
    /// <b>O nome sugerido não é o do original, e isso é o ponto.</b> O nome vem
    /// de <see cref="CompressionOutput.SugerirCaminho"/>; se fosse o caminho do
    /// próprio documento, aceitar o diálogo sem editar nada gravaria por cima da
    /// origem — que é justamente o arquivo que a compressão promete não tocar.
    /// </remarks>
    public string? EscolherDestino(string filePath) =>
        SavePdfAs(CompressionOutput.SugerirCaminho(PDFStudio.Core.Editing.EditableCopyPreparer.SugerirCaminhoDeGravacao(filePath)));

    /// <inheritdoc cref="ISplitFileDialog.OpenSourcePdf"/>
    public string? OpenSourcePdf() => OpenPdf();

    /// <inheritdoc cref="ISplitFileDialog.SelectOutputFolder"/>
    public string? SelectOutputFolder() => SelectFolder();
}
