using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using PDFStudio.Core.Signatures;

internal static class WindowsIdentityProof
{
    internal static void Verify(string source, string folder)
    {
        var name = "Identidade de ensaio " + Guid.NewGuid().ToString("N");
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var pfx = Path.Combine(folder, name + ".pfx");
        var cer = Path.Combine(folder, name + ".cer");
        var signed = Path.Combine(folder, "assinatura-do-windows.pdf");
        try
        {
            PdfDigitalSigner.CreateSelfSignedPfx(name, password, pfx);
            PdfDigitalSigner.ExportPublicCertificate(pfx, password, cer);
            using var publicCert = X509CertificateLoader.LoadCertificateFromFile(cer);
            if (publicCert.HasPrivateKey) throw new InvalidDataException("A cópia pública contém uma chave privada.");
            using var privateCert = X509CertificateLoader.LoadPkcs12FromFile(pfx, password, X509KeyStorageFlags.UserKeySet);
            using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadWrite);
            store.Add(privateCert);
            try
            {
                if (!PdfDigitalSigner.ListWindowsStoreCertificates().Any(c => c.Thumbprint == publicCert.Thumbprint))
                    throw new InvalidDataException("A identidade não apareceu no repositório do Windows.");
                var all = store.Certificates;
                try
                {
                    var match = all.Cast<X509Certificate2>().Single(c => c.Thumbprint == publicCert.Thumbprint);
                    if (!PdfDigitalSigner.CanSignWith(match, DateTime.Now)) throw new InvalidDataException("A identidade não está disponível para assinar.");
                    PdfDigitalSigner.SignPdf(source, signed, match);
                }
                finally { foreach (var certificate in all) certificate.Dispose(); }
                var report = PdfDigitalSigner.VerifyPdfSignatures(signed).Single();
                if (!report.IsValid || !report.CoversCurrentRevision || report.SerialNumber != publicCert.SerialNumber)
                    throw new InvalidDataException(report.StatusSummary);
            }
            finally { store.Remove(privateCert); }
        }
        finally { File.Delete(pfx); File.Delete(cer); }
    }
}
