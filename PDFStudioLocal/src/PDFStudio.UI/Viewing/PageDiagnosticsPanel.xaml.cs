using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace PDFStudio.UI.Viewing;

/// <summary>
/// Painel de diagnostico por pagina (F8). Nao tem regra de negocio: so mantem a
/// linha da pagina atual a vista. O trabalho esta no
/// <see cref="PageDiagnosticsViewModel"/>.
/// </summary>
public partial class PageDiagnosticsPanel : UserControl
{
    public PageDiagnosticsPanel()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private PageDiagnosticsViewModel? ViewModel => DataContext as PageDiagnosticsViewModel;

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is PageDiagnosticsViewModel previous)
        {
            previous.PropertyChanged -= OnViewModelPropertyChanged;
        }

        if (e.NewValue is PageDiagnosticsViewModel current)
        {
            current.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PageDiagnosticsViewModel.CurrentPageIndex)
            || ViewModel is null)
        {
            return;
        }

        var index = ViewModel.CurrentPageIndex;
        if (index < 0 || index >= ViewModel.Rows.Count)
        {
            return;
        }

        // O container so existe depois do layout da lista: empurrar para o fim
        // da fila evita pedir BringIntoView de um item que ainda nao foi gerado.
        Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() =>
            {
                if (RowsItems.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement element)
                {
                    element.BringIntoView();
                }
            }));
    }
}
