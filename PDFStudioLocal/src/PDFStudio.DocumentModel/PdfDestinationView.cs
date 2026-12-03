using System.Globalization;

namespace PDFStudio.DocumentModel;

/// <summary>Enquadramento da página em um destino explícito do PDF, após a referência à página.</summary>
public sealed record PdfDestinationView(string Kind, double?[] Coordinates, string PdfSyntax)
{
    public static PdfDestinationView? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (text.Contains('%'))
            text = string.Join(' ', text.ReplaceLineEndings("\n").Split('\n').Select(line => line.Split('%', 2)[0]));
        var tokens = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int count = tokens.FirstOrDefault() switch
        {
            "/Fit" or "/FitB" => 0, "/FitH" or "/FitBH" or "/FitV" or "/FitBV" => 1,
            "/XYZ" => 3, "/FitR" => 4, _ => -1,
        };
        if (count < 0 || count + 1 != tokens.Length) return null;
        var coordinates = new double?[count];
        for (int i = 0; i < count; i++)
        {
            string token = tokens[i + 1];
            if (token == "null" && tokens[0] != "/FitR") continue;
            if (!double.TryParse(token, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out double number) || !double.IsFinite(number)) return null;
            coordinates[i] = number;
        }
        return new(tokens[0], coordinates, string.Join(' ', tokens));
    }
}
