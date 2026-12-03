using System.IO;
using System.Text;
using PDFStudio.App;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Signatures;
using PDFStudio.Core.Split;
using PDFStudio.Tests.Unit.Support;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    private static byte[] BuildBatch12PolylinePdf()
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        string p1 = "BT /F1 12 Tf 36 240 Td (Nota Fiscal Electronica) Tj ET 25 25 m 90 80 l 170 50 l 260 130 l S";
        string p2 = "BT /F1 12 Tf 36 240 Td (Folha Complementar) Tj ET";
        return SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 300] /Resources << /Font << /F1 7 0 R >> >> /Contents 5 0 R >>")),
            (4, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 300] /Resources << /Font << /F1 7 0 R >> >> /Contents 6 0 R >>")),
            (5, B($"<< /Length {p1.Length} >>\nstream\n{p1}\nendstream")),
            (6, B($"<< /Length {p2.Length} >>\nstream\n{p2}\nendstream")),
            (7, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
        ]);
    }

    [Fact]
    public Task EInvoicePdfA3AndPreflightAuditTrailWorkInExtrasWindow() => Sta(async () =>
    {
        var tempDir = Directory.CreateTempSubdirectory("pdfstudio-b12-einvoice-");
        try
        {
            var srcPdf = Path.Combine(tempDir.FullName, "src.pdf");
            var xmlPath = Path.Combine(tempDir.FullName, "factur-x.xml");
            var outPdfA3 = Path.Combine(tempDir.FullName, "einvoice.pdf");
            var outAudit = Path.Combine(tempDir.FullName, "audited.pdf");

            File.WriteAllBytes(srcPdf, BuildBatch12PolylinePdf());
            File.WriteAllText(xmlPath, """
                <?xml version="1.0" encoding="utf-8"?>
                <rsm:CrossIndustryInvoice xmlns:rsm="urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100">
                  <rsm:ExchangedDocument><ID>FX-2026-77</ID></rsm:ExchangedDocument>
                </rsm:CrossIndustryInvoice>
                """);

            var window = new PrepressAndStandardsExtrasWindow(srcPdf, initialTabIndex: 0)
            {
                Left = -16000, ShowInTaskbar = false, ShowActivated = false
            };
            window.Show();
            try
            {
                var info = await window.ExportEInvoiceToPathAsync(xmlPath, outPdfA3, "BASIC");
                Assert.Equal("BASIC", info.ConformanceLevel);
                Assert.True(PdfAEngine.Validate(outPdfA3, "PDF/A-3b").IsCompliant);
                Assert.Contains("FX-2026-77", EInvoicePdfA3Exporter.TryRead(outPdfA3)!.XmlContent);

                var audit = await window.EmbedAuditTrailToPathAsync(outAudit, "Arlington");
                Assert.True(audit.Passed);
                Assert.Equal(audit.DocumentSha256, PreflightAuditTrail.TryRead(outAudit)!.DocumentSha256);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    });

    [Fact]
    public Task PageTemplatesAndLinesToCurvesWorkInExtrasWindow() => Sta(async () =>
    {
        var tempDir = Directory.CreateTempSubdirectory("pdfstudio-b12-tpl-");
        try
        {
            var srcPdf = Path.Combine(tempDir.FullName, "src.pdf");
            var withTpl = Path.Combine(tempDir.FullName, "tpl.pdf");
            var spawned = Path.Combine(tempDir.FullName, "spawned.pdf");
            var curvesPdf = Path.Combine(tempDir.FullName, "curves.pdf");
            File.WriteAllBytes(srcPdf, BuildBatch12PolylinePdf());

            var window = new PrepressAndStandardsExtrasWindow(srcPdf, initialTabIndex: 1)
            {
                Left = -16000, ShowInTaskbar = false, ShowActivated = false
            };
            window.Show();
            try
            {
                window.DefineTemplateToPath(withTpl, 1, "CapaModelo");
                int count = window.SpawnTemplateToPath(withTpl, spawned, "CapaModelo", 3);
                Assert.Equal(3, count);
                using (var doc = PdfDocument.Open(spawned))
                    Assert.Equal(3, doc.NumberOfPages);

                var curveRes = await window.ConvertLinesToCurvesToPathAsync(curvesPdf, 0.5);
                Assert.Equal(1, curveRes.PolylinesConverted);
                Assert.Equal(3, curveRes.LineSegmentsReplaced);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    });

    [Fact]
    public Task JobOptionsTrapPresetsJdfAndUsageRightsWorkInExtrasWindow() => Sta(async () =>
    {
        var tempDir = Directory.CreateTempSubdirectory("pdfstudio-b12-prepress-");
        try
        {
            static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
            var urPdf = Path.Combine(tempDir.FullName, "ur3.pdf");
            var urUpdated = Path.Combine(tempDir.FullName, "ur3-updated.pdf");
            var jobOut = Path.Combine(tempDir.FullName, "job.pdf");
            var trapOut = Path.Combine(tempDir.FullName, "trap.pdf");
            var jdfPath = Path.Combine(tempDir.FullName, "order.jdf");

            File.WriteAllBytes(urPdf, SyntheticPdf.Write([
                (1, B("<< /Type /Catalog /Pages 2 0 R /Perms << /UR3 5 0 R >> >>")),
                (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
                (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 320 220] /Resources << >> /Contents 4 0 R >>")),
                (4, B("<< /Length 2 >>\nstream\nBT\nendstream")),
                (5, B("<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /adbe.pkcs7.detached /ByteRange [0 12 24 36] /Reference [<< /Type /SigRef /TransformMethod /UR3 /TransformParams << /Type /TransformParams /Document [/FullSave] /V /2.2 >> >>] /Contents <00> >>"))
            ]));

            File.WriteAllText(jdfPath, """
                <?xml version="1.0" encoding="utf-8"?>
                <JDF ID="J9" JobID="ORD-909" DescriptiveName="Livro Capa Dura" Status="Ready" Types="DigitalPrinting" xmlns="http://www.CIP4.org/JDFSchema_1_1">
                  <ResourcePool>
                    <RunList><LayoutElement><FileSpec URL="ur3.pdf"/></LayoutElement></RunList>
                    <Media Dimension="612 792"/>
                  </ResourcePool>
                  <ResourceLinkPool><ComponentLink Amount="120"/></ResourceLinkPool>
                </JDF>
                """);

            var trapStore = new TrapPresetStore(Path.Combine(tempDir.FullName, "traps.json"));
            var window = new PrepressAndStandardsExtrasWindow(urPdf, trapStore, initialTabIndex: 2)
            {
                Left = -16000, ShowInTaskbar = false, ShowActivated = false
            };
            window.Show();
            try
            {
                Assert.NotNull(window.LastUsageRights);
                Assert.True(window.LastUsageRights!.HasUsageRights);
                Assert.Contains("Document:FullSave", window.LastUsageRights.Rights);

                UsageRightsPreserver.SaveIncrementalPageEntry(urPdf, urUpdated, 3, "Rotate", "180");
                Assert.True(UsageRightsPreserver.VerifySignedPrefixPreserved(urPdf, urUpdated));

                await window.ApplyJobOptionsToPathAsync(jobOut, DistillerJobOptions.BuiltInPresets[0]);
                Assert.True(File.Exists(jobOut));

                var customTrap = new TrapPreset("t-app", "Cartao Rigido", DefaultTrapWidthPt: 0.40);
                window.SaveAndEmbedTrapPresetToPath(trapOut, customTrap);
                Assert.Equal(0.40, TrapPresetStore.TryReadEmbeddedPreset(trapOut)!.DefaultTrapWidthPt);

                var jdf = window.LoadJdfFile(jdfPath);
                Assert.Equal("ORD-909", jdf.JobId);
                Assert.Equal(120, jdf.Copies);
                Assert.Contains("ORD-909", window.JdfDetailsBox.Text);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    });
}
