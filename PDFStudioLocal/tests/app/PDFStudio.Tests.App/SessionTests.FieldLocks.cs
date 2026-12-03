using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.App;
using PDFStudio.Core.Forms;
using PDFStudio.Core.Signatures;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Support;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    private static byte[] SignatureLockForm(string rule, string version = "1.7")
    {
        static byte[] B(string value) => Encoding.ASCII.GetBytes(value);
        return SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R 6 0 R 10 0 R] >> >>")),
            (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 300 220] /Resources << >> >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /Annots [5 0 R 8 0 R 10 0 R] >>")),
            (4,B("<< /Type /Page /Parent 2 0 R /Annots [9 0 R] >>")),
            (5,B("<< /Subtype /Widget /FT /Sig /T (Conferente) /Rect [10 20 220 65] /P 3 0 R /Lock 11 0 R >>")),
            (6,B("<< /T (Cliente) /Kids [7 0 R 12 0 R] /Ff 2 >>")),
            (7,B("<< /Parent 6 0 R /FT /Tx /T (Nome) /Kids [8 0 R 9 0 R] /V (Antes) >>")),
            (8,B("<< /Subtype /Widget /Parent 7 0 R /Rect [10 80 220 105] /P 3 0 R >>")),
            (9,B("<< /Subtype /Widget /Parent 7 0 R /Rect [10 40 220 65] /P 4 0 R >>")),
            (10,B("<< /Subtype /Widget /FT /Tx /T (Nota) /V (Pendente) /Rect [10 140 220 180] /P 3 0 R >>")),
            (11,B("<< /Type /SigFieldLock " + rule + " >>")),
            (12,B("<< /Parent 6 0 R /FT /Tx /T (Oculto) /V (Interno) >>"))], version);
    }

    [Theory]
    [InlineData("All", "", true, true, true)]
    [InlineData("Include", "Cliente", true, true, false)]
    [InlineData("Exclude", "Cliente", false, false, true)]
    [InlineData("Exclude", "Cliente.Nome", false, true, true)]
    [InlineData("Include", "Cliente.Nome", true, false, false)]
    public Task SigningLocksTheChosenFieldHierarchyAndPreservesUnlistedPermissions(string action, string selected, bool groupLocked, bool hiddenLocked, bool noteLocked) => Sta(async () =>
    {
        using var f = new Fixture();
        string list = action == "All" ? "" : $" /Fields [({selected})]";
        var original = SignatureLockForm("/Action /" + action + list);
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var vm = f.Vm;
        vm.SelectedFormField = vm.FormFields.Single(x => x.Name == "Conferente");
        Assert.True(vm.FormFields.First(x => x.Name == "Cliente.Nome").CanFill);
        using var key = ECDsa.Create();
        var request = new CertificateRequest("CN=Conferente local", key, HashAlgorithmName.SHA256);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
        await vm.SignWithCertificateAsync(cert);
        var proof = Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(f.Source));
        Assert.True(proof.IsValid && proof.CoversCurrentRevision, proof.StatusSummary);
        var signed = File.ReadAllBytes(f.Source);
        Assert.True(signed.AsSpan().StartsWith(original));
        using var pdf = PdfDocument.Open(signed);
        DictionaryToken Obj(int number) => Assert.IsType<DictionaryToken>(pdf.Structure.GetObject(new(number, 0))!.Data);
        var reference = Assert.IsType<IndirectReferenceToken>(Obj(5).Data["V"]).Data;
        var signature = Assert.IsType<DictionaryToken>(pdf.Structure.GetObject(reference)!.Data);
        var transform = Assert.IsType<DictionaryToken>(Assert.Single(Assert.IsType<ArrayToken>(signature.Data["Reference"]).Data));
        Assert.Equal("FieldMDP", Assert.IsType<NameToken>(transform.Data["TransformMethod"]).Data);
        Assert.Equal(1, Assert.IsType<IndirectReferenceToken>(transform.Data["Data"]).Data.ObjectNumber);
        var parameters = Assert.IsType<DictionaryToken>(transform.Data["TransformParams"]);
        Assert.Equal(action, Assert.IsType<NameToken>(parameters.Data["Action"]).Data);
        if (action != "All") Assert.Single(Assert.IsType<ArrayToken>(parameters.Data["Fields"]).Data);
        foreach (var number in new[] { 7, 8, 9, 12 })
        {
            int flags = Obj(number).Data.TryGetValue("Ff", out var value) ? Assert.IsType<NumericToken>(value).Int : 2;
            bool locked = number == 12 ? hiddenLocked : groupLocked;
            Assert.Equal(locked ? 3 : 2, flags);
        }
        Assert.True(vm.FormFields.Single(x => x.Name == "Conferente").IsSigned);
        foreach (var field in vm.FormFields.Where(x => x.Name == "Cliente.Nome")) Assert.Equal(groupLocked, field.IsReadOnly);
        var name = vm.FormFields.First(x => x.Name == "Cliente.Nome");
        var note = vm.FormFields.Single(x => x.Name == "Nota");
        Assert.False(vm.Viewer!.FlattenFormFields([groupLocked ? name : note]));
        Assert.Equal(!groupLocked, vm.Viewer!.UpdateFormField(name, "Depois", false));
        Assert.Equal(!noteLocked, vm.Viewer.UpdateFormField(note, "Revisto", false));
        Assert.Equal(groupLocked ? "Antes" : "Depois", name.Value);
        Assert.Equal(noteLocked ? "Pendente" : "Revisto", note.Value);
        if (!groupLocked || !noteLocked)
        {
            f.Dialogs.Answer = MessageBoxResult.Yes;
            await vm.SaveCommand.ExecuteAsync(null);
            Assert.False(vm.HasUnsavedEdits, vm.StatusText);
            Assert.True(File.ReadAllBytes(f.Source).AsSpan().StartsWith(signed));
            var earlier = Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(f.Source));
            Assert.True(earlier.IsValid);
            Assert.False(earlier.CoversCurrentRevision);
            var reopened = AcroFormEngine.ReadFields(f.Source);
            Assert.All(reopened.Where(f => f.Name == "Cliente.Nome"), field =>
            {
                Assert.Equal(groupLocked, field.IsReadOnly);
                Assert.Equal(groupLocked ? "Antes" : "Depois", field.Value);
            });
            Assert.Equal(noteLocked ? "Pendente" : "Revisto", reopened.Single(f => f.Name == "Nota").Value);
        }
    });

    [Theory]
    [InlineData("/Action /Include")]
    [InlineData("/Action /All /P 1")]
    public void SigningKeepsTheOriginalWhenAFieldRequiresAnUnsupportedLock(string policy)
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".pdf");
        var original = SignatureLockForm(policy);
        try
        {
            File.WriteAllBytes(path, original);
            var field = AcroFormEngine.ReadFields(path).Single(f => f.Name == "Conferente");
            Assert.True(field.UnsupportedSignatureLock);
            Assert.False(field.CanConfigureSignatureLock);
            using var key = ECDsa.Create();
            var request = new CertificateRequest("CN=Ensaio local", key, HashAlgorithmName.SHA256);
            using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
            Assert.Throws<NotSupportedException>(() => PdfDigitalSigner.SignField(path, path, cert, field.Name, field.PageIndex));
            Assert.Equal(original, File.ReadAllBytes(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public Task PreparingASignatureFieldSavesItsLockRuleWithoutSigningOrChangingTheAnswers() => Sta(async () =>
    {
        using var f = new Fixture();
        var original = SignatureLockForm("/Action /All", "1.4");
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var vm = f.Vm;
        vm.NewFormFieldName = "Segunda assinatura";
        vm.AddSignatureFormFieldCommand.Execute(null);
        var signature = vm.SelectedFormField!;
        Assert.True(signature.CanConfigureSignatureLock);
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(vm, services) { Left = -16000, ShowInTaskbar = false };
        try
        {
            main.Show();
            vm.OpenInspectorTabCommand.Execute("Formularios");
            main.UpdateLayout();
            Assert.True(main.SignatureLockOptions.IsVisible);
            var opened = main.Dispatcher.InvokeAsync(() => main.SignatureLockOptions.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            await WaitFor(() => main.OwnedWindows.OfType<SignatureFieldLockWindow>().Any(w => w.IsVisible));
            var dialog = Assert.Single(main.OwnedWindows.OfType<SignatureFieldLockWindow>());
            try
            {
                dialog.Mode.SelectedIndex = 3;
                dialog.FieldNames.SelectedItems.Add("Cliente");
                dialog.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
            await opened;
            Assert.Equal(FieldLockAction.Exclude, signature.SignatureLock!.Action);
            await vm.UndoCommand.ExecuteAsync(null);
            Assert.Null(signature.SignatureLock);
            await vm.RedoCommand.ExecuteAsync(null);
            var first = vm.FormFields.Single(x => x.Name == "Conferente");
            Assert.True(vm.Viewer!.SetSignatureFieldLock(first, null));
            Assert.Equal(original, File.ReadAllBytes(f.Source));
            await vm.SaveCommand.ExecuteAsync(null);
            Assert.False(vm.HasUnsavedEdits, vm.StatusText);
            using (var pdf = PdfDocument.Open(File.ReadAllBytes(f.Source)))
            {
                var catalog = Assert.IsType<DictionaryToken>(pdf.Structure.GetObject(new(1, 0))!.Data);
                Assert.Equal("1.5", Assert.IsType<NameToken>(catalog.Data["Version"]).Data);
            }
            var fields = AcroFormEngine.ReadFields(f.Source);
            var saved = fields.Single(x => x.Name == signature.Name);
            Assert.False(saved.IsSigned);
            Assert.Equal(FieldLockAction.Exclude, saved.SignatureLock!.Action);
            Assert.Equal("Cliente", Assert.Single(saved.SignatureLock.Names));
            Assert.Null(fields.Single(x => x.Name == "Conferente").SignatureLock);
            Assert.All(fields.Where(x => x.Name == "Cliente.Nome"), field => { Assert.True(field.CanFill); Assert.Equal("Antes", field.Value); });
            Assert.Empty(PdfDigitalSigner.VerifyPdfSignatures(f.Source));
            var selected = vm.FormFields.Single(f => f.Name == signature.Name);
            vm.SelectedFormField = selected;
            Assert.True(vm.Viewer!.SetSignatureFieldLock(selected, new(FieldLockAction.Include, ["Cliente.Nome"])));
            using var key = ECDsa.Create();
            var request = new CertificateRequest("CN=Segunda assinatura", key, HashAlgorithmName.SHA256);
            using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
            await vm.SignWithCertificateAsync(cert);
            var signed = Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(f.Source));
            Assert.True(signed.IsValid && signed.CoversCurrentRevision, vm.StatusText);
            Assert.True(vm.FormFields.Single(f => f.Name == selected.Name).IsSigned);
            vm.SelectedFormField = vm.FormFields.Single(f => f.Name == selected.Name);
            vm.OpenInspectorTabCommand.Execute("Formularios");
            main.UpdateLayout();
            Assert.True(main.SignedFieldSummary.IsVisible);
            Assert.Contains("Cliente.Nome", main.SignedFieldSummary.Text);
            var signedBytes = File.ReadAllBytes(f.Source);
            await vm.SignWithCertificateAsync(cert);
            Assert.Contains("já foi assinado", vm.SignatureStatusText);
            Assert.Equal(signedBytes, File.ReadAllBytes(f.Source));
            Assert.True(vm.FormFields.Single(f => f.Name == "Nota").CanFill);
            Assert.All(vm.FormFields.Where(f => f.Name == "Cliente.Nome"), f => Assert.True(f.IsSignatureLocked));
        }
        finally { main.Close(); }
    });
}
