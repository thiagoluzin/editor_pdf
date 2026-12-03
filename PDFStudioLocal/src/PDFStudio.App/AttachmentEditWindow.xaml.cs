using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PDFStudio.Core.Pdf;

namespace PDFStudio.App;

public partial class AttachmentEditWindow : Window
{
    internal PdfPortfolio.AttachmentChange? Choice { get; private set; }
    internal AttachmentEditWindow(IReadOnlyList<PdfPortfolio.Member> members)
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .92);
        Members.ItemsSource = members;
        Members.SelectedIndex = members.Count == 0 ? -1 : 0;
        RefreshSelection();
    }
    private void ChooseMember(object sender, SelectionChangedEventArgs e) => RefreshSelection();
    private void RefreshSelection()
    {
        var member = Members.SelectedItem as PdfPortfolio.Member;
        Describe.IsEnabled = Remove.IsEnabled = Associate.IsEnabled = Relationship.IsEnabled = member is not null;
        Relationship.SelectedValue = member?.Relationship ?? "Unspecified";
        Description.Text = member?.Description ?? "";
    }
    private void AddFile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Adicionar arquivo ao PDF" };
        if (dialog.ShowDialog(this) != true) return;
        Choice = new("add", File: dialog.FileName);
        DialogResult = true;
    }
    private void SaveDescription(object sender, RoutedEventArgs e)
    {
        if (Members.SelectedItem is not PdfPortfolio.Member member) return;
        Choice = new("describe", member.Key, Description: Description.Text);
        DialogResult = true;
    }
    private void SaveRelationship(object sender, RoutedEventArgs e)
    {
        if (Members.SelectedItem is not PdfPortfolio.Member member || Relationship.SelectedValue is not string relation) return;
        Choice = new("associate", member.Key, Relationship: relation);
        DialogResult = true;
    }

    private void RemoveFile(object sender, RoutedEventArgs e)
    {
        if (Members.SelectedItem is not PdfPortfolio.Member member) return;
        Choice = new("remove", member.Key);
        DialogResult = true;
    }
}
