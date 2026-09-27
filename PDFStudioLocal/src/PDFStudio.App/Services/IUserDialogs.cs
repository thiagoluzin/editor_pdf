using System.Windows;

namespace PDFStudio.App.Services;

/// <summary>Application decisions, injectable for session-level regression tests.</summary>
public interface IUserDialogs
{
    MessageBoxResult Show(string text, string caption, MessageBoxButton buttons = MessageBoxButton.OK,
        MessageBoxImage icon = MessageBoxImage.None, MessageBoxResult defaultResult = MessageBoxResult.None);
}

public sealed class UserDialogs : IUserDialogs
{
    public MessageBoxResult Show(string text, string caption, MessageBoxButton buttons = MessageBoxButton.OK,
        MessageBoxImage icon = MessageBoxImage.None, MessageBoxResult defaultResult = MessageBoxResult.None)
        => MessageBox.Show(text, caption, buttons, icon, defaultResult);
}
