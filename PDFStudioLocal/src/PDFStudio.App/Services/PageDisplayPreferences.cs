using System.Text.Json;
using PDFStudio.Core.Split;
using PDFStudio.UI.Viewing;

namespace PDFStudio.App.Services;

internal enum OpeningLayout { OneColumn, SinglePage, TwoPageLeft, TwoPageRight, TwoColumnLeft, TwoColumnRight }

internal sealed record OpeningZoom(PdfZoomMode Mode, double Percent = 100)
{
    internal bool IsValid => Enum.IsDefined(Mode) && double.IsFinite(Percent) && Percent is >= 7.5 and <= 3200;
}

internal sealed record PageDisplayPreferences(OpeningLayout Layout, OpeningZoom Zoom, bool OverrideDocument)
{
    internal static PageDisplayPreferences Read(DocumentHistory.State? state)
    {
        var layout = OpeningLayout.OneColumn;
        if (state?.PageLayout is { ValueKind: JsonValueKind.String } value && TryLayout(value.GetString(), out var saved))
            layout = saved;
        var zoom = new OpeningZoom(PdfZoomMode.FitPage);
        if (state?.PageZoom is { } entry)
        {
            if (entry.ValueKind == JsonValueKind.Number && entry.TryGetDouble(out double percent))
            {
                var custom = new OpeningZoom(PdfZoomMode.Free, percent);
                if (custom.IsValid) zoom = custom;
            }
            else if (entry.ValueKind == JsonValueKind.String && Enum.TryParse<PdfZoomMode>(entry.GetString(), out var mode) &&
                Enum.IsDefined(mode) && mode != PdfZoomMode.Free && mode.ToString() == entry.GetString()) zoom = new(mode);
        }
        return new(layout, zoom, state?.OverridePageDisplay?.ValueKind == JsonValueKind.True);
    }

    private static bool TryLayout(string? name, out OpeningLayout layout) =>
        Enum.TryParse(name, out layout) && Enum.IsDefined(layout) && name == layout.ToString();

    internal void Apply(PdfViewerViewModel viewer, PdfOutlineReader.OpeningView? document)
    {
        var layout = !OverrideDocument && TryLayout(document?.Layout, out var requested) ? requested : Layout;
        viewer.DisplayMode = layout switch
        {
            OpeningLayout.SinglePage => PdfPageDisplay.Single,
            OpeningLayout.TwoPageLeft or OpeningLayout.TwoPageRight => PdfPageDisplay.Facing,
            OpeningLayout.TwoColumnLeft or OpeningLayout.TwoColumnRight => PdfPageDisplay.FacingContinuous,
            _ => PdfPageDisplay.Continuous
        };
        viewer.ShowCoverPage = layout is OpeningLayout.TwoPageRight or OpeningLayout.TwoColumnRight;
        switch (Zoom.Mode)
        {
            case PdfZoomMode.FitWidth: viewer.FitWidth(); break;
            case PdfZoomMode.FitHeight: viewer.FitHeight(); break;
            case PdfZoomMode.Free: viewer.SetZoom(Zoom.Percent / 100 * PdfViewerViewModel.ActualSizeScale, rebuildNow: true); break;
            default: viewer.FitPage(); break;
        }
        if (document?.PageIndex is int page) viewer.FollowBookmarkPage(page, document.DestinationView, keepZoom: OverrideDocument);
    }
}
