using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace PDFStudio.UI.Converters;

/// <summary>
/// Inverso do <see cref="BooleanToVisibilityConverter"/> do WPF:
/// <c>true</c> fica <c>Collapsed</c>. Serve para o estado vazio (mostrar
/// "nenhum documento" enquanto nao ha documento).
/// </summary>
public sealed class InverseBooleanToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var visible = value is true;
        return visible ? Visibility.Collapsed : Visibility.Visible;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value is Visibility.Collapsed or Visibility.Hidden;
    }
}
