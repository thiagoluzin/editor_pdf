using System.Runtime.CompilerServices;

namespace PDFStudio.Tests.App;

internal static class PublicationTestIsolation
{
    [ModuleInitializer]
    internal static void Initialize() => Environment.SetEnvironmentVariable("PDFSTUDIO_PUBLICATION_JOURNAL_ROOT",
        Path.Combine(Path.GetTempPath(), "PDFStudioLocal-tests", "publication-" + Guid.NewGuid().ToString("N")));
}
