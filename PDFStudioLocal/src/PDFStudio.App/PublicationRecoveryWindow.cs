using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PDFStudio.Core.Editing;

namespace PDFStudio.App;

/// <summary>Startup report and explicit copy-out for ambiguous interrupted saves.</summary>
public sealed class PublicationRecoveryWindow : Window
{
    public PublicationRecoveryWindow(PublicationRecovery recovery, IReadOnlyList<PublicationRecoveryItem> items)
    {
        Title = "Recuperação de gravações — PDF Studio Local";
        Width = 760; Height = 540; MinWidth = 560; MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "ShellBackgroundBrush");
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock
        {
            Text = "Gravações interrompidas", FontSize = 22, Margin = new Thickness(0, 0, 0, 12)
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Destinos existentes não são substituídos pela recuperação. Em caso de conflito, salve uma cópia para comparar. " +
                "Este recurso recupera PDFs já preparados para salvar; não recupera todas as edições que estavam somente na memória.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16)
        });
        foreach (var item in items)
        {
            panel.Children.Add(new TextBlock
            {
                Text = $"{item.Destination ?? item.JournalPath}\n{item.Message}\nRegistro: {item.JournalPath}",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8)
            });
            if (item.PreservedRevision is null) continue;
            var copy = new Button { Content = "Salvar revisão preservada em outro arquivo…", HorizontalAlignment = HorizontalAlignment.Left };
            copy.Click += async (_, _) =>
            {
                var dialog = new SaveFileDialog
                {
                    Filter = "Documento PDF (*.pdf)|*.pdf", DefaultExt = ".pdf", AddExtension = true,
                    FileName = Path.GetFileNameWithoutExtension(item.Destination) + "-recuperado.pdf",
                    InitialDirectory = Path.GetDirectoryName(item.Destination), OverwritePrompt = true
                };
                if (dialog.ShowDialog(this) != true) return;
                copy.IsEnabled = false;
                try
                {
                    await Task.Run(() => recovery.CopyPreservedRevision(item.JournalPath, dialog.FileName));
                    if (IsVisible) MessageBox.Show(this, $"Cópia salva: {dialog.FileName}\nO destino anterior e o registro foram preservados.",
                        "Recuperação", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    Serilog.Log.Error(ex, "Falha ao copiar revisão recuperável.");
                    if (IsVisible) MessageBox.Show(this, $"Não foi possível copiar. Escolha um nome que ainda não exista.\n{ex.Message}",
                        "Recuperação", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                finally { copy.IsEnabled = true; }
            };
            panel.Children.Add(copy);
        }
        var close = new Button { Content = "Continuar no editor", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        close.Click += (_, _) => Close();
        panel.Children.Add(close);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }
}
