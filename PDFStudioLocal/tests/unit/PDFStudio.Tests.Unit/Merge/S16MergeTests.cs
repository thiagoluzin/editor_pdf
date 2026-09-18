using PDFStudio.Core.Merge;
using SkiaSharp;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Merge;

/// <summary>
/// S16 — Merge: contas puras e classificação (sem subprocesso).
/// </summary>
public class S16MergeTests(ITestOutputHelper output)
{
    // ==================================================================
    //  Classificação
    // ==================================================================

    [Theory]
    [InlineData("a.pdf", MergeItemKind.Pdf)]
    [InlineData("foto.JPG", MergeItemKind.Image)]
    [InlineData("foto.jpeg", MergeItemKind.Image)]
    [InlineData("t.png", MergeItemKind.Image)]
    [InlineData("w.webp", MergeItemKind.Image)]
    [InlineData("m.tiff", MergeItemKind.Image)]
    [InlineData("q.bmp", MergeItemKind.Image)]
    [InlineData("nota.txt", MergeItemKind.Text)]
    [InlineData("doc.docx", MergeItemKind.Office)]
    [InlineData("plan.xlsx", MergeItemKind.Office)]
    [InlineData("slides.pptx", MergeItemKind.Office)]
    [InlineData("antigo.rtf", MergeItemKind.Unsupported)]
    [InlineData("virus.exe", MergeItemKind.Unsupported)]
    [InlineData("semextensao", MergeItemKind.Unsupported)]
    public void Classify_reconhece_a_extensao(string nome, MergeItemKind esperado)
    {
        Assert.Equal(esperado, MergeItem.Classify(nome));
    }

    // ==================================================================
    //  ImagePageLayout — DPI, proporção, downscale
    // ==================================================================

    /// <summary>
    /// A imagem grande cabe na página e o DPI passa longe do mínimo.
    /// </summary>
    [Fact]
    public void Imagem_grande_cabe_na_pagina_com_dpi_alto()
    {
        var p = ImagePageLayout.Compute(4000, 3000, ImagePageLayout.A4WidthPt, ImagePageLayout.A4HeightPt);

        output.WriteLine($"4000x3000 -> {p.Width:F1}x{p.Height:F1} pt, {p.EffectiveDpi:F1} DPI, " +
            $"escala {p.ScaledWidth}x{p.ScaledHeight}");

        // Caber na área útil: 483,276 de largura disponível.
        Assert.Equal(483.276, p.Width, 2);
        Assert.False(p.BelowMinimum);
        Assert.True(p.EffectiveDpi > 500);

        // Downscale: 4000 px não vão para o PDF quando 1342 bastam (armadilha 15).
        Assert.True(p.ScaledWidth < 4000);
        Assert.True(p.ScaledWidth >= 1300 && p.ScaledWidth <= 1400);
    }

    /// <summary>
    /// A imagem pequena é ampliada para caber — e o DPI cai, e o aviso sobe.
    /// </summary>
    /// <remarks>
    /// É o caso da armadilha 10: "cabe em A4" diria que está ótimo. O DPI
    /// diz que a 60 DPI um documento escaneado fica ilegível.
    /// </remarks>
    [Fact]
    public void Imagem_pequena_e_ampliada_e_o_dpi_cai_abaixo_do_minimo()
    {
        var p = ImagePageLayout.Compute(400, 300, ImagePageLayout.A4WidthPt, ImagePageLayout.A4HeightPt);

        output.WriteLine($"400x300 -> {p.Width:F1}x{p.Height:F1} pt, {p.EffectiveDpi:F1} DPI");

        Assert.True(p.BelowMinimum);
        Assert.True(p.EffectiveDpi < ImagePageLayout.MinimumDpi);

        // Nunca amplia os pixels: não há informação nova a criar.
        Assert.Equal(400, p.ScaledWidth);
        Assert.Equal(300, p.ScaledHeight);
    }

    [Theory]
    [InlineData(4000, 3000)]
    [InlineData(3000, 4000)]
    [InlineData(1000, 1000)]
    [InlineData(1000, 3000)]
    public void Proporcao_da_imagem_e_preservada(int w, int h)
    {
        var p = ImagePageLayout.Compute(w, h, ImagePageLayout.A4WidthPt, ImagePageLayout.A4HeightPt);

        // A razão desenhada tem de ser a razão dos pixels: é o que impede
        // "imagem esticada" (DoD).
        Assert.Equal(w / (double)h, p.Width / p.Height, 3);
    }

    [Fact]
    public void Imagem_alta_e_limitada_pela_altura_nao_pela_largura()
    {
        var p = ImagePageLayout.Compute(1000, 3000, ImagePageLayout.A4WidthPt, ImagePageLayout.A4HeightPt);

        // Retrato: quem sobra primeiro é a altura.
        Assert.Equal(729.89, p.Height, 2);
        Assert.True(p.Width < 483.276);
    }

    [Fact]
    public void Imagem_fica_centralizada_na_area_util()
    {
        var p = ImagePageLayout.Compute(1000, 3000, ImagePageLayout.A4WidthPt, ImagePageLayout.A4HeightPt);

        var left = p.X;
        var right = ImagePageLayout.A4WidthPt - (p.X + p.Width);
        var top = p.Y;
        var bottom = ImagePageLayout.A4HeightPt - (p.Y + p.Height);

        Assert.Equal(left, right, 2);
        Assert.Equal(top, bottom, 2);
    }

    [Theory]
    [InlineData(1, 4000, 3000, 4000, 3000)] // identidade
    [InlineData(2, 4000, 3000, 4000, 3000)] // espelha: nao troca
    [InlineData(3, 4000, 3000, 4000, 3000)] // 180: nao troca
    [InlineData(5, 4000, 3000, 3000, 4000)] // troca
    [InlineData(6, 4000, 3000, 3000, 4000)] // troca
    [InlineData(7, 4000, 3000, 3000, 4000)] // troca
    [InlineData(8, 4000, 3000, 3000, 4000)] // troca
    public void Orientacao_exif_troca_as_dimensoes_quando_gira_90(int orientation, int w, int h, int ew, int eh)
    {
        var (aw, ah) = ImagePageLayout.ApplyOrientation(w, h, orientation);
        Assert.Equal((ew, eh), (aw, ah));
    }

    [Fact]
    public void Descricao_do_dpi_diz_quando_esta_abaixo_do_minimo()
    {
        Assert.Contains("abaixo do mínimo", ImagePageLayout.DescribeDpi(60), StringComparison.Ordinal);
        Assert.DoesNotContain("abaixo do mínimo", ImagePageLayout.DescribeDpi(300), StringComparison.Ordinal);
    }

    // ==================================================================
    //  PdfTrailerProbe
    // ==================================================================

    [Fact]
    public void Probe_le_trailer_de_pdf_tradicional()
    {
        var bytes = BuildPdfWithTrailer("/Root 1 0 R", encrypt: false);
        var info = PdfTrailerProbe.Probe(bytes);

        Assert.False(info.IsEncrypted);
    }

    [Fact]
    public void Probe_detecta_encrypt_no_trailer()
    {
        var bytes = BuildPdfWithTrailer("/Root 1 0 R /Encrypt 7 0 R", encrypt: true);
        var info = PdfTrailerProbe.Probe(bytes);

        Assert.True(info.IsEncrypted);
    }

    /// <summary>
    /// <c>/Encrypt</c> não deve casar com <c>/EncryptMetadata</c>.
    /// </summary>
    [Fact]
    public void Probe_nao_confunde_encrypt_com_encryptmetadata()
    {
        var bytes = BuildPdfWithTrailer("/Root 1 0 R /EncryptMetadata true", encrypt: false);
        var info = PdfTrailerProbe.Probe(bytes);

        Assert.False(info.IsEncrypted);
    }

    [Fact]
    public void Probe_detecta_acroform_e_outlines_no_catalogo()
    {
        var bytes = BuildPdfWithTrailer("/Root 1 0 R", catalog: "<< /Type /Catalog /AcroForm 5 0 R /Outlines 6 0 R >>");
        var info = PdfTrailerProbe.Probe(bytes);

        Assert.True(info.HasAcroForm);
        Assert.True(info.HasOutlines);
    }

    [Fact]
    public void Probe_le_id_do_trailer()
    {
        var bytes = BuildPdfWithTrailer("/Root 1 0 R /ID [<0102030405> <0102030405>]");
        var info = PdfTrailerProbe.Probe(bytes);

        Assert.Equal("<0102030405> <0102030405>", info.Id);
    }

    /// <summary>
    /// PDF mínimo só para exercitar o leitor de trailer.
    /// </summary>
    private static byte[] BuildPdfWithTrailer(string trailerExtras, bool encrypt = false, string? catalog = null)
    {
        var catalogText = catalog ?? "<< /Type /Catalog >>";
        var body = $"%PDF-1.4\n1 0 obj\n{catalogText}\nendobj\n";

        var dicts = new List<string>();
        if (encrypt)
        {
            dicts.Add("7 0 obj\n<< /Filter /Standard /V 2 >>\nendobj\n");
        }

        var prefix = System.Text.Encoding.ASCII.GetBytes(body + string.Concat(dicts));
        var trailer = System.Text.Encoding.ASCII.GetBytes($"trailer\n<< {trailerExtras} >>\n%%EOF\n");
        return [.. prefix, .. trailer];
    }

    // ==================================================================
    //  TextToPdfNormalizer — quebra de linha
    // ==================================================================

    [Fact]
    public void Wrap_quebra_linha_longa_por_palavra()
    {
        using var typeface = SKTypeface.FromFamilyName("Courier New", SKFontStyle.Normal) ?? SKTypeface.Default;
        using var font = new SKFont(typeface, TextToPdfNormalizer.FontSize);

        // 40 palavras: certamente não cabem numa linha de A4.
        var text = string.Join(' ', Enumerable.Repeat("palavra", 40));
        var linhas = TextToPdfNormalizer.Wrap(text, font, 400f);

        output.WriteLine($"{linhas.Count} linha(s) para {text.Length} caracteres");

        Assert.True(linhas.Count > 1);
        Assert.All(linhas, l => Assert.True(font.MeasureText(l) <= 400f + 0.5f));
    }

    [Fact]
    public void Wrap_nao_trunca_palavra_maior_que_a_linha()
    {
        using var typeface = SKTypeface.FromFamilyName("Courier New", SKFontStyle.Normal) ?? SKTypeface.Default;
        using var font = new SKFont(typeface, TextToPdfNormalizer.FontSize);

        var gigante = new string('x', 500);
        var linhas = TextToPdfNormalizer.Wrap(gigante, font, 100f);

        // Quebrada em pedaços, mas nenhum caractere perdido.
        Assert.True(linhas.Count > 1);
        Assert.Equal(gigante, string.Concat(linhas));
    }

    [Fact]
    public void Leitura_de_txt_aceita_utf8_e_cai_para_latin1()
    {
        // UTF-8 válido.
        Assert.Equal("çã", TextToPdfNormalizer.ReadText([0xC3, 0xA7, 0xC3, 0xA3]));

        // Bytes que não são UTF-8: cai no Latin-1, que nunca falha.
        Assert.Equal("ção", TextToPdfNormalizer.ReadText([0xE7, 0xE3, 0x6F]));

        // BOM é consumido, não impresso.
        Assert.Equal("oi", TextToPdfNormalizer.ReadText([0xEF, 0xBB, 0xBF, 0x6F, 0x69]));
    }

    // ==================================================================
    //  MergeReport
    // ==================================================================

    [Fact]
    public void Relatorio_lista_o_que_falhou_e_por_que()
    {
        var items = new[]
        {
            new MergeItem { Path = "/x/a.pdf", Kind = MergeItemKind.Pdf },
            new MergeItem { Path = "/x/b.docx", Kind = MergeItemKind.Office, FailureReason = "conversor ausente" },
        };

        var report = new MergeReport { Items = items, OutputPath = "/x/final.pdf", PageCount = 3 };
        var texto = report.ToDisplayText();

        output.WriteLine(texto);

        Assert.Contains("b.docx", texto, StringComparison.Ordinal);
        Assert.Contains("conversor ausente", texto, StringComparison.Ordinal);
        Assert.Contains("final.pdf", texto, StringComparison.Ordinal);
        Assert.Single(report.Failed);
    }
}
