using System.IO;
using System.Windows;

namespace PDFStudio.App.Services;

public interface IProtectedDocumentEditor
{
    bool OpenProtectedDocument(string path);
}

internal sealed class ProtectedDocumentEditor : IProtectedDocumentEditor
{
    public bool OpenProtectedDocument(string path)
    {
        var window = new PdfCraftDesktopWindow(PdfCraftDesktopWindow.FindDesktop(), path)
        {
            Owner = MainWindow.ActiveDialogOwner,
            Title = Path.GetFileName(path) + " · Documento protegido"
        };
        window.ReturnOtherFile.Visibility = Visibility.Collapsed;
        window.ShowDialog();
        return window.ResultPath is not null;
    }
}
