using PDFStudio.Core.Pdf;

namespace PDFStudio.Tests.Unit.Core;

public sealed class AttachmentTrustPolicyTests
{
    [Theory]
    [InlineData("instalador.exe", ".exe")]
    [InlineData("SCRIPT.PS1", ".ps1")]
    [InlineData("lote.bat", ".bat")]
    [InlineData("atalho.lnk", ".lnk")]
    [InlineData("macro.vbs", ".vbs")]
    [InlineData("pagina.hta", ".hta")]
    [InlineData("pacote.msi", ".msi")]
    [InlineData("applet.jar", ".jar")]
    [InlineData("fatura.exe .", ".exe")]
    [InlineData("relatorio.pdf.exe", ".exe")]
    [InlineData(@"pasta\sub\comando.cmd", ".cmd")]
    public void BlocksRiskyWindowsAttachmentExtensions(string fileName, string expectedExt)
    {
        var decision = AttachmentTrustPolicy.Evaluate(fileName);

        Assert.True(decision.IsBlocked);
        Assert.Equal(expectedExt, decision.NormalizedExtension);
        Assert.Contains(expectedExt, decision.Reason);
        Assert.False(AttachmentTrustPolicy.IsPreviewablePdf(fileName));
    }

    [Theory]
    [InlineData("anexo.pdf", ".pdf", true)]
    [InlineData("MANUAL.PDF", ".pdf", true)]
    [InlineData("notas.txt", ".txt", false)]
    [InlineData("imagem.png", ".png", false)]
    [InlineData("planilha.xlsx", ".xlsx", false)]
    public void AllowsSafeAttachmentExtensionsAndOnlyPreviewsPdf(string fileName, string expectedExt, bool previewable)
    {
        var decision = AttachmentTrustPolicy.Evaluate(fileName);

        Assert.False(decision.IsBlocked);
        Assert.Equal(expectedExt, decision.NormalizedExtension);
        Assert.Equal(previewable, AttachmentTrustPolicy.IsPreviewablePdf(fileName));
    }

    [Fact]
    public void PolicyCanBeDisabledOrRejectNullByteNamesEvenWhenDisabled()
    {
        var permissive = AttachmentTrustPolicy.Evaluate("instalador.exe", enforcePolicy: false);
        Assert.False(permissive.IsBlocked);

        var nullByte = AttachmentTrustPolicy.Evaluate("anexo\0.pdf", enforcePolicy: false);
        Assert.True(nullByte.IsBlocked);
    }
}
