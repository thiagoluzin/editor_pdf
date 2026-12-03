using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using PDFStudio.App;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task FillFlatFormKeepsTheDateChosenBeforeMidnightWhenSavingLater() => Sta(async () =>
    {
        using var f = new Fixture();
        var day = new DateOnly(2024, 2, 29);
        await PDFStudio.Core.Forms.FlatFormWriter.WriteAsync(f.Source,1,
            [new("date",40,80,13,PlacedDate:day)],true,Path.Combine(f.Folder,"datado.pdf"),default);
        using var pdf = PdfDocument.Open(Path.Combine(f.Folder,"datado.pdf"));
        Assert.Contains("29/02/2024", pdf.GetPage(1).Text);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task FillFlatFormCanPositionMovePreviewAndSaveWithoutChangingExistingFields(bool flatten) => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "form-button-states.pdf");
        await f.Open();
        var fields = f.Vm.FormFields.Select(field => (field.Name, field.Value)).ToArray();
        Assert.NotEmpty(fields);
        var original = await File.ReadAllBytesAsync(f.Source);
        Exception? dialogError = null;
        await f.Vm.FillFlatFormAsync((source, viewer, page) =>
        {
            var dialog = new FlatFormWindow(source, viewer, page) { Left = -20000, ShowActivated = false };
            dialog.Loaded += async (_, _) =>
            {
                try
                {
                    dialog.Value.Text = "Pedido confirmado";
                    dialog.X.Text = "30";
                    dialog.Y.Text = "55";
                    await dialog.PlaceAsync(false);
                    Assert.True(dialog.Marks.Count == 1, dialog.Status.Text);
                    dialog.Y.Text = "90";
                    await dialog.PlaceAsync(true);
                    Assert.Equal(90, Assert.Single(dialog.Marks).Y);
                    dialog.Kind.SelectedItem = dialog.Kind.Items.Cast<ComboBoxItem>().Single(item => Equals(item.Tag, "cross"));
                    dialog.X.Text = "180";
                    await dialog.PlaceAsync(false);
                    Assert.True(dialog.Marks.Count == 2, dialog.Status.Text);
                    dialog.Kind.SelectedItem = dialog.Kind.Items.Cast<ComboBoxItem>().Single(item => Equals(item.Tag, "initials"));
                    dialog.DrawButton.IsChecked = true;
                    dialog.Ink.Strokes.Add(new Stroke(new StylusPointCollection(
                        [new StylusPoint(12, 35), new StylusPoint(24, 10), new StylusPoint(36, 35), new StylusPoint(48, 14)])));
                    dialog.X.Text = "55";
                    dialog.Y.Text = "135";
                    await dialog.PlaceAsync(false);
                    Assert.True(dialog.Marks.Count == 3, dialog.Status.Text);
                    Assert.NotEmpty(dialog.Marks[2].Picture!);
                    dialog.Flatten.IsChecked = flatten;
                    dialog.Accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch (Exception ex) { dialogError = ex; dialog.Close(); }
            };
            return dialog.ShowDialog() == true ? new(dialog.Marks, flatten) : null;
        });
        Assert.Null(dialogError);
        Assert.True(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage ?? f.Vm.StatusText);
        Assert.Equal(original, await File.ReadAllBytesAsync(f.Source));
        f.Vm.UndoCommand.Execute(null);
        Assert.Equal("Preencher e assinar", f.Vm.NextRedoDescription);
        f.Vm.RedoCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        await f.Vm.OpenFileAsync(f.Source);
        await f.Vm.PrepareTextSearchAsync();
        Assert.Equal(fields, f.Vm.FormFields.Select(field => (field.Name, field.Value)).ToArray());
        using var baseline = PdfDocument.Open(original);
        using var pdf = PdfDocument.Open(f.Source);
        var saved = pdf.GetPage(1);
        Assert.Equal(baseline.GetPage(1).GetAnnotations().Count() + (flatten ? 0 : 3), saved.GetAnnotations().Count());
        if (flatten) Assert.Contains("Pedido confirmado", saved.Text);
    });
}
