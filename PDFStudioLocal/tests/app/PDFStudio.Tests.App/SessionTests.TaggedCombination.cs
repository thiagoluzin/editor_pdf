using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Merge;
using PDFStudio.Tests.Unit.Support;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task CombiningAnUntaggedPdfKeepsItsTextReadableAndItsMarkingStatusAccurate() => Sta(async () =>
    {
        using var f = new Fixture();
        File.WriteAllBytes(f.Source, PartiallyTaggedForm());
        string output = Path.Combine(f.Folder, "misto.pdf");
        var pipeline = new MergePipeline(new QpdfTool(), null, preserveStructure: true);
        var report = await pipeline.RunAsync([
            new MergeItem { Path = f.Source, Kind = MergeItemKind.Pdf, PageSelection = "1" },
            new MergeItem { Path = f.Other, Kind = MergeItemKind.Pdf }
        ], output, MergeOptions.A4);
        Assert.True(File.Exists(output), report.ToDisplayText());
        var json = JsonNode.Parse(await ReadQpdfAsync("--json", output))!;
        var objects = json["qpdf"]![1]!;
        var catalog = objects["obj:" + objects["trailer"]!["value"]!["/Root"]]!["value"]!;
        Assert.NotNull(catalog["/StructTreeRoot"]);
        Assert.False((bool)catalog["/MarkInfo"]!["/Marked"]!);
        var tagged = PDFStudio.Analysis.AccessibleReadingPage.Read(output, 1, default);
        Assert.Contains("Cadastro", tagged.Text);
        var original = PDFStudio.Analysis.AccessibleReadingPage.Read(f.Other, 1, default);
        var untagged = PDFStudio.Analysis.AccessibleReadingPage.Read(output, 2, default);
        Assert.NotEmpty(original.Text);
        Assert.Equal(original.Text, untagged.Text);
        Assert.Equal(original.Order, untagged.Order);
    });

    [Fact]
    public Task CombiningTaggedFormsKeepsRenamedFieldsAndTheReadingPositionOfEachWidget() => Sta(async () =>
    {
        using var f = new Fixture();
        File.WriteAllBytes(f.Source, PartiallyTaggedForm());
        using var tagged = new PDFStudio.Core.Compliance.TaggedPdfSession(f.Source);
        await tagged.TagFieldsAsync(default);
        await tagged.SaveCopyAsync(f.Other, default);
        string output = Path.Combine(f.Folder, "cadastros.pdf");
        var pipeline = new MergePipeline(new QpdfTool(), null, preserveStructure: true);
        var report = await pipeline.RunAsync([
            new MergeItem { Path = f.Other, Kind = MergeItemKind.Pdf },
            new MergeItem { Path = f.Other, Kind = MergeItemKind.Pdf, PageSelection = "2" }
        ], output, MergeOptions.A4);
        Assert.Equal(output, report.OutputPath);
        var json = JsonNode.Parse(await ReadQpdfAsync("--json", output))!;
        var objects = json["qpdf"]![1]!;
        JsonNode Resolve(JsonNode n) => n is JsonValue ? objects["obj:" + n]!["value"]! : n;
        var root = Resolve(Resolve(objects["trailer"]!["value"]!["/Root"]!)["/StructTreeRoot"]!);
        var index = Resolve(Resolve(root["/ParentTree"]!)["/Nums"]!).AsArray().Chunk(2).ToDictionary(p => (int)p[0]!, p => p[1]!);
        var names = new List<string>();
        foreach (var item in json["pages"]!.AsArray())
        {
            var pg = item!["object"]!;
            var widget = Resolve(Resolve(pg)["/Annots"]!).AsArray().Single(n => (string?)Resolve(n!)["/Subtype"] == "/Widget")!;
            var dict = Resolve(widget);
            var field = dict["/Parent"] is { } parent ? Resolve(parent) : dict;
            names.Add(field["/T"]!.ToString());
            Assert.Equal("u:Maria Silva", field["/V"]!.ToString());
            var form = Resolve(index[(int)dict["/StructParent"]!]);
            Assert.Equal("/Form", form["/S"]!.ToString());
            var content = Resolve(form["/K"]!);
            Assert.Equal(pg.ToString(), content["/Pg"]!.ToString());
            Assert.Equal(widget.ToString(), content["/Obj"]!.ToString());
        }
        Assert.Equal(3, names.Count);
        Assert.Equal(names[0], names[1]);
        Assert.NotEqual(names[1], names[2]);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task CombiningTaggedFilesKeepsReadingOrderAndConnectsOnlySelectedPages(bool subset) => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] Tagged(string label, string role, string language)
        {
            static byte[] B(string text) => Encoding.ASCII.GetBytes(text);
            byte[] Content(int page)
            {
                string text = $"/Linha <</MCID 0>> BDC BT /F 12 Tf 10 40 Td ({label}{page}) Tj ET EMC";
                if (page == 2) text += " q /Fm Do Q";
                return B($"<< /Length {text.Length} >>\nstream\n{text}\nendstream");
            }
            return SyntheticPdf.Write([
                (1,B($"<< /Type /Catalog /Pages 2 0 R /Lang ({language}) /MarkInfo << /Marked true >> /StructTreeRoot 8 0 R >>")),
                (2,B("<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [0 0 120 80] /Resources << /Font << /F 7 0 R >> >> >>")),
                (3,B("<< /Type /Page /Parent 2 0 R /StructParents 0 /Contents 5 0 R >>")),
                (4,B("<< /Type /Page /Parent 2 0 R /StructParents 1 /Contents 6 0 R /Annots [13 0 R 15 0 R] " +
                    "/Resources << /Font << /F 7 0 R >> /XObject << /Fm 17 0 R >> >> >>")),
                (5,Content(1)), (6,Content(2)), (7,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
                (8,B($"<< /Type /StructTreeRoot /K 9 0 R /ParentTree << /Nums [0 [10 0 R] 1 [11 0 R] 2 12 0 R 3 14 0 R 4 [16 0 R]] >> " +
                    $"/RoleMap << /Linha /{role} >> /ClassMap << /Espaco << /O /Layout /SpaceAfter {(role == "H1" ? 12 : 6)} >> >> /IDTree << /Names [(cab) 11 0 R] >> /AF [18 0 R] >>")),
                (9,B("<< /Type /StructElem /S /Sect /P 8 0 R /K [16 0 R 12 0 R 14 0 R 11 0 R 10 0 R] >>")),
                (10,B($"<< /Type /StructElem /S /Linha /P 9 0 R /Pg 3 0 R /Alt ({label}1) /A << /O /Table /Headers [(cab)] >> /Ref [11 0 R] /K 0 >>")),
                (11,B($"<< /Type /StructElem /S /Linha /P 9 0 R /Pg 4 0 R /Alt ({label}2) /C /Espaco /ID (cab) /K << /Type /MCR /MCID 0 >> >>")),
                (12,B("<< /Type /StructElem /S /Link /Alt (primeiro) /P 9 0 R /Pg 4 0 R /K << /Type /OBJR /Obj 13 0 R >> >>")),
                (13,B("<< /Type /Annot /Subtype /Link /Rect [4 4 20 10] /Border [0 0 0] /StructParent 2 /A << /S /URI /URI (https://example.org/primeiro) >> >>")),
                (14,B("<< /Type /StructElem /S /Link /Alt (segundo) /P 9 0 R /Pg 4 0 R /K << /Type /OBJR /Obj 15 0 R >> >>")),
                (15,B("<< /Type /Annot /Subtype /Link /Rect [4 4 20 10] /Border [0 0 0] /StructParent 3 /A << /S /URI /URI (https://example.org/segundo) >> >>")),
                (16,B("<< /Type /StructElem /S /Figure /P 9 0 R /Pg 4 0 R /K << /Type /MCR /MCID 0 /Stm 17 0 R >> >>")),
                (17,B("<< /Type /XObject /Subtype /Form /BBox [0 0 10 10] /Resources << /Font << /F 7 0 R >> >> /StructParents 4 /Length 79 >>\nstream\n/Linha <</MCID 0>> BDC 1 0 0 rg 0 0 10 10 re f BT /F 5 Tf 1 2 Td (CX) Tj ET EMC\nendstream")),
                (18,B("<< /Type /Filespec /F (fonte.txt) /AFRelationship /Source /EF << /F 19 0 R >> >>")),
                (19,B($"<< /Type /EmbeddedFile /Length {label.Length} >>\nstream\n{label}\nendstream"))
            ]);
        }
        byte[] a = Tagged("ALFA", "H1", "pt-BR"), b = Tagged("BETA", "P", "en-US");
        File.WriteAllBytes(f.Source, a);
        File.WriteAllBytes(f.Other, b);
        var output = Path.Combine(f.Folder, "combinado.pdf");
        var pipeline = new MergePipeline(new QpdfTool(), null, preserveStructure: true);
        var report = await pipeline.RunAsync([
            new MergeItem { Path = f.Source, Kind = MergeItemKind.Pdf },
            new MergeItem { Path = f.Other, Kind = MergeItemKind.Pdf, PageSelection = subset ? "2" : null }
        ], output, MergeOptions.A4);
        Assert.True(File.Exists(output), report.ToDisplayText());
        JsonNode json = JsonNode.Parse(await ReadQpdfAsync("--json", output))!;
        var objects = json["qpdf"]![1]!;
        JsonNode Obj(JsonNode item) => item is JsonValue && item.ToString().EndsWith(" R")
            ? objects["obj:" + item]!["value"]! : item;
        var cat = Obj(objects["trailer"]!["value"]!["/Root"]!);
        Assert.NotNull(cat["/StructTreeRoot"]);
        Assert.Equal("u:pt-BR", (string?)cat["/Lang"]);
        var root = Obj(cat["/StructTreeRoot"]!);
        var payloads = new List<string>();
        foreach (var file in root["/AF"]!.AsArray())
        {
            string stream = Obj(file!)["/EF"]!["/F"]!.ToString().Split(' ')[0];
            payloads.Add((await ReadQpdfAsync("--show-object=" + stream, "--filtered-stream-data", output)).Trim());
        }
        Assert.Equal(new[] { "ALFA", "BETA" }, payloads);
        var ids = Obj(Obj(root["/IDTree"]!)["/Names"]!).AsArray().Chunk(2).ToDictionary(p => p[0]!.ToString(), p => p[1]!.ToString());
        Assert.Equal(2, ids.Count);
        var parents = Obj(Obj(root["/ParentTree"]!)["/Nums"]!).AsArray().Chunk(2).ToDictionary(p => (int)p[0]!, p => p[1]!);
        var pages = json["pages"]!.AsArray().Select(p => p!["object"]!.ToString()).ToList();
        var text = new List<string>();
        var visited = new HashSet<string>();
        void Walk(JsonNode kid, string parent, string? language)
        {
            if (kid is JsonArray kids) { foreach (var entry in kids) Walk(entry!, parent, language); return; }
            string id = kid.ToString();
            Assert.True(visited.Add(id));
            JsonNode tag = Obj(kid);
            Assert.Equal(parent, (string?)tag["/P"]);
            language = (string?)tag["/Lang"] ?? language;
            if (tag["/Pg"] is not { } pg || tag["/S"]!.ToString() is "/Sect" or "/Document")
            {
                Walk(tag["/K"]!, id, language);
                return;
            }
            Assert.Contains(pg.ToString(), pages);
            var page = Obj(pg);
            var content = Obj(tag["/K"]!);
            if ((string?)tag["/S"] == "/Link")
            {
                string url = "u:https://example.org/" + tag["/Alt"]!.ToString()[2..];
                var annot = Obj(page["/Annots"]!).AsArray().Single(n => (string?)Obj(Obj(n!)["/A"]!)["/URI"] == url)!;
                Assert.Equal(annot.ToString(), content["/Obj"]!.ToString());
                Assert.Equal(id, parents[(int)Obj(annot)["/StructParent"]!].ToString());
                return;
            }
            if ((string?)tag["/S"] == "/Figure")
            {
                var stream = Obj(Obj(page["/Resources"]!)["/XObject"]!)["/Fm"]!;
                Assert.Equal(stream.ToString(), (string?)content["/Stm"]);
                var dict = objects["obj:" + stream]!["stream"]!["dict"]!;
                Assert.Equal(id, Obj(parents[(int)dict["/StructParents"]!])[0]!.ToString());
                Assert.DoesNotContain(dict.AsObject(), x => x.Key.StartsWith("/PDFStudioMerge"));
                return;
            }
            string alt = tag["/Alt"]!.ToString();
            int num = pages.IndexOf(pg.ToString()) + 1;
            using var pdf = UglyToad.PdfPig.PdfDocument.Open(output);
            Assert.Equal(alt[2..] + (alt.EndsWith('2') ? "CX" : ""), pdf.GetPage(num).Text);
            var reading = PDFStudio.Analysis.AccessibleReadingPage.Read(output, num, default);
            Assert.True(reading.Order == "Ordem das tags", $"{alt}: {reading.Order} ({reading.Text})");
            Assert.Equal(alt.EndsWith('2') ? new[] { "CX", "primeiro", "segundo", alt[2..] } : [alt[2..]],
                reading.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            Assert.Equal(alt.Contains("ALFA") ? "u:pt-BR" : "u:en-US", language);
            Assert.Equal(alt.Contains("ALFA") ? "/H1" : "/P", (string?)Obj(root["/RoleMap"]!)[tag["/S"]!.ToString()]);
            if (tag["/ID"] is { } tagId)
            {
                Assert.Equal(id, ids[tagId.ToString()]);
                var attributes = Obj(Obj(root["/ClassMap"]!)[tag["/C"]!.ToString()]!);
                Assert.Equal(alt.Contains("ALFA") ? 12 : 6, (int)attributes["/SpaceAfter"]!);
            }
            else
            {
                var header = tag["/A"]!["/Headers"]![0]!.ToString();
                Assert.Equal(ids[header], tag["/Ref"]![0]!.ToString());
            }
            Assert.Equal(id, Obj(parents[(int)page["/StructParents"]!])[0]!.ToString());
            text.Add(alt[2..]);
        }
        Walk(root["/K"]!, cat["/StructTreeRoot"]!.ToString(), null);
        Assert.Equal(subset ? new[] { "ALFA2","ALFA1","BETA2" } : ["ALFA2","ALFA1","BETA2","BETA1"], text);
        Assert.Equal(pages.Count + 6, parents.Count);
        Assert.DoesNotContain("/PDFStudioMerge", objects.ToJsonString());
        if (subset) Assert.DoesNotContain("u:BETA1", objects.ToJsonString());
        using var merged = f.Service.Open(output);
        using var left = f.Service.Open(f.Source);
        using var right = f.Service.Open(f.Other);
        for (int i = 0; i < pages.Count; i++)
        {
            using var before = i < 2 ? left.RenderPage(i, 1) : right.RenderPage(subset ? 1 : i - 2, 1);
            using var after = merged.RenderPage(i, 1);
            Assert.Equal(before.Bytes, after.Bytes);
        }
        Assert.Equal(a, File.ReadAllBytes(f.Source));
        Assert.Equal(b, File.ReadAllBytes(f.Other));
        if (subset)
        {
            string damaged = Path.Combine(f.Folder, "indice-inconsistente.pdf");
            File.WriteAllBytes(damaged, Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(b)
                .Replace("/StructParents 1 /Contents", "/StructParents 0 /Contents", StringComparison.Ordinal)));
            string existing = Path.Combine(f.Folder, "resultado-anterior.pdf");
            File.WriteAllBytes(existing, a);
            var refused = await pipeline.RunAsync([
                new MergeItem { Path = f.Source, Kind = MergeItemKind.Pdf }, new MergeItem { Path = damaged, Kind = MergeItemKind.Pdf }
            ], existing, MergeOptions.A4);
            Assert.Null(refused.OutputPath);
            Assert.Contains("índice de pais", refused.ToDisplayText());
            Assert.Equal(a, File.ReadAllBytes(existing));
        }
    });
}
