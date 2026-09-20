using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace PDFStudio.UI.Converters;

/// <summary>
/// Converte <c>null</c> ou <see cref="string.Empty"/> em
/// <see cref="Visibility.Collapsed"/> e qualquer outro texto em
/// <see cref="Visibility.Visible"/>.
/// </summary>
/// <remarks>
/// O motivo do painel vazio da S20c só existe quando há algo a explicar —
/// com a lista cheia, o texto some e o espaço volta para a lista.
/// </remarks>
public sealed class StringNotEmptyToVisibilityConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        string.IsNullOrEmpty(value as string) ? Visibility.Collapsed : Visibility.Visible;

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
