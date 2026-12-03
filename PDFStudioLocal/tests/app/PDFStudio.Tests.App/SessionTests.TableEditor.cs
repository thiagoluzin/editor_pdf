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
    public Task EditingTableHeadersSpansAndAssociationsKeepsSharedAttributesAndPageContent() => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        const string ink = "/TD << /MCID 0 >> BDC 0 0 1 rg 10 10 40 15 re f BT /F 12 Tf 10 50 Td (123 euros) Tj ET EMC";
        var original = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Version /2.0 /Pages 2 0 R /MarkInfo << /Marked true >> /StructTreeRoot 5 0 R >>")),
            (2,B("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 120] /Resources << /Font << /F 16 0 R >> >> /Contents 4 0 R /StructParents 0 >>")),
            (4,B($"<< /Length {ink.Length} >>\nstream\n{ink}\nendstream")),
            (5,B("<< /Type /StructTreeRoot /K 6 0 R /Namespaces [20 0 R 21 0 R] /RoleMap << /HeadingCell /TH >> /ClassMap << /Wide << /O /Table /ColSpan 2 >> >> /ParentTree << /Nums [0 [11 0 R]] >> /IDTree << /Kids [15 0 R] >> >>")),
            (6,B("<< /Type /StructElem /S /Table /P 5 0 R /K [7 0 R 8 0 R] >>")),
            (7,B("<< /Type /StructElem /S /TR /P 6 0 R /K [9 0 R 10 0 R] >>")),
            (8,B("<< /Type /StructElem /S /TR /P 6 0 R /K [11 0 R 12 0 R] >>")),
            (9,B("<< /Type /StructElem /S /HeadingCell /P 7 0 R /T (Mes) /ID <00FE01> /A << /O /Table /Scope /Row >> >>")),
            (10,B("<< /Type /StructElem /S /TD /P 7 0 R /T (Receita) /C /Wide /A 13 0 R >>")),
            (11,B("<< /Type /StructElem /S /TD /P 8 0 R /T (Valor) /Pg 3 0 R /K 0 /A << /O /Table /Headers [<00FE01>] >> >>")),
            (12,B("<< /Type /StructElem /S /TD /P 8 0 R /T (Vizinha) /C /Wide /A 13 0 R /K 17 0 R >>")),
            (13,B("[<< /O /Layout /TextAlign /End >> 0 14 0 R 0]")),
            (14,B("<< /O /Table /RowSpan 2 /TPadding 4 >>")),
            (15,B("<< /Limits [<00FE01> <00FE01>] /Names [<00FE01> 9 0 R] >>")),
            (16,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (17,B("<< /Type /StructElem /S /Table /P 12 0 R /K 18 0 R >>")),
            (18,B("<< /Type /StructElem /S /TR /P 17 0 R /K 19 0 R >>")),
            (19,B("<< /Type /StructElem /S /Cab /NS 20 0 R /P 18 0 R /T (Interno) >>")),
            (20,B("<< /Type /Namespace /NS (urn:editor:tabela) /RoleMapNS << /Cab [/TH 21 0 R] >> >>")),
            (21,B("<< /Type /Namespace /NS (http://iso.org/pdf2/ssn) >>"))]);
        File.WriteAllBytes(f.Source,original);
        var window = new TaggedPdfWindow(f.Source,f.Source,[],() => true) { Left=-16000, ShowInTaskbar=false };
        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task Edit(string title, Action<TaggedTableWindow> action)
        {
            window.Tags.SelectedItem = window.Tags.Items.Cast<TaggedPdfSession.Tag>().Single(t => (string?)t.Properties["title"] == title);
            Click(window.TablesButton);
            await WaitFor(() => window.OwnedWindows.OfType<TaggedTableWindow>().Any(w => w.IsVisible) || window.CurrentWork.IsCompleted);
            var dialog = window.OwnedWindows.OfType<TaggedTableWindow>().FirstOrDefault(w => w.IsVisible);
            Assert.True(dialog != null,window.Status.Text);
            try
            {
                if (title == "Valor")
                {
                    Click(dialog.ReadContent);
                    await dialog.Reading;
                    Assert.Contains("123 euros",dialog.CellText.Text);
                }
                action(dialog);
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
            await window.CurrentWork;
        }
        try
        {
            window.Show();
            await window.CurrentWork;
            await Edit("Receita", w =>
            {
                Assert.Equal(5,w.CellChoice.Items.Count);
                var nested = w.CellChoice.Items.Cast<TaggedTableEditor.Cell>().Single(c => c.Title == "Interno");
                Assert.Equal(2,nested.Table);
                Assert.True(nested.IsHeader);
                Assert.Equal("2",w.Rows.Text);
                Assert.Equal("2",w.Columns.Text);
                Assert.Equal("Mes", Assert.Single(w.Headings.Items.Cast<TaggedTableEditor.Cell>()).Title);
                w.Kind.SelectedIndex = 1;
                w.Scope.SelectedValue = "/Column";
                w.Rows.Text = "0";
                Click(w.Apply);
                Assert.True(w.IsVisible);
                Assert.NotEmpty(w.Error.Text);
                w.Rows.Text = "1";
                w.Columns.Text = "3";
                Click(w.Apply);
            });
            await Edit("Valor", w =>
            {
                Assert.Equal("Mes",Assert.Single(w.Headings.SelectedItems.Cast<TaggedTableEditor.Cell>()).Title);
                w.Headings.SelectedItems.Add(w.Headings.Items.Cast<TaggedTableEditor.Cell>().Single(c => c.Title == "Receita"));
                Click(w.Apply);
            });
            Click(window.UndoButton);
            await window.CurrentWork;
            Click(window.RedoButton);
            await window.CurrentWork;
            await Edit("Receita", w =>
            {
                Assert.StartsWith("th-",w.CellId.Text);
                w.CellId.Text = w.Headings.Items.Cast<TaggedTableEditor.Cell>().Single(c => c.Title == "Mes").IdentifierText;
                Click(w.Apply);
                Assert.Contains("outra célula",w.Error.Text);
                w.CellId.Text = "receita-mês";
                w.Headings.SelectedItems.Add(w.Headings.Items.Cast<TaggedTableEditor.Cell>().Single(c => c.Title == "Mes"));
                Click(w.Apply);
            });
            await Edit("Mes", w =>
            {
                w.Headings.SelectedItems.Add(w.Headings.Items.Cast<TaggedTableEditor.Cell>().Single(c => c.Title == "Receita"));
                Click(w.Apply);
                Assert.True(w.IsVisible);
                Assert.Contains("apontar",w.Error.Text);
            });
            await Edit("Valor", w => Assert.Equal(2,w.Headings.SelectedItems.Count));
            await Edit("Receita", w =>
            {
                Assert.Equal("receita-mês",w.CellId.Text);
                w.CellId.Clear();
                Click(w.Apply);
            });
            await Edit("Valor", w => Assert.Equal("Mes",Assert.Single(w.Headings.SelectedItems.Cast<TaggedTableEditor.Cell>()).Title));
            Click(window.UndoButton);
            await window.CurrentWork;
            await Edit("Receita", w => { w.Kind.SelectedIndex = 0; Click(w.Apply); });
            await Edit("Valor", w => Assert.Equal("Mes",Assert.Single(w.Headings.SelectedItems.Cast<TaggedTableEditor.Cell>()).Title));
            Click(window.UndoButton);
            await window.CurrentWork;
            await Edit("Receita", w => Click(w.LayoutTable));
            var blocks = window.Tags.Items.Cast<TaggedPdfSession.Tag>().ToArray();
            Assert.Equal("Div",blocks[0].Type);
            Assert.Single(blocks,t => t.Type == "Table");
            Assert.Equal("P",blocks.Single(t => (string?)t.Properties["title"] == "Valor").Type);
            Click(window.UndoButton);
            await window.CurrentWork;
            await window.SaveCopyToAsync(f.Other);
        }
        finally { window.Close(); }
        Assert.Equal(original,File.ReadAllBytes(f.Source));
        var json = JsonNode.Parse(await ReadQpdfAsync("--json","--json-key=qpdf",f.Other))!["qpdf"]![1]!;
        JsonNode? Resolve(JsonNode? v) => v is JsonValue value && value.TryGetValue<string>(out var id) && id.EndsWith(" R")
            ? json["obj:" + id]!["value"] : v;
        var root = Resolve(Resolve(json["trailer"]!["value"]!["/Root"])!["/StructTreeRoot"])!;
        var namePairs = Resolve(root["/IDTree"])!["/Names"]!.AsArray();
        Assert.Equal(4,namePairs.Count);
        Assert.Equal("u:Mes",(string?)Resolve(namePairs[1])!["/T"]);
        var header = Resolve(namePairs[3])!;
        Assert.Equal("u:Receita",(string?)header["/T"]);
        Assert.Equal("u:receita-mês",(string?)header["/ID"]);
        Assert.Equal(header["/ID"]!.ToString(),namePairs[2]!.ToString());
        Assert.Equal("/TH",(string?)header["/S"]);
        var rows = Resolve(Resolve(root["/K"])!["/K"])!.AsArray();
        var cells = Resolve(Resolve(rows[1])!["/K"])!.AsArray();
        var valueCell = Resolve(cells[0])!;
        JsonNode? Attribute(JsonNode cell,string name)
        {
            var raw = Resolve(cell["/A"]);
            return (raw is JsonArray list ? list.Select(Resolve) : [raw]).Where(n => n is JsonObject && n[name] != null).LastOrDefault()?[name];
        }
        Assert.Equal("/Column",(string?)Attribute(header,"/Scope"));
        Assert.Equal(1,(int?)Attribute(header,"/RowSpan"));
        Assert.Equal(3,(int?)Attribute(header,"/ColSpan"));
        Assert.Equal(4,(int?)Attribute(header,"/TPadding"));
        Assert.Equal("/End",(string?)Attribute(header,"/TextAlign"));
        Assert.True(JsonNode.DeepEquals(new JsonArray(namePairs[0]!.DeepClone(),header["/ID"]!.DeepClone()),Attribute(valueCell,"/Headers")));
        Assert.Equal(2,(int?)Attribute(Resolve(cells[1])!,"/RowSpan"));
        Assert.Equal(2,(int?)Resolve(root["/ClassMap"])!["/Wide"]!["/ColSpan"]);
        Assert.Equal(0,(int?)valueCell["/K"]);
        using var a = f.Service.Open(f.Source);
        using var b = f.Service.Open(f.Other);
        using var before = a.RenderPage(0,2);
        using var after = b.RenderPage(0,2);
        Assert.True(before.GetPixelSpan().SequenceEqual(after.GetPixelSpan()));
    });
}
