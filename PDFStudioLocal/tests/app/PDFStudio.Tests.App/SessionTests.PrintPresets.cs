using System.Printing;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.App;
using PDFStudio.App.Services;
using PDFStudio.Core.Pdf;
using PDFStudio.Rendering;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task DocumentPrintPresetsSurviveSavingAndInitializeBothPrintDialogs() => Sta(async () =>
    {
        using var f = new Fixture();
        var original = File.ReadAllBytes(f.Source);
        await f.Open();
        var expected = new PdfPrintPreferences("DuplexFlipShortEdge",3,true,true,"1,3");
        await f.Vm.ShowDocumentPropertiesAsync(async (source,name) =>
        {
            var window = new DocumentPropertiesWindow(source,name,null) { Left = -18000, ShowInTaskbar = false };
            try
            {
                window.Show();
                await window.PropertiesLoaded;
                Assert.True(window.PrintSettings.IsEnabled);
                window.PresetPages.Text = "99";
                window.ApplyPreset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(window.IsVisible);
                Assert.NotEmpty(window.PresetStatus.Text);
                window.PresetPages.Text = "1,3";
                window.PresetDuplex.SelectedValue = expected.Duplex;
                window.PresetCopies.Text = "3";
                window.PresetActual.IsChecked = window.PresetTray.IsChecked = true;
                window.ApplyPreset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return window.ChangedPrintSettings;
            }
            finally { if (window.IsVisible) window.Close(); }
        });
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        Assert.True(f.Vm.HasUnsavedEdits,f.Vm.StatusText);
        await f.Vm.UndoCommand.ExecuteAsync(null);
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(expected,PdfPrintPreferences.Read(f.Source));
        var dump = await ReadQpdfAsync("--json", "--json-key=qpdf", f.Source);
        Assert.Contains("/DuplexFlipShortEdge",dump);
        Assert.Contains("/PrintPageRange",dump);
        using var pdf = new PdfiumDocumentService().Open(f.Source);
        bool called = false;
        Assert.False(new PdfPrintService().Print(pdf,new PrintRequest("Teste"), dialog =>
        {
            called = true;
            Assert.Equal(PageRangeSelection.SelectedPages,dialog.PageRangeSelection);
            Assert.Equal(3,dialog.PrintTicket.CopyCount);
            Assert.Equal(Duplexing.TwoSidedShortEdge,dialog.PrintTicket.Duplexing);
            Assert.Equal(InputBin.AutoSelect,dialog.PrintTicket.InputBin);
            Assert.Equal(pdf.GetPageSize(0).Width*96/72, dialog.PrintTicket.PageMediaSize!.Width!.Value,1);
            return false;
        }));
        Assert.True(called);
        foreach (int[]? selected in new int[]?[] { null, [2] })
        {
            var layout = new PrintLayoutWindow(f.Source,f.Source,selected);
            try
            {
                await layout.LoadPrintDefaultsAsync(selected);
                var options = layout.ReadOptions();
                Assert.Equal("short-edge",options.Duplex);
                Assert.Equal("actual",options.Layout);
                Assert.Equal(selected == null ? "1,3" : "2",options.Pages);
                Assert.Equal(3,options.Copies);
                Assert.True(options.PhysicalPageNumbers);
                Assert.True(options.MatchPageSize);
                Assert.EndsWith("pt",options.Paper);
            }
            finally { layout.Close(); }
        }
    });
}
