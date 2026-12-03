using PDFStudio.Rendering;

namespace PDFStudio.App.Services;

public enum PrintPageScope
{
    All,
    CurrentPage,
    CustomRange
}

public sealed record PrintRequest(
    string DocumentTitle,
    PrintPageScope Scope = PrintPageScope.All,
    int CurrentPageOneBased = 1,
    string? CustomRange = null,
    double Dpi = 150.0,
    PagePrintArea? Area = null,
    bool? PickTrayBySize = null,
    bool? ActualSize = null);

public sealed record PagePrintArea(System.Windows.Rect DisplayFraction, int ViewRotation);

public interface IPdfPrintService
{
    bool Print(IPdfDocument document, PrintRequest request);
}
