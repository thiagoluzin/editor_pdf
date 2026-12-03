using System.IO;
using System.Text;
using System.Windows.Controls.Primitives;
using PDFStudio.App;
using PDFStudio.Core.JavaScript;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Support;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    private static byte[] BuildInteractiveBatch7Pdf()
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        const string content = "BT /F1 12 Tf 36 240 Td (Documento Interativo Lote 7) Tj ET";
        return SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [6 0 R 7 0 R] >> >>")),
            (2, B("<< /Type /Pages /Count 2 /Kids [3 0 R 8 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 300] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R /Annots [6 0 R 7 0 R] >>")),
            (4, B($"<< /Length {content.Length} >>\nstream\n{content}\nendstream")),
            (5, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (6, B("<< /Type /Annot /Subtype /Widget /FT /Tx /T (Valor) /V (10) /Rect [36 180 180 205] /P 3 0 R /F 4 >>")),
            (7, B("<< /Type /Annot /Subtype /Widget /FT /Btn /Ff 65536 /T (BotaoEnviar) /Rect [200 180 300 205] /P 3 0 R /F 4 >>")),
            (8, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 300] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>")),
        ]);
    }

    [Fact]
    public Task JavaScriptDebuggerWindowRunsScriptsHitsBreakpointsAndInspectsFields() => Sta(async () =>
    {
        await using var f = new Fixture();
        File.WriteAllBytes(f.Source, BuildInteractiveBatch7Pdf());
        var folderJs = Directory.CreateTempSubdirectory("pdfstudio-app-folderjs-");
        try
        {
            File.WriteAllText(Path.Combine(folderJs.FullName, "defs.js"), "function dobrar(x) { return x * 2; }");
            var window = new JavaScriptDebuggerWindow(f.Source, folderJs.FullName)
            {
                Left = -16000, ShowActivated = false, ShowInTaskbar = false
            };
            window.Show();
            try
            {
                window.ScriptEditor.Text =
                    "var v = Number(this.getField('Valor').value);\n" +
                    "var d = dobrar(v);\n" +
                    "this.getField('Valor').value = String(d);\n" +
                    "console.println('Dobro=' + d);";
                window.BreakpointLineBox.Text = "3";

                window.RunButton.RaiseEvent(new System.Windows.RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.True(window.CurrentContext.PausedAtBreakpoint);
                Assert.Equal(3, window.CurrentContext.PausedLine);
                Assert.True(window.StepContinueButton.IsEnabled);
                Assert.Equal("10", window.CurrentContext.Fields["Valor"]);

                window.StepContinueButton.RaiseEvent(new System.Windows.RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.False(window.CurrentContext.PausedAtBreakpoint);
                Assert.Equal("20", window.CurrentContext.Fields["Valor"]);
                Assert.Contains("Dobro=20", window.ConsoleOutput.Text);
                Assert.Contains(window.FieldsList.Items.Cast<string>(), s => s == "Valor = 20");
                Assert.NotEmpty(window.TraceList.Items);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            folderJs.Delete(true);
        }
    });

    [Fact]
    public Task AllJavaScriptsWindowEditsDocumentAndPageActionsAndSavesCopy() => Sta(async () =>
    {
        await using var f = new Fixture();
        var originalBytes = BuildInteractiveBatch7Pdf();
        File.WriteAllBytes(f.Source, originalBytes);
        var destination = Path.Combine(f.Folder, "com-acoes.pdf");

        var window = new AllJavaScriptsWindow(f.Source, _ => destination)
        {
            Left = -16000, ShowActivated = false, ShowInTaskbar = false
        };
        window.Show();
        try
        {
            var rows = window.ScriptsList.Items.Cast<AllJavaScriptsWindow.ScriptRow>().ToArray();
            var willSave = Assert.Single(rows, r => r.Entry.Id == "doc:WS");
            var pageOpen = Assert.Single(rows, r => r.Entry.Id == "page:0:O");

            window.ScriptsList.SelectedItem = willSave;
            window.CodeEditor.Text = "console.println('Validacao antes de salvar');";

            window.ScriptsList.SelectedItem = pageOpen;
            window.CodeEditor.Text = "this.getField('Valor').value = '55';";

            window.SaveCopyButton.RaiseEvent(new System.Windows.RoutedEventArgs(ButtonBase.ClickEvent));

            Assert.True(File.Exists(destination));
            Assert.Equal(originalBytes, File.ReadAllBytes(f.Source));

            var docActions = PdfActionsEngine.ReadDocumentActions(destination);
            var pageActions = PdfActionsEngine.ReadPageActions(destination, 0);
            Assert.Contains("Validacao antes de salvar", docActions[DocumentActionTrigger.WillSave]);
            Assert.Contains("55", pageActions[PageActionTrigger.PageOpen]);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task JavaScriptLaunchAndSubmitFormActionsEnforcePromptsAndProtectedView() => Sta(async () =>
    {
        await using var f = new Fixture();
        File.WriteAllBytes(f.Source, BuildInteractiveBatch7Pdf());
        var withJs = Path.Combine(f.Folder, "link-js.pdf");
        var withLaunch = Path.Combine(f.Folder, "link-launch.pdf");
        var withSubmit = Path.Combine(f.Folder, "submit.pdf");

        PdfActionsEngine.WriteLinkJavaScriptAction(f.Source, withJs, 0, ModelBounds.FromEdges(20, 40, 120, 60), "this.getField('Valor').value = '77';");
        var linkCode = Assert.Single(PdfActionsEngine.ReadLinkJavaScriptActions(withJs, 0));
        var ctx = new PdfJavaScriptContext();
        Assert.False(PdfActionsEngine.ExecuteJavaScriptAction(linkCode, ctx, isProtectedView: true).Success);
        Assert.True(PdfActionsEngine.ExecuteJavaScriptAction(linkCode, ctx, isProtectedView: false).Success);
        Assert.Equal("77", ctx.Fields["Valor"]);

        PdfActionsEngine.WriteLinkLaunchAction(withJs, withLaunch, 0, ModelBounds.FromEdges(20, 70, 120, 90), "manual.pdf");
        var launch = Assert.Single(PdfActionsEngine.ReadLaunchActions(withLaunch, 0));
        bool launched = false;
        Assert.False(PdfActionsEngine.DispatchLaunchAction(launch, isProtectedView: false, _ => false, _ => launched = true).Launched);
        Assert.True(PdfActionsEngine.DispatchLaunchAction(launch, isProtectedView: false, _ => true, _ => launched = true).Launched);
        Assert.True(launched);

        PdfActionsEngine.WriteSubmitFormAction(withLaunch, withSubmit, "BotaoEnviar",
            new SubmitFormAction("https://servidor.local/submit", SubmitFormFormat.HtmlForm));
        var submit = PdfActionsEngine.ReadSubmitFormAction(withSubmit, "BotaoEnviar");
        Assert.NotNull(submit);

        SubmitFormPayload? payload = null;
        var res = PdfActionsEngine.DispatchSubmitForm(submit!, ctx.Fields, isProtectedView: false, _ => true, p => payload = p);
        Assert.True(res.Sent);
        Assert.Contains("Valor=77", payload!.Body);
    });

    [Fact]
    public Task FolderLevelJavaScriptLoadsFunctionsIntoDocumentActionRuntime() => Sta(async () =>
    {
        await using var f = new Fixture();
        File.WriteAllBytes(f.Source, BuildInteractiveBatch7Pdf());
        var folderJs = Directory.CreateTempSubdirectory("pdfstudio-folderjs-doc-");
        try
        {
            File.WriteAllText(Path.Combine(folderJs.FullName, "util.js"), "function carimbarNome(s) { return s.toUpperCase(); }");
            var withAction = Path.Combine(f.Folder, "doc-act.pdf");
            PdfActionsEngine.WriteDocumentActions(f.Source, withAction, new Dictionary<DocumentActionTrigger, string>
            {
                [DocumentActionTrigger.WillPrint] = "this.getField('Saida').value = carimbarNome('aprovado');"
            });

            var ctx = new PdfJavaScriptContext();
            var exec = PdfActionsEngine.ExecuteDocumentAction(withAction, DocumentActionTrigger.WillPrint, ctx, folderJs.FullName);
            Assert.True(exec.Success, exec.ErrorMessage);
            Assert.Equal("APROVADO", ctx.Fields["Saida"]);
        }
        finally
        {
            folderJs.Delete(true);
        }
    });
}
