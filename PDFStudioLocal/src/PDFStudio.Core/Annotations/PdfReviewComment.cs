using System.Text.Json.Nodes;
using System.Globalization;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Annotations;

public sealed record PdfReviewComment(int Page, string Type, string Author, string Text, string Color, string Status, bool Marked)
{
    public string Modified { get; init; } = "";
    public static Func<string, string, string, bool> Search(string query)
    {
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        bool Contains(string value, string term) => compare.IndexOf(value, term, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
        return (text, author, type) => terms.All(term => Contains(text, term) || Contains(author, term) || Contains(type, term));
    }

    public static async Task<IReadOnlyList<PdfReviewComment>> ReadAsync(string path, CancellationToken token)
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-comentarios-");
        try
        {
            await PdfCraftCommands.StageAsync(path, folder, "revisao.pdf", token).ConfigureAwait(false);
            var result = await PdfCraftCommands.RunAsync(folder, [
                new JsonObject { ["tool"] = "doc_open", ["args"] = new JsonObject { ["path"] = "revisao.pdf" } },
                new JsonObject { ["tool"] = "comment_list", ["args"] = new JsonObject { ["doc"] = 1 } }
            ], token).ConfigureAwait(false);
            return Parse(result[1]!["result"]![0]!["comments"]!.AsArray());
        }
        finally { folder.Delete(true); }
    }

    internal static IReadOnlyList<PdfReviewComment> Parse(JsonArray comments)
    {
        var rows = new List<PdfReviewComment>();
        void Add(JsonNode item, int? parentPage)
        {
            var type = (string?)item["type"] ?? "";
            var page = parentPage ?? (int)item["page"]!;
            rows.Add(new(page, parentPage.HasValue ? "Resposta" : PdfAnnotationItem.DescribeType(type),
                (string?)item["author"] ?? "", (string?)item["contents"] ?? "", (string?)item["color"] ?? "",
                ((string?)item["status"]) switch
                {
                    "Accepted" => "Aceito", "Rejected" => "Rejeitado", "Cancelled" => "Cancelado",
                    "Completed" => "Concluído", null or "" or "None" => "Sem estado", string other => other,
                }, (bool?)item["marked"] == true) { Modified = (string?)item["modified"] ?? "" });
            if (item["replies"] is JsonArray replies)
                foreach (var child in replies.OfType<JsonObject>()) Add(child, page);
        }
        foreach (var item in comments.OfType<JsonObject>()) Add(item, null);
        return rows;
    }
}
