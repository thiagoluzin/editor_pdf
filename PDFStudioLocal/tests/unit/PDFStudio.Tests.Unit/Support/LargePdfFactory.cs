using System.Globalization;
using System.Text;

namespace PDFStudio.Tests.Unit.Support;

/// <summary>
/// Gera PDFs de muitas paginas sob demanda, em <c>artifacts/</c> (fora do git).
/// </summary>
/// <remarks>
/// O corpus versionado tem 4 PDFs pequenos. Os criterios da S04 (200+ paginas)
/// e da S05 (500 paginas) precisam de volume — colocar 500 paginas no repositorio
/// seria 1 MB de ruido em cada clone, entao geramos em tempo de teste.
///
/// Os arquivos ficam em artifacts/ e sao reaproveitados entre execucoes (a nao
/// ser que o conteudo pedido mude).
/// </remarks>
internal static class LargePdfFactory
{
    private static readonly string ArtifactRoot = Path.Combine(FindRepoRoot(), "artifacts", "corpus");

    /// <summary>
    /// Cria (ou reaproveita) um PDF de <paramref name="pageCount"/> paginas A4,
    /// cada uma com moldura e texto — conteudo suficiente para o render nao ser
    /// trivial e para o teste de "pixels nao brancos" ter o que medir.
    /// </summary>
    public static string Create(int pageCount, int rotate = 0)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pageCount, 1);

        Directory.CreateDirectory(ArtifactRoot);
        var path = Path.Combine(ArtifactRoot, $"gerado-{pageCount}paginas-rot{rotate}.pdf");

        if (File.Exists(path))
        {
            return path;
        }

        // Escreve em temporario e renomeia: dois processos de teste rodando
        // juntos nunca veem um arquivo pela metade.
        var temporary = path + ".tmp";
        File.WriteAllBytes(temporary, Build(pageCount, rotate));
        try
        {
            File.Move(temporary, path, overwrite: true);
        }
        catch (IOException)
        {
            // Outro processo ganhou a corrida: o arquivo final ja serve.
        }

        return path;
    }

    private static byte[] Build(int pageCount, int rotate)
    {
        const double widthPt = 595.276;
        const double heightPt = 841.89;

        var inv = CultureInfo.InvariantCulture;
        var width = widthPt.ToString(inv);
        var height = heightPt.ToString(inv);

        // Layout dos objetos:
        //   1            catalog
        //   2            pages
        //   3 .. 2+N     paginas
        //   3+N .. 2+2N  content streams
        //   3+2N         fonte
        var objects = new List<string>(3 + (2 * pageCount) + 1)
        {
            "<</Type/Catalog/Pages 2 0 R>>",
        };

        var kids = string.Join(' ', Enumerable.Range(0, pageCount).Select(i => $"{3 + i} 0 R"));
        objects.Add($"<</Type/Pages/Kids[{kids}]/Count {pageCount}>>");

        var fontObject = 3 + (2 * pageCount);
        var rotateEntry = rotate != 0 ? $"/Rotate {rotate}" : string.Empty;

        for (var i = 0; i < pageCount; i++)
        {
            var contentObject = 3 + pageCount + i;
            objects.Add(
                "<</Type/Page/Parent 2 0 R/MediaBox[0 0 " + width + " " + height + "]" +
                rotateEntry +
                $"/Resources<</Font<</F1 {fontObject} 0 R>>>>/Contents {contentObject} 0 R>>");
        }

        for (var i = 0; i < pageCount; i++)
        {
            var content = string.Join('\n',
                "0.75 0.85 0.95 rg 60 60 475 722 re f",
                "0.20 0.35 0.60 RG 3 w 60 60 475 722 re S",
                "0.10 0.10 0.10 rg 80 740 200 40 re f",
                $"BT /F1 24 Tf 90 700 Td (Pagina {i + 1}) Tj ET",
                $"BT /F1 14 Tf 90 660 Td (Documento gerado de {pageCount} paginas.) Tj ET",
                $"BT /F1 11 Tf 90 120 Td (Linha de corpo {i + 1}: abcdefghijklmnopqrstuvwxyz 0123456789.) Tj ET",
                "BT /F1 11 Tf 90 104 Td (Gerado por LargePdfFactory em artifacts/corpus.) Tj ET");

            var bytes = Encoding.ASCII.GetByteCount(content);
            objects.Add($"<</Length {bytes}>>\nstream\n{content}\nendstream");
        }

        objects.Add("<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>");

        var builder = new StringBuilder();
        builder.Append("%PDF-1.4\n");

        var offsets = new List<int>(objects.Count);
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(builder.Length);
            builder.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        var xrefOffset = builder.Length;
        builder.Append($"xref\n0 {objects.Count + 1}\n");
        builder.Append("0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            builder.Append($"{offset:D10} 00000 n \n");
        }

        builder.Append(
            $"trailer\n<</Size {objects.Count + 1}/Root 1 0 R>>\nstartxref\n{xrefOffset}\n%%EOF\n");

        return Encoding.ASCII.GetBytes(builder.ToString());
    }

    public static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "PDFStudioLocal.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            "Nao foi possivel localizar a raiz do repositorio (PDFStudioLocal.slnx).");
    }
}
