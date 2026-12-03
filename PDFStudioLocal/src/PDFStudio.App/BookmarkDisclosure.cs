using System.Globalization;
using System.Windows.Data;
using PDFStudio.App.ViewModels;
using PDFStudio.DocumentModel;

namespace PDFStudio.App;

public sealed class BookmarkDisclosure : IMultiValueConverter
{
    public object? Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values is [PdfBookmarkNode mark, MainViewModel model, _] ? model.BookmarkExpanded(mark) switch
        { true => "▾", false => "▸", _ => null } : null;

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
