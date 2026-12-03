using System.Text;
using PDFStudio.Core.JavaScript;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Support;
using Xunit;

namespace PDFStudio.Tests.Unit.Core;

public sealed class Batch7JavaScriptAndActionsTests
{
    private static byte[] BuildFormAndActionPdf()
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        const string content = "BT /F1 12 Tf 36 240 Td (Formulario Acoes Batch 7) Tj ET";
        return SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [6 0 R 7 0 R] >> >>")),
            (2, B("<< /Type /Pages /Count 2 /Kids [3 0 R 8 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 300] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R /Annots [6 0 R 7 0 R] >>")),
            (4, B($"<< /Length {content.Length} >>\nstream\n{content}\nendstream")),
            (5, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (6, B("<< /Type /Annot /Subtype /Widget /FT /Tx /T (Total) /V (10) /Rect [36 180 180 205] /P 3 0 R /F 4 >>")),
            (7, B("<< /Type /Annot /Subtype /Widget /FT /Btn /Ff 65536 /T (EnviarBtn) /Rect [200 180 300 205] /P 3 0 R /F 4 >>")),
            (8, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 300] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>")),
        ]);
    }

    [Fact]
    public void PdfJavaScriptEngine_ExecutesFieldsControlFlowFunctionsBreakpointsAndFolderScripts()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-folderjs7-");
        try
        {
            File.WriteAllText(
                Path.Combine(folder.FullName, "01-helper.js"),
                "function somaComTaxa(a, b) {\n  return a + b + 5;\n}\n");

            var engine = new PdfJavaScriptEngine();
            var context = new PdfJavaScriptContext { NumPages = 3 };
            context.Fields["Preco"] = "100";

            FolderLevelJavaScriptLoader.ExecuteFolderScripts(engine, context, folder.FullName);

            string script =
                "var base = Number(this.getField('Preco').value);\n" +
                "var resultado = somaComTaxa(base, 20);\n" +
                "this.getField('Final').value = String(resultado);\n" +
                "console.println('Total=' + resultado);";

            context.Breakpoints.Add(3);
            var paused = engine.Execute(script, context, startLine: 1, ignoreBreakpoints: false);
            Assert.True(paused.Success, paused.ErrorMessage);
            Assert.True(paused.HitBreakpoint);
            Assert.Equal(3, paused.BreakpointLine);
            Assert.False(context.Fields.ContainsKey("Final"));

            var resumed = engine.Execute(script, context, startLine: paused.BreakpointLine!.Value, ignoreBreakpoints: true);
            Assert.True(resumed.Success, resumed.ErrorMessage);
            Assert.False(resumed.HitBreakpoint);
            Assert.Equal("125", context.Fields["Final"]);
            Assert.Contains("Total=125", resumed.ConsoleLines);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public void PdfActionsEngine_ReadsWritesAndExecutesDocumentAndPageActions()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-docpage7-");
        try
        {
            var source = Path.Combine(folder.FullName, "origem.pdf");
            var withDocActions = Path.Combine(folder.FullName, "doc-actions.pdf");
            var withPageActions = Path.Combine(folder.FullName, "page-actions.pdf");
            File.WriteAllBytes(source, BuildFormAndActionPdf());

            PdfActionsEngine.WriteDocumentActions(source, withDocActions, new Dictionary<DocumentActionTrigger, string>
            {
                [DocumentActionTrigger.WillSave] = "this.getField('StatusSave').value = 'WS_OK';",
                [DocumentActionTrigger.DidPrint] = "console.println('Impresso');"
            });

            var readDoc = PdfActionsEngine.ReadDocumentActions(withDocActions);
            Assert.Equal("this.getField('StatusSave').value = 'WS_OK';", readDoc[DocumentActionTrigger.WillSave]);
            Assert.Equal("console.println('Impresso');", readDoc[DocumentActionTrigger.DidPrint]);

            PdfActionsEngine.WritePageActions(
                withDocActions,
                withPageActions,
                pageIndex: 1,
                openJs: "this.getField('Pagina2').value = 'Aberta';",
                closeJs: "console.println('Fechando p2');");

            var readPage = PdfActionsEngine.ReadPageActions(withPageActions, pageIndex: 1);
            Assert.Equal("this.getField('Pagina2').value = 'Aberta';", readPage[PageActionTrigger.PageOpen]);
            Assert.Equal("console.println('Fechando p2');", readPage[PageActionTrigger.PageClose]);

            var ctx = new PdfJavaScriptContext { NumPages = 2 };
            PdfActionsEngine.ExecuteDocumentAction(withPageActions, DocumentActionTrigger.WillSave, ctx);
            PdfActionsEngine.ExecutePageAction(withPageActions, 1, PageActionTrigger.PageOpen, ctx);
            Assert.Equal("WS_OK", ctx.Fields["StatusSave"]);
            Assert.Equal("Aberta", ctx.Fields["Pagina2"]);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public void PdfActionsEngine_ReadsWritesAndDispatchesLaunchAndJavaScriptLinkActions()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-linkact7-");
        try
        {
            var source = Path.Combine(folder.FullName, "base.pdf");
            var withJsLink = Path.Combine(folder.FullName, "link-js.pdf");
            var withLaunchLink = Path.Combine(folder.FullName, "link-launch.pdf");
            File.WriteAllBytes(source, BuildFormAndActionPdf());

            PdfActionsEngine.WriteLinkJavaScriptAction(
                source, withJsLink, 0, ModelBounds.FromEdges(20, 40, 120, 60),
                "app.alert('Link JS ok'); this.getField('Clicado').value = 'sim';");

            var jsLinks = PdfActionsEngine.ReadLinkJavaScriptActions(withJsLink, 0);
            var jsCode = Assert.Single(jsLinks);

            var protectedCtx = new PdfJavaScriptContext();
            var blocked = PdfActionsEngine.ExecuteJavaScriptAction(jsCode, protectedCtx, isProtectedView: true);
            Assert.False(blocked.Success);

            var allowedCtx = new PdfJavaScriptContext();
            var ok = PdfActionsEngine.ExecuteJavaScriptAction(jsCode, allowedCtx, isProtectedView: false);
            Assert.True(ok.Success, ok.ErrorMessage);
            Assert.Equal("sim", allowedCtx.Fields["Clicado"]);
            Assert.Contains("Link JS ok", ok.Alerts);

            PdfActionsEngine.WriteLinkLaunchAction(
                withJsLink, withLaunchLink, 0, ModelBounds.FromEdges(20, 80, 120, 100),
                @"C:\docs\anexo.exe", "/quiet");
            var launches = PdfActionsEngine.ReadLaunchActions(withLaunchLink, 0);
            var launch = Assert.Single(launches);
            Assert.True(launch.IsRiskyExtension);
            Assert.Equal("/quiet", launch.Parameters);

            bool launched = false;
            Assert.False(PdfActionsEngine.DispatchLaunchAction(launch, isProtectedView: true, _ => true, _ => launched = true).Launched);
            Assert.False(launched);
            Assert.False(PdfActionsEngine.DispatchLaunchAction(launch, isProtectedView: false, _ => false, _ => launched = true).Launched);
            Assert.False(launched);
            Assert.True(PdfActionsEngine.DispatchLaunchAction(launch, isProtectedView: false, _ => true, _ => launched = true).Launched);
            Assert.True(launched);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public void PdfActionsEngine_BuildsAndDispatchesSubmitFormPayloadsWithPromptAndProtectedViewBlock()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-submit7-");
        try
        {
            var source = Path.Combine(folder.FullName, "form.pdf");
            var withSubmit = Path.Combine(folder.FullName, "form-submit.pdf");
            File.WriteAllBytes(source, BuildFormAndActionPdf());

            var spec = new SubmitFormAction("https://intranet.local/receber", SubmitFormFormat.Xfdf, IncludeEmptyFields: false);
            PdfActionsEngine.WriteSubmitFormAction(source, withSubmit, "EnviarBtn", spec);
            var loaded = PdfActionsEngine.ReadSubmitFormAction(withSubmit, "EnviarBtn");
            Assert.NotNull(loaded);
            Assert.Equal(spec.TargetUrl, loaded!.TargetUrl);
            Assert.Equal(SubmitFormFormat.Xfdf, loaded.Format);

            var fields = new Dictionary<string, string> { ["Nome"] = "Ana", ["Total"] = "42", ["Vazio"] = "" };
            SubmitFormPayload? sentPayload = null;
            Assert.False(PdfActionsEngine.DispatchSubmitForm(loaded, fields, isProtectedView: true, _ => true, p => sentPayload = p).Sent);
            Assert.Null(sentPayload);
            Assert.False(PdfActionsEngine.DispatchSubmitForm(loaded, fields, isProtectedView: false, _ => false, p => sentPayload = p).Sent);
            Assert.Null(sentPayload);

            var dispatched = PdfActionsEngine.DispatchSubmitForm(loaded, fields, isProtectedView: false, _ => true, p => sentPayload = p);
            Assert.True(dispatched.Sent);
            Assert.NotNull(sentPayload);
            Assert.Contains("<field name=\"Total\"><value>42</value></field>", sentPayload!.Body);
            Assert.DoesNotContain("Vazio", sentPayload.Body);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public void PdfActionsEngine_ReadsAndSavesAllJavaScriptsInUnifiedPass()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-alljs7-");
        try
        {
            var source = Path.Combine(folder.FullName, "base.pdf");
            var saved = Path.Combine(folder.FullName, "salvo.pdf");
            File.WriteAllBytes(source, BuildFormAndActionPdf());

            var allSlots = PdfActionsEngine.ReadAllScripts(source, includeEmptySlots: true).ToList();
            int wsIdx = allSlots.FindIndex(s => s.Id == "doc:WS");
            int pageOpenIdx = allSlots.FindIndex(s => s.Id == "page:0:O");
            Assert.True(wsIdx >= 0);
            Assert.True(pageOpenIdx >= 0);

            allSlots[wsIdx] = allSlots[wsIdx] with { Code = "console.println('Before Save');" };
            allSlots[pageOpenIdx] = allSlots[pageOpenIdx] with { Code = "this.getField('Total').value = '99';" };

            PdfActionsEngine.SaveAllScripts(source, saved, allSlots);

            var active = PdfActionsEngine.ReadAllScripts(saved, includeEmptySlots: false);
            Assert.Contains(active, s => s.Id == "doc:WS" && s.Code.Contains("Before Save"));
            Assert.Contains(active, s => s.Id == "page:0:O" && s.Code.Contains("99"));
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
