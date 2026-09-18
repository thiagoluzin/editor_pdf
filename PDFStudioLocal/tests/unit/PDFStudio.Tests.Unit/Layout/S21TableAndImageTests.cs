using PDFStudio.Analysis;
using PDFStudio.Layout;
using PDFStudio.Tests.Unit.Analysis;
using PDFStudio.Tests.Unit.Support;

namespace PDFStudio.Tests.Unit.Layout;

/// <summary>
/// S21 — tabela vira <b>tabela</b>, nunca imagem e nunca texto embolado.
/// </summary>
/// <remarks>
/// <b>A ordem importa e esta fixada aqui.</b> A deteccao de tabela roda
/// <i>antes</i> da deteccao de colunas: uma grade de tres colunas e, para o
/// detector de corredores, uma pagina de tres colunas. A inversa ja foi
/// considerada e produziria tres colunas de texto onde o DoD exige uma tabela.
/// </remarks>
public class S21TableTests
{
    [Fact]
    public void GradeDeTresColunas_ViraUmaTabela()
    {
        var tabela = Assert.Single(S21.OfKind(S21.Build(S21.SimpleTable()), LayoutBlockKind.Table));

        Assert.Equal(3, tabela.Table!.RowCount);
        Assert.Equal(3, tabela.Table.ColumnCount);
    }

    [Fact]
    public void GradeDeTresColunas_AsCelulasEstaoNasLinhasCertas()
    {
        var tabela = Assert.Single(S21.OfKind(S21.Build(S21.SimpleTable()), LayoutBlockKind.Table))!.Table!;

        Assert.Equal(
            ["Item", "Qtd", "Preco"],
            tabela.Rows[0].Cells.Select(c => c.Text));
        Assert.Equal(
            ["Parafuso", "120", "0,45"],
            tabela.Rows[1].Cells.Select(c => c.Text));
        Assert.Equal(
            ["Porca M8", "80", "0,22"],
            tabela.Rows[2].Cells.Select(c => c.Text));
    }

    [Fact]
    public void GradeDeTresColunas_NaoSobraTextoFora()
    {
        // A tabela consome as linhas que a formam: se sobrasse texto, o mesmo
        // conteudo sairia duas vezes no DOCX.
        var document = S21.Build(S21.SimpleTable());

        Assert.Empty(S21.OfKind(document, LayoutBlockKind.Paragraph));
    }

    [Fact]
    public void TextoCorrido_NaoViraTabela()
    {
        // A guarda de conteudo: prosa tem muitas palavras por pedaco; celula de
        // tabela tem poucas. Medido no corpus: a maior celula tem 2 palavras, a
        // menor linha de prosa tem 6.
        var pdf = SyntheticPdf.BuildText(
        [
            new SyntheticPdf.TextLine(60, 700, S21.CorpoCheio),
            new SyntheticPdf.TextLine(60, 685, S21.CorpoCheio),
            new SyntheticPdf.TextLine(60, 670, S21.CorpoCheio),
        ]);

        Assert.Empty(S21.OfKind(S21.Build(pdf), LayoutBlockKind.Table));
    }

    [Fact]
    public void DuasColunasDeProsa_NaoViramTabelaDeDuasColunas()
    {
        // O caso que a guarda de palavras existe para recusar: duas colunas de
        // texto tem exatamente a assinatura de uma tabela de duas colunas.
        Assert.Empty(S21.OfKind(S21.Build(S21.TwoColumns()), LayoutBlockKind.Table));
    }

    [Fact]
    public void DuasLinhasAlinhadas_NaoViramTabela()
    {
        // Tres e o piso: com duas linhas, dois paragrafos alinhados por acaso
        // viram uma grade.
        var pdf = SyntheticPdf.BuildText(
        [
            new SyntheticPdf.TextLine(60, 700, "Item"),
            new SyntheticPdf.TextLine(200, 700, "Qtd"),
            new SyntheticPdf.TextLine(60, 680, "Parafuso"),
            new SyntheticPdf.TextLine(200, 680, "120"),
        ]);

        Assert.Empty(S21.OfKind(S21.Build(pdf), LayoutBlockKind.Table));
    }

    /// <summary>Corpus real: a planilha do Excel exportada para PDF.</summary>
    [Fact]
    public void Corpus_Excel_TrezeLinhasQuatroColunas()
    {
        var modelo = new PdfAnalyzer().Analyze(Path.Combine(AnalysisTestSupport.CorpusDirectory, "real-03-excel.pdf"));
        var tabela = Assert.Single(
            S21.OfKind(new LayoutEngine().Build(modelo), LayoutBlockKind.Table));

        Assert.Equal(13, tabela.Table!.RowCount);
        Assert.Equal(4, tabela.Table.ColumnCount);

        // A primeira linha e o cabecalho da planilha.
        Assert.Equal(["Item", "Descricao", "Qtd", "Preco"], tabela.Table.Rows[0].Cells.Select(c => c.Text));
    }

    /// <summary>Corpus real: grade de tabela desenhada por script.</summary>
    [Fact]
    public void Corpus_Hard14_ViraTabela()
    {
        var modelo = new PdfAnalyzer().Analyze(
            Path.Combine(AnalysisTestSupport.CorpusDirectory, "hard-14-tabela-grade.pdf"));

        var tabela = Assert.Single(S21.OfKind(new LayoutEngine().Build(modelo), LayoutBlockKind.Table));

        Assert.Equal(3, tabela.Table!.RowCount);
        Assert.Equal(3, tabela.Table.ColumnCount);
    }
}

/// <summary>S21 — fluxo de imagens e legenda.</summary>
public class S21ImageTests
{
    [Fact]
    public void ImagemDaPagina_EntraComoBlocoComOsBytes()
    {
        var pdf = SyntheticPdf.Build(
            SyntheticPdf.MakeJpeg(40, 20),
            SyntheticPdf.JpegDict(40, 20),
            SyntheticPdf.DefaultPageContent);

        var bloco = Assert.Single(S21.OfKind(S21.Build(pdf), LayoutBlockKind.Image));

        Assert.NotNull(bloco.Image);
        Assert.NotEmpty(bloco.Image!.Bytes);

        // A extensao vem do `ImageExtractor` (S14b), que preserva o que o
        // arquivo declara: `jpg`, e nao `jpeg`.
        Assert.Equal("jpg", bloco.Image.Extension, ignoreCase: true);
    }

    [Fact]
    public void ImagemDaPagina_FicaNoTamanhoQueOArquivoDisse()
    {
        // O content stream desenha a imagem em (20,30) com 100x50 pt.
        var pdf = SyntheticPdf.Build(
            SyntheticPdf.MakeJpeg(40, 20),
            SyntheticPdf.JpegDict(40, 20),
            SyntheticPdf.DefaultPageContent);

        var bloco = Assert.Single(S21.OfKind(S21.Build(pdf), LayoutBlockKind.Image));

        Assert.Equal(100, bloco.Image!.WidthPt, 1);
        Assert.Equal(50, bloco.Image.HeightPt, 1);
    }

    [Fact]
    public void LegendaComMarcador_ViraCaptionDoBloco()
    {
        // "Figura 1 - ..." abaixo da imagem: o vocabulario de legenda fecha o
        // caso mesmo com a linha sendo larga.
        const string conteudo =
            "q 100 0 0 50 20 200 cm /Im1 Do Q\n" +
            "BT /F1 9 Tf 20 190 Td (Figura 1 - Desenho de teste) Tj ET";

        var pdf = SyntheticPdf.BuildWithImageAndText(
            SyntheticPdf.MakeJpeg(40, 20),
            SyntheticPdf.JpegDict(40, 20),
            conteudo);

        var bloco = Assert.Single(S21.OfKind(S21.Build(pdf), LayoutBlockKind.Image));

        Assert.Equal("Figura 1 - Desenho de teste", bloco.Caption);
    }

    [Fact]
    public void LegendaNaoSaiDuasVezes()
    {
        // A legenda vira propriedade do bloco: se ela continuasse no fluxo, o
        // mesmo texto apareceria como legenda E como paragrafo no DOCX.
        const string conteudo =
            "q 100 0 0 50 20 200 cm /Im1 Do Q\n" +
            "BT /F1 9 Tf 20 190 Td (Figura 1 - Desenho de teste) Tj ET";

        var pdf = SyntheticPdf.BuildWithImageAndText(
            SyntheticPdf.MakeJpeg(40, 20),
            SyntheticPdf.JpegDict(40, 20),
            conteudo);

        var document = S21.Build(pdf);

        Assert.DoesNotContain(
            S21.OfKind(document, LayoutBlockKind.Paragraph),
            b => b.Text.Contains("Figura 1", StringComparison.Ordinal));
    }

    [Fact]
    public void ParagrafoLargoAbaixoDaImagem_NaoViraLegenda()
    {
        // Sem marcador e largo: e o texto que continua depois da figura.
        const string conteudo =
            "q 100 0 0 50 20 200 cm /Im1 Do Q\n" +
            "BT /F1 9 Tf 20 190 Td (Este paragrafo continua a explicacao do desenho acima) Tj ET";

        var pdf = SyntheticPdf.BuildWithImageAndText(
            SyntheticPdf.MakeJpeg(40, 20),
            SyntheticPdf.JpegDict(40, 20),
            conteudo);

        var bloco = Assert.Single(S21.OfKind(S21.Build(pdf), LayoutBlockKind.Image));

        Assert.Null(bloco.Caption);
    }

    [Fact]
    public void Relatorio_ContaAsImagens()
    {
        var pdf = SyntheticPdf.Build(
            SyntheticPdf.MakeJpeg(40, 20),
            SyntheticPdf.JpegDict(40, 20),
            SyntheticPdf.DefaultPageContent);

        Assert.Equal(1, S21.Build(pdf).Report.ImageCount);
    }
}
