using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using PDFStudio.App;
using PDFStudio.Core.Pdf;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task XmpEditorValidatesThePacketAndPreservesExistingFieldsAndPageEditsAfterSave() => Sta(async () =>
    {
        using var f = new Fixture();
        var original = File.ReadAllBytes(f.Source);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        viewer.SelectAdjacentObject(1);
        viewer.EditSelectedTextCommand.Execute(null);
        viewer.TextDraft!.Text = "Revisado";
        XNamespace custom = "urn:estudio:cadastro";
        XNamespace rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
        await f.Vm.EditXmpAsync(current =>
        {
            var originalPacket = PdfXmpPacket.Parse(current ?? PdfXmpPacket.Empty);
            originalPacket.Descendants(rdf + "Description").First().Add(new XElement(custom + "Código", "São Luís & 東京"));
            var window = new XmpWindow(current) { Left = -16000, Top = -16000, Width = 365, Height = 310, ShowInTaskbar = false };
            window.Loaded += (_, _) =>
            {
                window.Packet.Text = "<teste>";
                window.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(window.IsVisible);
                Assert.NotEmpty(window.Message.Text);
                window.Packet.Text = originalPacket.ToString();
                window.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            Assert.True(window.ShowDialog());
            return window.Packet.Text;
        });
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        Assert.Null(f.Dialogs.LastMessage);
        Assert.True(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage);
        await f.Vm.EditXmpAsync(current =>
        {
            var packet = PdfXmpPacket.Parse(Assert.IsType<string>(current));
            Assert.Equal("São Luís & 東京", Assert.Single(packet.Descendants(custom + "Código")).Value);
            packet.Descendants(rdf + "Description").First().SetAttributeValue(custom + "Revisão", "2");
            return packet.ToString();
        });
        Assert.Null(f.Dialogs.LastMessage);
        await f.Vm.UndoCommand.ExecuteAsync(null);
        await f.Vm.EditXmpAsync(current =>
        {
            Assert.DoesNotContain("Revisão", current);
            Assert.Contains("São Luís", current);
            return null;
        });
        Assert.Null(f.Dialogs.LastMessage);
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage);
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(f.Source);
        Assert.Contains("Revisado", pdf.GetPage(1).Text);
        Assert.True(pdf.TryGetXmpMetadata(out var xmp));
        using var encoded = new MemoryStream(xmp.GetXmlMemory().ToArray());
        var reopened = XDocument.Load(encoded);
        Assert.Equal("São Luís & 東京", Assert.Single(reopened.Descendants(custom + "Código")).Value);
        Assert.Equal("2", (string?)reopened.Descendants(rdf + "Description").First().Attribute(custom + "Revisão"));
    });
}
