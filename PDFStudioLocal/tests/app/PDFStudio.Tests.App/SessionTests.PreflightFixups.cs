using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using PDFStudio.Analysis;
using PDFStudio.App;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Outlines;
using PDFStudio.Tests.Unit.Support;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    private static byte[] ProductionBoxPdf(string thirdPage = "")
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        const string ink = "0 0 1 rg 45 50 70 90 re f";
        string Page(string fields) => $"<< /Type /Page /Parent 2 0 R /Resources << >> /Contents 6 0 R {fields} >>";
        return SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Count 3 /Kids [3 0 R 4 0 R 5 0 R] /MediaBox [10 20 310 220] /CropBox [20 30 280 200] >>")),
            (3,B(Page("/Rotate 90 /TrimBox [0 40 250 180] /ArtBox [35 50 220 170] /BleedBox 7 0 R"))),
            (4,B(Page("/ArtBox [40 60 210 150] /BleedBox 7 0 R"))),
            (5,B(Page(thirdPage))),
            (6,B($"<< /Length {ink.Length} >>\nstream\n{ink}\nendstream")),
            (7,B("[20 55 230 165]"))]);
    }

    [Fact]
    public Task CorrectingOnePrintFindingThenTheProfilePreservesPageInkAndEarlierEdits() => Sta(async () =>
    {
        await using var f = new Fixture();
        var original = ProductionBoxPdf();
        File.WriteAllBytes(f.Source,original);
        File.WriteAllBytes(f.Other,original);
        await f.Open();
        f.Vm.NewBookmarkTitle = "Antes da prova";
        f.Vm.AddBookmarkCommand.Execute(null);
        var history = f.Vm.ReadUndoHistory().ToArray();

        async Task Review(bool accept)
        {
            bool reviewed = false;
            await f.Vm.ReviewPrintCorrectionsAsync(async (source,name,output) =>
            {
                var w = new PrintInspectionWindow(source,name,output) { Left = -16000, ShowInTaskbar = false };
                static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                try
                {
                    w.Show();
                    w.Presets.SelectedItem = w.Presets.Items.Cast<PrintInspectionProfile>().Single(p => p.BoxRules == PrintBoxRule.All);
                    Click(w.Run);
                    await w.CurrentWork;
                    w.ObjectTab.IsSelected = true;
                    w.UpdateLayout();
                    var group = w.Findings.Items.Cast<PrintFindingGroup>().Single(g => g.Title == "Página 1");
                    var issue = group.Findings.Single(i => i.Correction?.Rule == PrintBoxRule.ClipToMedia);
                    var page = (TreeViewItem)w.Findings.ItemContainerGenerator.ContainerFromItem(group);
                    page.IsExpanded = true;
                    w.UpdateLayout();
                    ((TreeViewItem)page.ItemContainerGenerator.ContainerFromItem(issue)).IsSelected = true;
                    Assert.True(w.FixSelected.IsEnabled);
                    Click(w.FixSelected);
                    await w.CurrentWork;
                    Assert.Contains("Correções na cópia verificada (1)",w.Report.Text);
                    var remaining = w.Findings.Items.Cast<PrintFindingGroup>().SelectMany(g => g.Findings).ToArray();
                    Assert.DoesNotContain(remaining,i => i.Correction?.Rule == PrintBoxRule.ClipToMedia);
                    Assert.Contains(remaining,i => i.Correction?.Rule == PrintBoxRule.PreferTrim);
                    Assert.Contains(remaining,i => i.Page == 3 && i.Correction?.Rule == PrintBoxRule.SetTrim);
                    if (accept)
                    {
                        Click(w.RunFixes);
                        await w.CurrentWork;
                        Assert.Empty(w.Findings.Items);
                        Assert.Contains("Correções na cópia verificada (5)",w.Report.Text);
                        string report = w.Report.Text;
                        Click(w.RunFixes);
                        await w.CurrentWork;
                        Assert.Equal(report,w.Report.Text);
                        Click(w.AcceptFixes);
                        Assert.True(w.Accepted,w.Report.Text);
                    }
                    reviewed = true;
                    return w.Accepted;
                }
                finally { if (w.IsVisible) w.Close(); }
            });
            Assert.True(reviewed,f.Dialogs.LastMessage);
        }

        await Review(false);
        Assert.Equal(history,f.Vm.ReadUndoHistory());
        await Review(true);
        Assert.Equal(original,File.ReadAllBytes(f.Source));
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.Equal(history,f.Vm.ReadUndoHistory());
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Antes da prova",Assert.Single(PdfOutlineEngine.ReadBookmarks(f.Source)).Title);
        Assert.Empty(PrintBoxCorrections.Check(f.Source,PrintBoxRule.All,default));
        var json = JsonNode.Parse(await ReadQpdfAsync("--json",f.Source))!;
        var objects = json["qpdf"]![1]!;
        JsonNode? Resolve(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var id) && id.EndsWith(" R")
            ? objects["obj:"+id]!["value"] : node;
        var pages = json["pages"]!.AsArray().Select(p => Resolve(p!["object"])!).ToArray();
        int[] Rect(JsonNode? box) => Resolve(box)!.AsArray().Select(v => (int)v!).ToArray();
        Assert.Equal(new[]{10,40,250,180},Rect(pages[0]["/TrimBox"]));
        Assert.Null(pages[0]["/ArtBox"]);
        Assert.Equal(new[]{10,40,250,180},Rect(pages[0]["/BleedBox"]));
        Assert.Null(pages[1]["/TrimBox"]);
        Assert.Equal(new[]{20,55,230,165},Rect(pages[1]["/BleedBox"]));
        Assert.Equal(new[]{20,30,280,200},Rect(pages[2]["/TrimBox"]));
        Assert.Equal(new[]{20,30,280,200},Rect(pages[2]["/BleedBox"]));
        using var before = f.Service.Open(f.Other);
        using var after = f.Service.Open(f.Source);
        for (int i=0;i<3;i++)
        {
            using var a = before.RenderForPrint(i,1,null,default);
            using var b = after.RenderForPrint(i,1,null,default);
            Assert.Equal(a.Bytes,b.Bytes);
        }
    });

    [Fact]
    public Task PreflightCommitsActiveTypingAtTheMovedPositionAndKeepsTheFontAfterSaving() => Sta(async () =>
    {
        await using var f = new Fixture();
        var builder = new PdfDocumentBuilder();
        var face = builder.AddStandard14Font(Standard14Font.TimesBoldItalic);
        var first = builder.AddPage(500,600);
        first.AddText("Contrato",17,new(42,510),face);
        first.AddText("Origem",13,new(40,180),face);
        builder.AddPage(500,600).AddText("Anexo",13,new(40,180),face);
        var original = builder.Build();
        File.WriteAllBytes(f.Source,original);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.SetZoom(1,rebuildNow:true);
        viewer.IsEditMode = true;
        var page = viewer.GetPageModel(0)!;
        var word = page.TextObjects.Single(t => t.CurrentText == "Contrato");
        string? font = word.Font?.BaseFont;
        viewer.SelectObjectAt(0,word.BoundingBox.CenterX,page.HeightPt-word.BoundingBox.CenterY);
        viewer.TextDestinationPage = "2";
        viewer.TextLeftPt = "104";
        viewer.TextTopPt = "86";
        await viewer.PositionSelectedTextCommand.ExecuteAsync(null);
        viewer = f.Vm.Viewer!;
        var destination = viewer.GetPageModel(1)!;
        var moved = destination.TextObjects.Single(t => t.CurrentText == "Contrato");
        Assert.Equal(104,moved.BoundingBox.Left,2);
        Assert.Equal(86,destination.HeightPt-moved.BoundingBox.Top,2);
        var anchor = moved.OriginalBaselineStart!.Value;
        // A different initial glyph has a different ink bearing, even at the same text origin.
        var control = new PdfDocumentBuilder();
        var controlFont = control.AddStandard14Font(Standard14Font.TimesBoldItalic);
        control.AddPage(500,600).AddText("Revisado",17,new(anchor.X,anchor.Y),controlFont);
        File.WriteAllBytes(f.Other,control.Build());
        var reference = Assert.Single(new PdfAnalyzer().Analyze(f.Other).Pages[0].TextObjects);
        viewer.IsEditMode = true;
        viewer.SetZoom(1,rebuildNow:true);
        Assert.NotNull(viewer.BeginInlineEdit(1,moved.BoundingBox.CenterX,destination.HeightPt-moved.BoundingBox.CenterY));
        viewer.TextDraft!.Text = "Revisado";
        await f.Vm.ReviewPrintCorrectionsAsync((source,_,output) =>
        {
            var repaired = PrintBoxCorrections.Apply(source,output,PrintBoxRule.All,null,default);
            return Task.FromResult(repaired.Count > 0);
        });
        Assert.Equal("Correções de impressão aplicadas.",f.Vm.StatusText);
        Assert.Equal(original,File.ReadAllBytes(f.Source));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var saved = new PdfAnalyzer().Analyze(f.Source).Pages;
        Assert.Equal("Origem",Assert.Single(saved[0].TextObjects).CurrentText);
        Assert.Contains(saved[1].TextObjects,t => t.CurrentText == "Anexo");
        var final = Assert.Single(saved[1].TextObjects,t => t.CurrentText == "Revisado");
        Assert.Equal(font,final.Font?.BaseFont);
        Assert.Equal(17,final.FontSize,2);
        Assert.Equal(anchor,final.OriginalBaselineStart);
        Assert.Equal(reference.BoundingBox.Left,final.BoundingBox.Left,2);
        Assert.Equal(reference.BoundingBox.Top,final.BoundingBox.Top,2);
        Assert.Empty(PrintBoxCorrections.Check(f.Source,PrintBoxRule.All,default));
    });

    [Fact]
    public Task PreflightLeavesInvalidGeometryForReviewAndExportsOnlyRealCorrections() => Sta(async () =>
    {
        await using var f = new Fixture();
        File.WriteAllBytes(f.Source, ProductionBoxPdf("/TrimBox [400 50 500 120]"));
        var rules = PrintBoxRule.SetBleed;
        var issues = PrintBoxCorrections.Check(f.Source,rules,default);
        var manual = Assert.Single(issues,i => i.Page == 3);
        Assert.Equal(PrintBoxRule.None,manual.Rule);
        var noChange = Path.Combine(f.Folder,"sem-alteracao.pdf");
        PrintBoxCorrections.Apply(f.Source,noChange,rules,manual,default);
        Assert.False(File.Exists(noChange));
        var profile = new PrintInspectionProfile { BoxRules = PrintBoxRule.All };
        var path = Path.Combine(f.Folder,"perfil.json");
        profile.Save(path);
        Assert.Equal(profile,PrintInspectionProfile.Load(path));
        var corrected = Path.Combine(f.Folder,"corrigido.pdf");
        var changes = PrintBoxCorrections.Apply(f.Source,corrected,profile.BoxRules,null,default).Where(c => c.Rule != PrintBoxRule.None).ToArray();
        var unresolved = PrintBoxCorrections.Check(corrected,profile.BoxRules,default);
        Assert.All(unresolved,i => Assert.Equal(PrintBoxRule.None,i.Rule));
        Assert.Contains(unresolved,i => i.Page == 3);
        var report = new PrintInspectionReport("Prova.pdf",profile,unresolved.Select(i => i.Message).ToArray(),changes);
        var xml = Path.Combine(f.Folder,"prova.xml");
        report.Save(xml);
        var doc = XDocument.Load(xml);
        Assert.Equal("All",(string?)doc.Descendants("regras").Single().Attribute("caixas"));
        Assert.Equal(changes.Length,doc.Descendants("correcao").Count());
        Assert.Equal(unresolved.Count,doc.Descendants("ocorrencia").Count());
        Assert.All(doc.Descendants("correcao"),e => Assert.Equal("1",(string?)e.Attribute("pagina")));
    });
}
