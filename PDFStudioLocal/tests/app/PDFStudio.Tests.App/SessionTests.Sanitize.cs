using System.Text;
using PDFStudio.Tests.Unit.Support;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    private static byte[] PdfWithHiddenInformation()
    {
        byte[] B(string text) => Encoding.ASCII.GetBytes(text);
        const string commands = "BT /F1 14 Tf 22 130 Td (Contrato) Tj ET\nBT 3 Tr /F1 12 Tf 20 80 Td (PRIVADOINVISIVEL023) Tj ET";
        const string packet = "<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'><rdf:Description xmlns:p='urn:test' p:autor='PRIVADOAUTOR023'/></rdf:RDF></x:xmpmeta>";
        return SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /Metadata 7 0 R /Names << /EmbeddedFiles << /Names [(registro.txt) 8 0 R] >> >> >>")),
            (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 200] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R /Annots [6 0 R] >>")),
            (4,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (5,B($"<< /Length {commands.Length} >>\nstream\n{commands}\nendstream")),
            (6,B("<< /Type /Annot /Subtype /Text /Rect [20 20 40 40] /Contents (PRIVADONOTA023) >>")),
            (7,B($"<< /Type /Metadata /Subtype /XML /Length {packet.Length} >>\nstream\n{packet}\nendstream")),
            (8,B("<< /Type /Filespec /F (registro.txt) /EF << /F 9 0 R >> >>")),
            (9,B("<< /Type /EmbeddedFile /Length 15 >>\nstream\nPRIVADOANEXO023\nendstream"))
        ]);
    }

    [Fact]
    public Task SanitizedCopyIncludesTheCurrentRevisionAndRemovesHiddenDataAndRevisionHistory() => Sta(async () =>
    {
        using var f = new Fixture();
        var original = PdfWithHiddenInformation();
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        viewer.SelectAdjacentObject(1);
        viewer.EditSelectedTextCommand.Execute(null);
        viewer.TextDraft!.Text = "Revisado";
        f.Dialogs.Destination = f.Source;
        await f.Vm.SaveSanitizedCopyAsync();
        Assert.Contains("destino está aberto", f.Vm.StatusText);
        var copy = Path.Combine(f.Folder, "para-entrega.pdf");
        f.Dialogs.Destination = copy;
        await f.Vm.SaveSanitizedCopyAsync();
        Assert.True(File.Exists(copy), f.Dialogs.LastMessage ?? f.Vm.StatusText);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        Assert.True(f.Vm.HasUnsavedEdits);
        await VerifySanitizedRevision(copy);
    });

    private static async Task VerifySanitizedRevision(string copy)
    {
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(copy);
        Assert.Contains("Revisado", pdf.GetPage(1).Text);
        Assert.Empty(pdf.GetPage(1).GetAnnotations());
        Assert.False(pdf.TryGetXmpMetadata(out _));
        var expanded = Path.ChangeExtension(copy, ".qdf");
        await ReadQpdfAsync("--qdf", "--stream-data=uncompress", "--object-streams=disable", copy, expanded);
        string objects = Encoding.Latin1.GetString(File.ReadAllBytes(expanded));
        foreach (var secret in new[] { "PRIVADOAUTOR023", "PRIVADOANEXO023", "PRIVADONOTA023", "PRIVADOINVISIVEL023" })
            Assert.DoesNotContain(secret, objects);
        Assert.DoesNotContain("/Prev ", objects);
        Assert.DoesNotContain("/ModDate", objects);
        Assert.DoesNotContain("/EmbeddedFiles", objects);
    }
}
