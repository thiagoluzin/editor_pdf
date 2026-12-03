using System.Windows;
using PDFStudio.Analysis;

namespace PDFStudio.App.Services;

internal static class FormattedClipboard
{
    internal static void Write(FormattedSelection formatted)
    {
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, formatted.Text);
        data.SetData(DataFormats.Html, formatted.WindowsHtml());
        Clipboard.SetDataObject(data, true);
    }
}
