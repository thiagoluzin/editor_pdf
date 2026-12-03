using System.Text;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Signatures;
using PDFStudio.Core.Split;
using PDFStudio.Tests.Unit.Support;
using UglyToad.PdfPig;
using Xunit;

namespace PDFStudio.Tests.Unit.Core;

public sealed class Batch12StandardsPrepressP3Tests
{
    private static byte[] BuildPolylineAndTextPdf()
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        string p1 = "BT /F1 12 Tf 36 240 Td (Fatura Modelo Pagina 1) Tj ET 20 20 m 80 60 l 160 40 l 240 120 l 320 90 l S";
        string p2 = "BT /F1 12 Tf 36 240 Td (Anexo Pagina 2) Tj ET";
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
    public async Task EInvoicePdfA3AndPreflightAuditTrailWorkEndToEnd()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-einvoice-unit-");
        try
        {
            var srcPdf = Path.Combine(dir.FullName, "invoice.pdf");
            var xmlPath = Path.Combine(dir.FullName, "factur-x.xml");
            var pdfA3Out = Path.Combine(dir.FullName, "invoice-pdfa3.pdf");
            var auditedOut = Path.Combine(dir.FullName, "audited.pdf");

            File.WriteAllBytes(srcPdf, BuildPolylineAndTextPdf());
            File.WriteAllText(xmlPath, """
                <?xml version="1.0" encoding="UTF-8"?>
                <rsm:CrossIndustryInvoice xmlns:rsm="urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100">
                  <rsm:ExchangedDocument><ID>NF-2026-001</ID></rsm:ExchangedDocument>
                </rsm:CrossIndustryInvoice>
                """);

            var info = await EInvoicePdfA3Exporter.ExportAsync(srcPdf, pdfA3Out, new EInvoiceOptions(xmlPath, ConformanceLevel: "BASIC"));
            Assert.Equal("factur-x.xml", info.FileName);
            Assert.Equal("Alternative", info.Relationship);

            var readBack = EInvoicePdfA3Exporter.TryRead(pdfA3Out);
            Assert.NotNull(readBack);
            Assert.Equal("BASIC", readBack!.ConformanceLevel);
            Assert.Contains("NF-2026-001", readBack.XmlContent);
            Assert.True(PdfAEngine.Validate(pdfA3Out, "PDF/A-3b").IsCompliant);

            var audit = await PreflightAuditTrail.RunAndEmbedAsync(pdfA3Out, auditedOut, "Arlington");
            Assert.True(audit.Passed);
            var readAudit = PreflightAuditTrail.TryRead(auditedOut);
            Assert.NotNull(readAudit);
            Assert.Equal(audit.DocumentSha256, readAudit!.DocumentSha256);
            Assert.True(readAudit.Passed);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void UsageRightsPreserverAndPageTemplatesPreserveUr3AndSpawnPages()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-ur3-tpl-unit-");
        try
        {
            static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
            var urPdf = Path.Combine(dir.FullName, "ur3.pdf");
            var urUpdated = Path.Combine(dir.FullName, "ur3-inc.pdf");

            File.WriteAllBytes(urPdf, SyntheticPdf.Write([
                (1, B("<< /Type /Catalog /Pages 2 0 R /Perms << /UR3 5 0 R >> >>")),
                (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
                (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 200] /Contents 4 0 R >>")),
                (4, B("<< /Length 2 >>\nstream\nBT\nendstream")),
                (5, B("<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /adbe.pkcs7.detached /ByteRange [0 10 20 30] /Reference [<< /Type /SigRef /TransformMethod /UR3 /TransformParams << /Type /TransformParams /Document [/FullSave] /Form [/Add /FillIn] /V /2.2 >> >>] /Contents <00> >>"))
            ]));

            var inspected = UsageRightsPreserver.Inspect(urPdf);
            Assert.True(inspected.HasUsageRights);
            Assert.Contains("Document:FullSave", inspected.Rights);
            Assert.Contains("Form:FillIn", inspected.Rights);
            Assert.True(inspected.ByteRangeIntact);

            using (var reader = PdfTextObjectReader.OpenSignatureSnapshot(File.ReadAllBytes(urPdf)))
            {
                var updatedPage = PdfAEngine.SetEntry(reader.DictionaryOf(3)!, "Rotate", "90");
                UsageRightsPreserver.SaveIncrementalPreservingUsageRights(
                    urPdf,
                    urUpdated,
                    [(3, Encoding.Latin1.GetBytes(updatedPage))]);
            }

            Assert.True(UsageRightsPreserver.VerifySignedPrefixPreserved(urPdf, urUpdated));
            Assert.True(UsageRightsPreserver.Inspect(urUpdated).HasUsageRights);

            var tplSource = Path.Combine(dir.FullName, "src-tpl.pdf");
            var tplDefined = Path.Combine(dir.FullName, "with-tpl.pdf");
            var tplSpawned = Path.Combine(dir.FullName, "spawned.pdf");
            File.WriteAllBytes(tplSource, BuildPolylineAndTextPdf());

            PdfPageTemplates.DefineTemplateFromPage(tplSource, tplDefined, 1, "FolhaBase");
            var listed = PdfPageTemplates.ListTemplates(tplDefined);
            var tplEntry = Assert.Single(listed);
            Assert.Equal("FolhaBase", tplEntry.Name);
            Assert.Equal(1, tplEntry.PageNumber1Based);

            int totalPages = PdfPageTemplates.SpawnTemplatePage(tplDefined, tplSpawned, "FolhaBase", 3);
            Assert.Equal(3, totalPages);
            using (var spawnedDoc = PdfDocument.Open(tplSpawned))
            {
                Assert.Equal(3, spawnedDoc.NumberOfPages);
                Assert.Contains("Fatura Modelo", spawnedDoc.GetPage(3).Text);
            }
            Assert.Single(PdfPageTemplates.ListTemplates(tplSpawned));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task JobOptionsJdfTrapPresetsAndLinesToCurvesOperateEndToEnd()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-p3prepress-unit-");
        try
        {
            var srcPdf = Path.Combine(dir.FullName, "poly.pdf");
            var jobOut = Path.Combine(dir.FullName, "jobopt.pdf");
            var trappedPdf = Path.Combine(dir.FullName, "trapped.pdf");
            var curvesPdf = Path.Combine(dir.FullName, "curves.pdf");
            var unpackedCurves = Path.Combine(dir.FullName, "curves-unpacked.pdf");
            File.WriteAllBytes(srcPdf, BuildPolylineAndTextPdf());

            var jobPath = Path.Combine(dir.FullName, "custom.joboptions");
            DistillerJobOptions.SaveFile(jobPath, DistillerJobOptions.BuiltInPresets[2]);
            var parsedPreset = DistillerJobOptions.LoadFile(jobPath);
            Assert.True(parsedPreset.OptimizeForFastWebView);
            await DistillerJobOptions.ApplyToCopyAsync(srcPdf, jobOut, parsedPreset);
            Assert.True(File.Exists(jobOut));

            var jdf = JdfJobReader.ParseXml("""
                <?xml version="1.0" encoding="utf-8"?>
                <JDF ID="J1" JobID="OP-2026-88" DescriptiveName="Catalogo Offset 300dpi" Status="Waiting" Types="LayoutPreparation Imposition DigitalPrinting" xmlns="http://www.CIP4.org/JDFSchema_1_1">
                  <ResourcePool>
                    <RunList><LayoutElement><FileSpec URL="file:///C:/jobs/poly.pdf"/></LayoutElement></RunList>
                    <LayoutPreparationParams Sides="TwoSidedFlipY"/>
                    <Media Dimension="595 842"/>
                  </ResourcePool>
                  <ResourceLinkPool>
                    <ComponentLink Amount="250"/>
                  </ResourceLinkPool>
                </JDF>
                """);
            Assert.Equal("OP-2026-88", jdf.JobId);
            Assert.Equal(250, jdf.Copies);
            Assert.Equal("TwoSidedFlipY", jdf.Sides);
            Assert.Equal("595 842", jdf.MediaDimension);
            Assert.Contains("file:///C:/jobs/poly.pdf", jdf.RunListFiles);

            var trapStore = new TrapPresetStore(Path.Combine(dir.FullName, "traps.json"));
            var customTrap = new TrapPreset("trap-custom", "Embalagem Fina", DefaultTrapWidthPt: 0.35, BlackTrapWidthPt: 0.65);
            trapStore.Save(customTrap);
            TrapPresetStore.ApplyPresetMetadataToCopy(srcPdf, trappedPdf, customTrap);
            var readTrap = TrapPresetStore.TryReadEmbeddedPreset(trappedPdf);
            Assert.NotNull(readTrap);
            Assert.Equal(0.35, readTrap!.DefaultTrapWidthPt);

            var curveRes = await LinesToCurvesOptimizer.ConvertAsync(srcPdf, curvesPdf);
            Assert.Equal(1, curveRes.PagesProcessed);
            Assert.Equal(1, curveRes.PolylinesConverted);
            Assert.Equal(4, curveRes.LineSegmentsReplaced);

            var qpdf = new QpdfTool();
            Assert.True(qpdf.Run(["--check", curvesPdf], CancellationToken.None).Success);
            Assert.True(qpdf.Run([curvesPdf, "--stream-data=uncompress", "--object-streams=disable", unpackedCurves], CancellationToken.None).Success);
            var unpackedText = Encoding.Latin1.GetString(File.ReadAllBytes(unpackedCurves));
            Assert.Contains(" c\n", unpackedText.Replace(" c ", " c\n", StringComparison.Ordinal));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
