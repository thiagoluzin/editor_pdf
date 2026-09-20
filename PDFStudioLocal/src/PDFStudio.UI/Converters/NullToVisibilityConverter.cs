using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace PDFStudio.UI.Converters;

/// <summary>
/// Converte <c>null</c> em <see cref="Visibility.Collapsed"/> e qualquer
/// valor em <see cref="Visibility.Visible"/>.
/// </summary>
/// <remarks>
/// O par do <c>BooleanToVisibility</c> da casa para conteúdo opcional:
/// avisos, resumos e imagens que só existem depois de uma ação (S20c).
/// </remarks>
public sealed class NullToVisibilityConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is null ? Visibility.Collapsed : Visibility.Visible;

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
