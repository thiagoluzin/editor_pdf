using System.Text;
using PDFStudio.Analysis;
using PDFStudio.Compression;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Analysis;
using PDFStudio.Tests.Unit.Support;
using Xunit;

namespace PDFStudio.Tests.Unit.Compression;

/// <summary>
/// S24 — deduplicação real (confirmação por bytes e redirecionamento do
/// <c>Do</c>), em PDF com duas imagens iguais montado aqui.
/// </summary>
/// <remarks>
/// <b>Por que um montador local:</b> o <c>SyntheticPdf</c> só declara um
/// XObject (<c>/Im1 5 0 R</c>), e deduplicar exige <b>dois</b> — uma imagem é o
/// caso degenerado. Escrever isso no helper compartilhado mexeria em arquivo de
/// teste de outras sessões.
/// </remarks>
public sealed class S24DeduplicationTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("s24-dedup-").FullName;
    private readonly CompressionWriter _writer = new();

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // Temporario de teste: nao vale derrubar a suite por isso.
        }
    }

    [Fact]
    public void Confirma_a_duplicata_pelos_bytes_e_redireciona()
    {
        var pdf = CriarPdfComDuasImagensIguais();
        var saida = Path.Combine(_dir, "dedup.pdf");

        var resultado = _writer.Write(
            pdf, saida, Modelo(pdf).Pages, CompressionProfile.Balanced,
            compact: true, dedupe: true);

        Assert.Equal(1, resultado.DuplicatesRemoved);
        Assert.True(resultado.DuplicateBytesSaved > 0);
    }

    /// <summary>
    /// Duas imagens do mesmo tamanho mas com pixels diferentes <b>não</b> são
    /// duplicata. É o que a confirmação por bytes existe para pegar: só dimensão
    /// daria falso positivo e trocaria o conteúdo desenhado.
    /// </summary>
    [Fact]
    public void Mesmas_dimensoes_com_pixels_diferentes_nao_e_duplicata()
    {
        var pdf = CriarPdfComDuasImagensDistintas();
        var paginas = Modelo(pdf).Pages;

        // Guarda de vacuidade: se o PDF nao tiver duas imagens legiveis, o
        // teste passaria sem provar nada.
        Assert.Equal(2, paginas.Sum(p => p.ImageObjects.Count));

        var saida = Path.Combine(_dir, "distintas.pdf");
        var resultado = _writer.Write(
            pdf, saida, paginas, CompressionProfile.Balanced,
            compact: true, dedupe: true);

        Assert.DoesNotContain(
            resultado.Skipped, s => s.Motivo.Contains("pixels", StringComparison.Ordinal));
        Assert.Equal(0, resultado.DuplicatesRemoved);
        Assert.Equal(0, resultado.DuplicateBytesSaved);
    }

    [Fact]
    public void Deduplicar_deixa_o_arquivo_menor_do_que_nao_deduplicar()
    {
        var pdf = CriarPdfComDuasImagensIguais();
        var paginas = Modelo(pdf).Pages;
        var sem = Path.Combine(_dir, "sem-dedup.pdf");
        var com = Path.Combine(_dir, "com-dedup.pdf");

        var a = _writer.Write(
            pdf, sem, paginas, CompressionProfile.Balanced, compact: true, dedupe: false);
        var b = _writer.Write(
            pdf, com, paginas, CompressionProfile.Balanced, compact: true, dedupe: true);

        Assert.True(
            b.FileBytesAfter < a.FileBytesAfter,
            $"deduplicar nao reduziu: {a.FileBytesAfter} -> {b.FileBytesAfter} | " +
            $"dup={b.DuplicatesRemoved} pulados=[" +
            string.Join("; ", b.Skipped.Select(s => $"{s.Id}:{s.Motivo}")) + "]");
    }

    /// <summary>
    /// O redirecionamento tem de aparecer no content stream: a segunda imagem
    /// passa a desenhar o recurso da primeira. Sem isso o teste de tamanho
    /// passaria mesmo que a deduplicação não tivesse feito nada.
    /// </summary>
    [Fact]
    public void O_content_stream_passa_a_desenhar_o_recurso_que_ficou()
    {
        var pdf = CriarPdfComDuasImagensIguais();
        var saida = Path.Combine(_dir, "operador.pdf");

        _writer.Write(
            pdf, saida, Modelo(pdf).Pages, CompressionProfile.Balanced,
            compact: true, dedupe: true);

        // O content stream decodificado sai em bytes: o PDF e Latin1, entao
        // comparar com texto exige converter — e nao converter com UTF-8.
        var conteudo = Encoding.Latin1.GetString(
            AnalysisTestSupport.DecodePageContentStreamFromPath(saida, 0));

        // A barra e parte do operador: 'Im1 Do' sem ela e invalido.
        Assert.DoesNotContain("/Im2 Do", conteudo);
        Assert.Equal(2, conteudo.Split("/Im1 Do").Length - 1);
    }

    // ------------------------------------------------------------------ apoio

    private static PdfDocumentModel Modelo(string pdfPath) =>
        new PdfAnalyzer().Analyze(pdfPath);

    /// <summary>
    /// Duas imagens com os <b>mesmos</b> pixels: o mesmo JPEG nos dois XObjects.
    /// </summary>
    private string CriarPdfComDuasImagensIguais()
    {
        var jpeg = SyntheticPdf.MakeJpeg(400, 300);
        return Escrever(jpeg, jpeg, "iguais");
    }

    /// <summary>
    /// Duas imagens do mesmo tamanho com pixels <b>diferentes</b>.
    /// </summary>
    private string CriarPdfComDuasImagensDistintas()
    {
        // JPEG VALIDO de cor solida, mesmas dimensoes e mesmo espaco de cor:
        // corromper bytes do primeiro tambem "nao seria duplicata", mas por um
        // motivo falso (a imagem nao decodifica). Esse e justamente o tipo de
        // teste que passa por acidente.
        return Escrever(
            SyntheticPdf.MakeJpeg(400, 300),
            JpegSolido(400, 300, 220, 40, 40),
            "distintas");
    }

    private static byte[] JpegSolido(int width, int height, byte r, byte g, byte b)
    {
        using var bitmap = new SkiaSharp.SKBitmap(width, height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                bitmap.SetPixel(x, y, new SkiaSharp.SKColor(r, g, b));
            }
        }

        using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }

    /// <summary>
    /// Monta um PDF de uma página com DOIS XObjects de imagem desenhados pelo
    /// mesmo content stream (condição para o redirecionamento ser possível).
    /// </summary>
    private string Escrever(byte[] primeira, byte[] segunda, string nome)
    {
        const int caixa = 100;
        var conteudo =
            $"q {caixa} 0 0 75 20 30 cm /Im1 Do Q\n" +
            $"q {caixa} 0 0 75 20 130 cm /Im2 Do Q\n";
        var content = Latin1(conteudo);

        var corpos = new List<(int Num, byte[] Body)>
        {
            (1, Latin1("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, Latin1("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
            (3, Latin1("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] " +
                       "/Resources << /XObject << /Im1 5 0 R /Im2 6 0 R >> >> " +
                       "/Contents 4 0 R >>")),
            (4, Stream($"<< /Length {content.Length} >>", content)),
            (5, Stream(DictComTamanho(primeira.Length), primeira)),
            (6, Stream(DictComTamanho(segunda.Length), segunda)),
        };

        var bytes = EscreverPdf(corpos);
        var caminho = Path.Combine(_dir, $"duas-{nome}.pdf");
        File.WriteAllBytes(caminho, bytes);
        return caminho;
    }

    /// <summary>
    /// Dicionário do XObject com <c>/Length</c>.
    /// </summary>
    /// <remarks>
    /// Sem <c>/Length</c> o leitor não sabe onde o stream termina e
    /// <b>não vê a imagem</b> — sem erro nenhum. Foi o que aconteceu na
    /// primeira execução dos testes de extração da S14b.
    /// </remarks>
    private static string DictComTamanho(int length) =>
        "<< /Type /XObject /Subtype /Image /Width 400 /Height 300 " +
        "/ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode " +
        $"/Length {length} >>";

    private static byte[] Stream(string dictionary, byte[] data) =>
        Latin1($"{dictionary}\nstream\n")
            .Concat(data)
            .Concat(Latin1("\nendstream"))
            .ToArray();

    private static byte[] EscreverPdf(List<(int Num, byte[] Body)> bodies)
    {
        var count = bodies.Max(b => b.Num) + 1;

        using var ms = new MemoryStream();
        ms.Write(Latin1("%PDF-1.7\n"));

        var offsets = new List<(int Num, long Off)>();
        foreach (var (num, body) in bodies.OrderBy(b => b.Num))
        {
            offsets.Add((num, ms.Position));
            ms.Write(Latin1($"{num} 0 obj\n"));
            ms.Write(body);
            ms.Write(Latin1("\nendobj\n"));
        }

        var xrefOffset = ms.Position;
        var xref = new StringBuilder();
        xref.Append("xref\n0 ").Append(count).Append('\n');
        xref.Append("0000000000 65535 f \n");

        for (var i = 1; i < count; i++)
        {
            var match = offsets.FirstOrDefault(o => o.Num == i);
            xref.Append(match.Num == 0
                ? "0000000000 65535 f \n"
                : $"{match.Off:D10} 00000 n \n");
        }

        xref.Append("trailer\n<< /Size ").Append(count)
            .Append(" /Root 1 0 R >>\nstartxref\n")
            .Append(xrefOffset).Append("\n%%EOF\n");
        ms.Write(Latin1(xref.ToString()));
        return ms.ToArray();
    }

    private static byte[] Latin1(string s) => Encoding.Latin1.GetBytes(s);
}
