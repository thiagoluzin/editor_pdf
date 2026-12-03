using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.App;
using PDFStudio.Core.Forms;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Support;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task ExistingSelectionScriptReadsAnIndirectStreamAndKeepsRejectedChoicesOutOfTheHistory() => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        const string script = "if ( ! event.willCommit )\n getField( 'D\\'agua' ).value = event.change";
        File.WriteAllBytes(f.Source,SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R 5 0 R 6 0 R] >> >>")),
            (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 180] /Resources << >> /Annots [4 0 R 5 0 R 6 0 R] >>")),
            (4,B("<< /Subtype /Widget /FT /Ch /T (Tipo) /Opt [[(A) (Sol)] [(B) (Chuva)] [(C) (Mar)]] /I [0] /V (A) /Rect [10 100 140 140] /AA << /K 7 0 R >> >>")),
            (5,B("<< /Subtype /Widget /FT /Tx /T (D'agua) /V (Sol) /MaxLen 3 /Rect [10 58 140 88] >>")),
            (6,B("<< /Subtype /Widget /FT /Ch /T (Composta) /Opt [(A) (B)] /Rect [10 10 140 48] /AA << /K << /S /JavaScript /JS 8 0 R /Next 9 0 R >> >> >>")),
            (7,B("<< /S /JavaScript /JS 8 0 R >>")),
            (8,B($"<< /Length {script.Length} >>\nstream\n{script}\nendstream")),
            (9,B("<< /S /Named /N /FirstPage >>"))]));
        await f.Open();
        var vm = f.Vm;
        var field = vm.FormFields.Single(x => x.Name == "Tipo");
        Assert.Equal(new ChoiceCopyRule("D'agua",false),field.ChoiceCopy);
        var another = vm.FormFields.Single(x => x.Name == "Composta");
        Assert.True(another.HasOtherSelectionAction);
        Assert.False(vm.Viewer!.SetChoiceCopy(another,field.ChoiceCopy));
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(vm,services) { Left = -15000, ShowInTaskbar = false };
        try
        {
            main.Show();
            vm.OpenInspectorTabCommand.Execute("Formularios");
            vm.SelectedFormField = field;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var list = (ListBox)main.ChoiceEditor.FindName("OptionsList");
            var history = vm.ReadUndoHistory().ToArray();
            list.SelectedIndex = 1;
            Assert.Equal(0,list.SelectedIndex);
            Assert.Equal(history,vm.ReadUndoHistory());
            Assert.Contains("3 caracteres",vm.Viewer.EditMessage);
            list.SelectedIndex = 2;
            Assert.Equal("Mar",vm.FormFields.Single(x => x.Name == "D'agua").Value);
            await vm.SaveCommand.ExecuteAsync(null);
            var saved = AcroFormEngine.ReadFields(f.Source);
            Assert.True(saved.Single(x => x.Name == "Composta").HasOtherSelectionAction);
            Assert.Equal("Mar",saved.Single(x => x.Name == "D'agua").Value);
        }
        finally { main.Close(); }
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public Task SelectingAnOptionCopiesItsLabelOrExportValueAcrossPagesAndUndoesBothAnswers(bool combo, bool export) => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        const string target = "Descrição \"rota\"";
        string targetHex = "<FEFF" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(target)) + ">";
        var bytes = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R 8 0 R 11 0 R 12 0 R 13 0 R 16 0 R] >> >>")),
            (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 240 280] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /Resources << >> /Annots [6 0 R 9 0 R 11 0 R 12 0 R] >>")),
            (4,B("<< /Type /Page /Parent 2 0 R /Resources << >> /Annots [7 0 R 10 0 R 13 0 R 16 0 R] >>")),
            (5,B($"<< /FT /Ch /Ff {(combo ? 1 << 17 : 0)} /T (Rota) /Opt [[(N) (Norte)] [(S) (Sul)]] /V (N) /I [0] /Kids [6 0 R 7 0 R] /AA 14 0 R >>")),
            (6,B("<< /Subtype /Widget /Parent 5 0 R /Rect [10 170 190 210] >>")),
            (7,B("<< /Subtype /Widget /Parent 5 0 R /Rect [10 170 190 210] >>")),
            (8,B($"<< /FT /Tx /T {targetHex} /V (Anterior) /Kids [9 0 R 10 0 R] >>")),
            (9,B("<< /Subtype /Widget /Parent 8 0 R /Rect [10 110 190 145] >>")),
            (10,B("<< /Subtype /Widget /Parent 8 0 R /Rect [10 110 190 145] >>")),
            (11,B("<< /Subtype /Widget /FT /Tx /T (Senha) /Ff 8192 /Rect [10 10 80 40] >>")),
            (12,B("<< /Subtype /Widget /FT /Tx /T (Curto) /MaxLen 1 /Rect [90 10 150 40] >>")),
            (13,B("<< /Subtype /Widget /FT /Ch /T (Outra lista) /Opt [(A) (B)] /Rect [10 50 120 80] /AA 14 0 R >>")),
            (14,B("<< /V 15 0 R >>")),
            (15,B("<< /S /JavaScript /JS (event.rc = true;) >>")),
            (16,B("<< /Subtype /Widget /FT /Ch /T (Lista personalizada) /Opt [(A) (B)] /Rect [130 40 210 80] /AA << /K 15 0 R >> >>"))]);
        File.WriteAllBytes(f.Source,bytes);
        await f.Open();
        using var services = new ServiceCollection().BuildServiceProvider();
        var vm = f.Vm;
        var main = new MainWindow(vm,services) { Left = -15000, ShowInTaskbar = false };
        try
        {
            main.Show();
            vm.OpenInspectorTabCommand.Execute("Formularios");
            PdfFormField Source() => vm.FormFields.First(w => w.Name == "Rota");
            void Answers(string selected,string copied)
            {
                Assert.All(vm.FormFields.Where(w => w.Name == "Rota"),w => Assert.Equal(selected,w.Value));
                Assert.All(vm.FormFields.Where(w => w.Name == target),w => Assert.Equal(copied,w.Value));
            }
            async Task Pick(int index)
            {
                vm.SelectedFormField = Source();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var input = (System.Windows.Controls.Primitives.Selector)main.ChoiceEditor.FindName(combo ? "DropDown" : "OptionsList");
                Assert.True(input.IsVisible);
                input.SelectedIndex = index;
            }
            vm.SelectedFormField = Source();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.True(main.ChoiceCopySettings.IsEnabled);
            var opened = main.Dispatcher.InvokeAsync(() => main.ChoiceCopySettings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            await WaitFor(() => main.OwnedWindows.OfType<ChoiceCopyWindow>().Any(w => w.IsVisible));
            var dialog = Assert.Single(main.OwnedWindows.OfType<ChoiceCopyWindow>());
            try
            {
                Assert.DoesNotContain("Senha",dialog.Target.Items.Cast<string>());
                dialog.Mode.SelectedIndex = export ? 2 : 1;
                Assert.False(dialog.Apply.IsEnabled);
                dialog.Target.SelectedItem = "Curto";
                Assert.Equal(export,dialog.Apply.IsEnabled);
                dialog.Target.SelectedItem = target;
                dialog.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
            await opened;
            Assert.All(vm.FormFields.Where(w => w.Name == "Rota"),w => Assert.Equal(new ChoiceCopyRule(target,export),w.ChoiceCopy));
            await Pick(1);
            Answers("S",export ? "S" : "Sul");
            await vm.UndoCommand.ExecuteAsync(null);
            Answers("N","Anterior");
            await vm.RedoCommand.ExecuteAsync(null);
            Answers("S",export ? "S" : "Sul");
            Assert.Equal(bytes,File.ReadAllBytes(f.Source));
            await vm.SaveCommand.ExecuteAsync(null);
            Assert.False(vm.HasUnsavedEdits,vm.StatusText);
            Assert.Equal(new ChoiceCopyRule(target,export),Source().ChoiceCopy);
            var fields = AcroFormEngine.ReadFields(f.Source);
            Assert.All(fields.Where(w => w.Name == "Rota"),w => Assert.Equal(new ChoiceCopyRule(target,export),w.ChoiceCopy));
            Assert.All(fields.Where(w => w.Name == target),w => Assert.Equal(export ? "S" : "Sul",w.Value));
            Assert.Null(fields.Single(w => w.Name == "Outra lista").ChoiceCopy);
            Assert.False(fields.Single(w => w.Name == "Lista personalizada").CanConfigureChoiceCopy);
            var json = JsonNode.Parse(await ReadQpdfAsync("--json","--json-key=qpdf",f.Source))!["qpdf"]![1]!;
            var owner = json.AsObject().Select(p => p.Value?["value"]).OfType<JsonObject>().Single(d => (string?)d["/T"] == "u:Rota");
            var actions = owner["/AA"]!.AsObject();
            Assert.Contains(export ? "event.changeEx;" : "event.change;",(string?)actions["/K"]!["/JS"]);
            Assert.NotNull(actions["/V"]);
            await Pick(0);
            Answers("N",export ? "N" : "Norte");
            Assert.True(vm.Viewer!.SetChoiceCopy(Source(),null));
            await vm.SaveCommand.ExecuteAsync(null);
            Assert.All(AcroFormEngine.ReadFields(f.Source).Where(w => w.Name == "Rota"),w => Assert.Null(w.ChoiceCopy));
            await Pick(1);
            Answers("S",export ? "N" : "Norte");
            await vm.SaveCommand.ExecuteAsync(null);
        }
        finally { main.Close(); }
    });
}
