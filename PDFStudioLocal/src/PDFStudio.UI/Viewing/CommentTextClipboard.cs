using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PDFStudio.UI.Viewing;

public static class CommentTextClipboard
{
    public static RoutedUICommand Copy { get; } = new("Copiar texto do comentário", nameof(Copy), typeof(CommentTextClipboard));
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached("Text", typeof(string),
        typeof(CommentTextClipboard), new PropertyMetadata(null, OnTextChanged));

    public static string? GetText(DependencyObject item) => (string?)item.GetValue(TextProperty);
    public static void SetText(DependencyObject item, string? value) => item.SetValue(TextProperty, value);

    private static void OnTextChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        if (target is FrameworkElement row)
            row.ContextMenu = e.NewValue is string { Length: > 0 } text ? MenuFor(row, text) : null;
    }

    internal static ContextMenu MenuFor(FrameworkElement target, string text)
    {
        var menu = new ContextMenu { PlacementTarget = target };
        menu.Items.Add(new MenuItem { Header = Copy.Text, Command = Copy, CommandTarget = target, CommandParameter = text });
        return menu;
    }

    public static void Register(Window window, Action<string>? copy = null, Func<object,string?,string?>? selectedText = null)
    {
        copy ??= Clipboard.SetText;
        string? TextFor(object source, object parameter) => selectedText is null ? parameter as string : selectedText(source, parameter as string);
        window.CommandBindings.Add(new CommandBinding(Copy, (_, e) =>
        {
            try { if (TextFor(e.OriginalSource, e.Parameter) is { Length: > 0 } text) copy(text); }
            catch (COMException) { MessageBox.Show(window, "A área de transferência está ocupada. Tente novamente.", Copy.Text); }
            e.Handled = true;
        }, (_, e) => { e.CanExecute = TextFor(e.OriginalSource, e.Parameter) is { Length: > 0 }; e.Handled = true; }));
    }
}
