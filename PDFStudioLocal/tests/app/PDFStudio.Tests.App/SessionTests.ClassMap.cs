using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.App;
using PDFStudio.Core.Compliance;
using PDFStudio.Tests.Unit.Support;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task CreatingAndRemovingTheFirstAttributeClassKeepsTagPropertiesAndUndoHistory() => Sta(async () =>
    {
        await using var f = new Fixture();
        File.WriteAllBytes(f.Source, PartiallyTaggedForm());
        using var session = new TaggedPdfSession(f.Source);
        var selected = (await session.ReadAsync(default)).Single(t => t.Type == "H1");
        var empty = await session.ReadClassMapAsync(selected,default);
        Assert.Empty(empty.Entries);
        var create = new StructureClassMap.Change(null,"Título", """{"/O":"/Layout","/Placement":"/Block"}""",false,true);
        await session.EditClassAsync(empty,create,default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.EditClassAsync(empty,create,default));
        var afterCreation = session.UndoCount;
        var heading = (await session.ReadAsync(default)).Single(t => t.Type == "H1");
        var map = await session.ReadClassMapAsync(heading,default);
        var entry = Assert.Single(map.Entries);
        Assert.True(entry.OnSelectedTag);
        var same = new StructureClassMap.Change(entry.Name,entry.Name,entry.Attributes,false,true);
        await session.EditClassAsync(map,same,default);
        Assert.Equal(afterCreation,session.UndoCount);
        await session.EditClassAsync(map,same with { OnSelectedTag=false },default);
        Assert.Equal(0,Assert.Single((await session.ReadClassMapAsync(null,default)).Entries).Uses);
        session.Undo();
        await session.EditClassAsync(map,same with { Remove=true },default);
        await session.SaveCopyAsync(f.Other,default);
        var json = JsonNode.Parse(await ReadQpdfAsync("--json","--json-key=qpdf",f.Other))!["qpdf"]![1]!.AsObject();
        var saved = json.Select(p => p.Value?["value"]).OfType<JsonObject>().Single(o => (string?)o["/S"] == "/H1");
        Assert.False(saved.ContainsKey("/C"));
        Assert.Equal("u:Original",(string?)saved["/T"]);
        Assert.Empty((await session.ReadClassMapAsync(null,default)).Entries);
    });

    [Fact]
    public Task EditingSharedTagClassesUpdatesEachReferenceAndPreservesLocalOverridesAndPageInk() => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        const string ink = "/P << /MCID 0 >> BDC BT /F1 14 Tf 30 30 Td (Leitura) Tj ET EMC";
        var original = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 6 0 R /MarkInfo << /Marked true >> >>")),
            (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 150 100] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R /StructParents 0 >>")),
            (4,B($"<< /Length {ink.Length} >>\nstream\n{ink}\nendstream")),
            (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (6,B("<< /Type /StructTreeRoot /K [7 0 R 8 0 R] /ClassMap 9 0 R /ParentTree << /Nums [0 [7 0 R]] >> >>")),
            (7,B("<< /Type /StructElem /S /P /P 6 0 R /Pg 3 0 R /K 0 /C 11 0 R /R 5 /A << /O /Layout /TextAlign /End >> >>")),
            (8,B("<< /Type /StructElem /S /H1 /P 6 0 R /Pg 3 0 R /C [/Legenda 0 /Cabe#c3#a7alho 1] /R 6 >>")),
            (9,B("<< /Legenda [10 0 R << /O /PrintField /Role /rb >>] /Vizinha 10 0 R >>")),
            (10,B("<< /O /Layout /TextAlign /Start >>")), (11,B("[/Legenda 2 /Vizinha 3]"))]);
        File.WriteAllBytes(f.Source, original);
        var window = new TaggedPdfWindow(f.Source,f.Source,[],() => true) { Left = -16000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            window.Show();
            await window.CurrentWork;
            static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            async Task Edit(string type, Action<StructureClassesWindow> action)
            {
                window.Tags.SelectedItem = window.Tags.Items.Cast<TaggedPdfSession.Tag>().Single(t => t.Type == type);
                Click(window.ClassesButton);
                await WaitFor(() => window.OwnedWindows.OfType<StructureClassesWindow>().Any(w => w.IsVisible));
                var editor = window.OwnedWindows.OfType<StructureClassesWindow>().Single();
                try { action(editor); }
                finally { if (editor.IsVisible) editor.Close(); }
                await window.CurrentWork;
                Assert.True(!window.Status.Text.Contains("Falha"),window.Status.Text);
            }
            await Edit("P", w =>
            {
                Assert.True(w.Assigned.IsChecked);
                Assert.Equal("Legenda",w.ClassName.Text);
                Assert.Contains("2",w.Uses.Text);
                Assert.Contains("/PrintField",w.Attributes.Text);
                w.ClassName.Text = "Vizinha";
                Click(w.Apply);
                Assert.Contains("existe",w.Error.Text);
                w.ClassName.Text = "Ênfase";
                w.Attributes.Text = "[{}]";
                Click(w.Apply);
                Assert.Contains("proprietário",w.Error.Text);
                w.Attributes.Text = ((StructureClassMap.Entry)w.Classes.SelectedItem).Attributes;
                w.PropertyChoice.SelectedIndex = 0;
                w.ValueChoice.SelectedIndex = 1;
                Click(w.SetAttribute);
                Assert.Contains("/Center",w.Attributes.Text);
                Click(w.Apply);
            });
            await Edit("H1", w =>
            {
                Assert.Equal("Ênfase",w.ClassName.Text);
                Click(w.NewButton);
                w.ClassName.Text = "Cabeçalho";
                w.Assigned.IsChecked = true;
                Click(w.Apply);
            });
            await Edit("P", w =>
            {
                w.Classes.SelectedItem = w.Classes.Items.Cast<StructureClassMap.Entry>().Single(c => c.Name == "Ênfase");
                Click(w.DeleteButton);
            });
            Click(window.UndoButton);
            await window.CurrentWork;
            Click(window.RedoButton);
            await window.CurrentWork;
            await Edit("P", w =>
            {
                var entries = w.Classes.Items.Cast<StructureClassMap.Entry>().ToArray();
                Assert.DoesNotContain(entries, e => e.Name == "Ênfase");
                Assert.Single(entries, e => e.Name == "Vizinha" && e.OnSelectedTag);
            });
            Click(window.UndoButton);
            await window.CurrentWork;
            await window.SaveCopyToAsync(f.Other);
        }
        finally { window.Close(); }
        var json = JsonNode.Parse(await ReadQpdfAsync("--json","--json-key=qpdf",f.Other))!["qpdf"]![1]!;
        JsonNode? Resolve(JsonNode? value) => value is JsonValue v && v.TryGetValue<string>(out var id) && id.EndsWith(" R",StringComparison.Ordinal)
            ? json["obj:" + id]!["value"] : value;
        var root = Resolve(Resolve(json["trailer"]!["value"]!["/Root"])!["/StructTreeRoot"])!;
        var classes = Resolve(root["/ClassMap"])!;
        Assert.Null(classes["/Legenda"]);
        Assert.Equal("/Center", (string?)Resolve(classes["/Ênfase"])![0]!["/TextAlign"]);
        Assert.Equal("/rb", (string?)Resolve(classes["/Ênfase"])![1]!["/Role"]);
        Assert.Equal("/Start", (string?)Resolve(classes["/Vizinha"])!["/TextAlign"]);
        Assert.NotNull(classes["/Cabeçalho"]);
        var tags = Resolve(root["/K"])!.AsArray().Select(Resolve).ToList();
        var para = tags.Single(t => (string?)t!["/S"] == "/P")!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""["/Ênfase",5,"/Vizinha",3]"""), Resolve(para["/C"])));
        Assert.Equal("/End",(string?)Resolve(para["/A"])!["/TextAlign"]);
        var heading = tags.Single(t => (string?)t!["/S"] == "/H1")!;
        var assigned = Resolve(heading["/C"])!.AsArray();
        Assert.Equal("/Ênfase",(string?)assigned[0]);
        Assert.Equal(6,(int?)assigned[1]);
        Assert.Equal("/Cabeçalho",(string?)assigned[2]);
        Assert.Equal(6,(int?)assigned[3]);
        using var before = f.Service.Open(f.Source);
        using var after = f.Service.Open(f.Other);
        using var a = before.RenderPage(0,2);
        using var b = after.RenderPage(0,2);
        Assert.True(a.GetPixelSpan().SequenceEqual(b.GetPixelSpan()));
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });
}
