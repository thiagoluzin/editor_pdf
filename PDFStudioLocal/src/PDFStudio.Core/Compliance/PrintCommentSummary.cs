using System.Globalization;
using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text;
using System.Text.Json.Nodes;
using PDFStudio.Core.Annotations;
using PDFStudio.Core.Editing;

namespace PDFStudio.Core.Compliance;

public static class PrintCommentSummary
{
    public const string Mode = "document-and-summary";

    internal static async Task<string> PrepareAsync(DirectoryInfo folder, string source, PrintLayoutOptions options, CancellationToken token)
    {
        var report = await PdfCraftCommands.RunAsync(folder, [
            new JsonObject { ["tool"] = "doc_open", ["args"] = new JsonObject { ["path"] = source } },
            new JsonObject { ["tool"] = "doc_info", ["args"] = new JsonObject { ["doc"] = 1 } },
            new JsonObject { ["tool"] = "comment_list", ["args"] = new JsonObject { ["doc"] = 1 } }
        ], token).ConfigureAwait(false);
        var pages = report[1]!["result"]![0]!["pages"]!.AsArray();
        var labels = pages.Select(p => (string?)p!["label"] ?? ((int)p["page"]!).ToString(CultureInfo.InvariantCulture)).ToArray();
        var selection = SelectPages(labels, options, token);
        var comments = PdfReviewComment.Parse(report[2]!["result"]![0]!["comments"]!.AsArray()).ToLookup(c => c.Page);

        await WriteReportAsync(folder, labels, selection, comments, options.SummaryTitle, token).ConfigureAwait(false);
        string Local(string name) => Path.Combine(folder.FullName, name);

        // Compose the logical pages first, so the summary participates in booklet, N-up and duplex imposition.
        string arguments = Local("montagem.args");
        await File.WriteAllLinesAsync(arguments, ["--warning-exit-0", Local(source), "--pages", ".",
            string.Join(",", selection), Local("resumo.pdf"), "1-z", "--", Local("revisao.pdf")], token).ConfigureAwait(false);
        var merge = await Task.Run(() => new QpdfTool().Run(["@" + arguments], token), token).ConfigureAwait(false);
        if (!merge.Success) throw new InvalidDataException(merge.StandardError);
        return "revisao.pdf";
    }

    private static async Task WriteReportAsync(DirectoryInfo folder, string[] labels, List<int> selection,
        ILookup<int, PdfReviewComment> comments, string? title, CancellationToken token)
    {
        static string Escape(string value) => HtmlEncoder.Default.Encode(value);
        var html = new StringBuilder("""
            <!doctype html><html lang="pt-BR"><head><meta charset="utf-8"><style>
            @page { size: A4; margin: 20mm; } body { font: 11pt Arial, sans-serif; color: #202830; }
            h1 { font-size: 19pt; } h2 { font-size: 14pt; color: #253e55; border-bottom: 1pt solid #b3c0cc; }
            h2, h3 { page-break-after: avoid; } h3 { font-size: 10pt; margin-bottom: 2pt; }
            p { margin: 2pt 0 8pt; } .reply { margin-left: 16pt; }
            </style></head><body><h1>Resumo dos comentários</h1>
            """);
        if (!string.IsNullOrWhiteSpace(title)) html.Append("<p>").Append(Escape(title)).Append("</p>");
        bool hasComments = false;
        foreach (int page in selection.Distinct())
        {
            token.ThrowIfCancellationRequested();
            if (!comments.Contains(page)) continue;
            hasComments = true;
            html.Append("<h2>Página ").Append(Escape(labels[page - 1]));
            if (labels[page - 1] != page.ToString(CultureInfo.InvariantCulture)) html.Append(" (folha ").Append(page).Append(')');
            html.Append("</h2>");
            foreach (var comment in comments[page])
            {
                token.ThrowIfCancellationRequested();
                html.Append(comment.Type == "Resposta" ? "<div class=\"reply\">" : "<div>");
                html.Append("<h3>").Append(Escape(comment.Type));
                if (comment.Author.Length > 0) html.Append(" — ").Append(Escape(comment.Author));
                if (comment.Modified.Length > 0) html.Append(" — ").Append(Escape(comment.Modified));
                if (comment.Status != "Sem estado") html.Append(" — ").Append(Escape(comment.Status));
                if (comment.Marked) html.Append(" — Conferido");
                html.Append("</h3><p>").Append(Escape(comment.Text).ReplaceLineEndings("<br>")).Append("</p></div>");
            }
        }
        if (!hasComments) html.Append("<p>Nenhum comentário nas páginas selecionadas.</p>");
        html.Append("</body></html>");
        string input = Path.Combine(folder.FullName, "resumo.html");
        await File.WriteAllTextAsync(input, html.ToString(), token).ConfigureAwait(false);
        var profile = new Uri(folder.CreateSubdirectory("perfil").FullName).AbsoluteUri;
        var info = new ProcessStartInfo(BundledComponent.PathFor("libreoffice/program/soffice.com")) { WorkingDirectory = folder.FullName };
        foreach (var arg in new[] { "-env:UserInstallation=" + profile, "--headless", "--norestore", "--nodefault",
                     "--convert-to", "pdf:writer_web_pdf_Export", "--outdir", folder.FullName, input }) info.ArgumentList.Add(arg);
        await BundledComponent.RunAsync(info, token).ConfigureAwait(false);
        if (!File.Exists(Path.Combine(folder.FullName, "resumo.pdf"))) throw new IOException("Falha ao compor as páginas do resumo de comentários.");
    }

    internal static List<int> SelectPages(string[] labels, PrintLayoutOptions options, CancellationToken token)
    {
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < labels.Length; i++) positions.TryAdd(labels[i], i + 1);
        bool Resolve(string term, out int number)
        {
            term = term.Trim();
            if (!options.PhysicalPageNumbers && positions.TryGetValue(term, out number)) return true;
            if (term.StartsWith('(') && term.EndsWith(')')) term = term[1..^1];
            return int.TryParse(term, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number >= 1 && number <= labels.Length;
        }
        var selected = new List<int>();
        if (string.IsNullOrWhiteSpace(options.Pages)) selected.AddRange(Enumerable.Range(1, labels.Length));
        else foreach (string term in options.Pages.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            token.ThrowIfCancellationRequested();
            if (Resolve(term, out int single)) { selected.Add(single); continue; }
            bool found = false;
            // A literal label such as A-1 takes precedence. A range can itself join two hyphenated labels.
            for (int i = 0; i < term.Length; i++)
            {
                if (term[i] != '-') continue;
                int start = 1, end = labels.Length;
                if (i > 0 && !Resolve(term[..i], out start)) continue;
                if (i + 1 < term.Length && !Resolve(term[(i + 1)..], out end)) continue;
                int step = start <= end ? 1 : -1;
                for (int page = start; ; page += step)
                {
                    selected.Add(page);
                    if (page == end) break;
                }
                found = true;
                break;
            }
            if (!found) throw new ArgumentException($"Página ou intervalo desconhecido: {term}.");
        }
        if (options.Subset == "even") selected.RemoveAll(p => p % 2 != 0);
        if (options.Subset == "odd") selected.RemoveAll(p => p % 2 == 0);
        if (selected.Count == 0) throw new ArgumentException("A seleção não contém páginas para imprimir.");
        if (options.Reverse) selected.Reverse();
        return selected;
    }
}
