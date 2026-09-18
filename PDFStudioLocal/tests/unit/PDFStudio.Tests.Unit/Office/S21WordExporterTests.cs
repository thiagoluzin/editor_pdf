using PDFStudio.Layout;
using PDFStudio.Office;
using PDFStudio.Tests.Unit.Analysis;
using PDFStudio.Tests.Unit.Layout;
using PDFStudio.Tests.Unit.Support;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace PDFStudio.Tests.Unit.Office;

/// <summary>
/// S21 — a estrutura do DOCX gravado: paragrafos, estilos, tabela, imagem,
/// quebra de pagina e geometria.
/// </summary>
/// <remarks>
/// <para>
/// <b>Os testes leem o arquivo reaberto.</b> Verificar a arvore em memoria logo
/// depois do <c>Export</c> provaria o que o codigo montou, nao o que o disco
/// guardou — e o DoD fala do arquivo que o Word abre.
/// </para>
/// <para>
/// <b>Duas armadilhas do OOXML estao fixadas aqui em teste proprio</b> (a ordem
/// dos filhos de <c>w:rPr</c> e a de <c>w:tblBorders</c>): o SDK grava na ordem
/// em que se chama <c>AppendChild</c> e nao reordena, entao uma ordem "natural de
/// leitura" produz um arquivo invalido que o Word oferece para reparar.
/// </para>
/// </remarks>
public class S21WordExporterTests
{
    // ------------------------------------------------------------ texto --

    [Fact]
    public void Paragrafo_ViraPComUmRunPorTrecho()
    {
        var document = S21.Build(S21.HeadingAndBody());

        using var docx = S21Office.Exportar(document);
        var paragrafos = S21Office.Body(docx).Elements<W.Paragraph>().ToList();

        Assert.NotEmpty(paragrafos);
        Assert.All(paragrafos, p => Assert.NotEmpty(p.Elements<W.Run>()));

        var texto = string.Join(" ", paragrafos.Select(p => p.InnerText));
        Assert.Contains("Titulo do documento", texto, StringComparison.Ordinal);
        Assert.Contains(S21.CorpoCheio, texto, StringComparison.Ordinal);
    }

    [Fact]
    public void Negrito_ViraBoldNoRunProperties()
    {
        var document = S21.Build(S21.HeadingAndBody());

        using var docx = S21Office.Exportar(document);
        var titulo = S21Office.Body(docx).Elements<W.Paragraph>()
            .First(p => p.InnerText.Contains("Titulo do documento", StringComparison.Ordinal));

        Assert.All(titulo.Elements<W.Run>(), run =>
            Assert.NotNull(run.RunProperties?.GetFirstChild<W.Bold>()));
    }

    [Fact]
    public void CorpoDaFonte_VaiEmMeioPonto()
    {
        // O DOCX mede corpo em MEIO-PONTO: 20 pt viram "40", 11 pt viram "22".
        // Errar o fator nao da erro de arquivo: o documento abre com o texto do
        // tamanho errado.
        var document = S21.Build(S21.HeadingAndBody());

        using var docx = S21Office.Exportar(document);
        var tamanhos = S21Office.Body(docx).Descendants<W.FontSize>()
            .Select(f => f.Val?.Value).ToList();

        Assert.Contains("40", tamanhos);
        Assert.Contains("22", tamanhos);
    }

    [Fact]
    public void CorDoTexto_VaiNoRun()
    {
        var document = S21.Build(S21.HeadingAndBody());

        using var docx = S21Office.Exportar(document);

        Assert.All(
            S21Office.Body(docx).Descendants<W.Color>(),
            c => Assert.Equal(6, c.Val?.Value?.Length));
    }

    [Fact]
    public void EspacoDasPontas_EGravadoComPreserve()
    {
        // Sem `xml:space="preserve"` o Word come o espaco das pontas e
        // "palavra palavra" vira "palavrapalavra".
        var document = S21.Build(S21.HeadingAndBody());

        using var docx = S21Office.Exportar(document);
        var textos = S21Office.Body(docx).Descendants<W.Text>().ToList();

        Assert.NotEmpty(textos);
        Assert.All(textos, t => Assert.Equal(
            DocumentFormat.OpenXml.SpaceProcessingModeValues.Preserve, t.Space?.Value));
    }

    // --------------------------------------------------- ordem do schema --

    [Fact]
    public void RunProperties_SaemNaOrdemDoSchema()
    {
        // CT_RPr e uma SEQUENCIA: rFonts, b, bCs, i, iCs, ..., color, ..., sz.
        // O SDK grava na ordem em que se chama AppendChild e NAO reordena; fora
        // de ordem o validador acusa "unexpected child element" e o Word oferece
        // reparar o arquivo.
        var document = S21.Build(S21.HeadingAndBody());

        using var docx = S21Office.Exportar(document);
        var propriedades = S21Office.Body(docx).Descendants<W.RunProperties>().ToList();

        Assert.NotEmpty(propriedades);

        var permitido = new[] { "rStyle", "rFonts", "b", "bCs", "i", "iCs", "color", "sz", "szCs" };

        Assert.All(propriedades, rpr =>
        {
            var nomes = rpr.ChildElements.Select(e => e.LocalName).ToList();
            var indices = nomes.Select(n => Array.IndexOf(permitido, n)).ToList();

            Assert.All(indices, i => Assert.True(i >= 0, $"filho inesperado em rPr: {string.Join(",", nomes)}"));
            Assert.Equal(indices.OrderBy(i => i), indices);
        });
    }

    [Fact]
    public void BordasDaTabela_SaemNaOrdemDoSchema()
    {
        // CT_TblBorders tambem e sequencia: top, left, bottom, right, insideH,
        // insideV. A leitura visual "cima, baixo, esquerda, direita" grava
        // `bottom` antes de `left` e invalida o arquivo.
        var document = S21.Build(S21.SimpleTable());

        using var docx = S21Office.Exportar(document);
        var bordas = S21Office.Body(docx).Descendants<W.TableBorders>().ToList();

        Assert.NotEmpty(bordas);
        Assert.All(bordas, b => Assert.Equal(
            ["top", "left", "bottom", "right", "insideH", "insideV"],
            b.ChildElements.Select(e => e.LocalName)));
    }

    // ----------------------------------------------------------- tabela --

    [Fact]
    public void Tabela_ViraTblComTrETc()
    {
        var document = S21.Build(S21.SimpleTable());

        using var docx = S21Office.Exportar(document);
        var tabela = Assert.Single(S21Office.Body(docx).Elements<W.Table>());

        Assert.Equal(3, tabela.Elements<W.TableRow>().Count());
        Assert.All(tabela.Elements<W.TableRow>(), tr => Assert.Equal(3, tr.Elements<W.TableCell>().Count()));
        Assert.Equal(
            ["Item", "Qtd", "Preco"],
            tabela.Elements<W.TableRow>().First().Elements<W.TableCell>().Select(tc => tc.InnerText));
    }

    [Fact]
    public void Tabela_TemGradeDeclarada()
    {
        // Sem `w:tblGrid` o Word aceita o arquivo mas calcula as larguras por
        // conta propria — e uma tabela de numeros sai com as colunas tortas.
        var document = S21.Build(S21.SimpleTable());

        using var docx = S21Office.Exportar(document);
        var grade = Assert.Single(S21Office.Body(docx).Descendants<W.TableGrid>());

        Assert.Equal(3, grade.Elements<W.GridColumn>().Count());
    }

    // ----------------------------------------------------------- imagem --

    [Fact]
    public void Imagem_ViraDrawingComParteDeImagem()
    {
        var pdf = SyntheticPdf.Build(
            SyntheticPdf.MakeJpeg(40, 20),
            SyntheticPdf.JpegDict(40, 20),
            SyntheticPdf.DefaultPageContent);

        using var docx = S21Office.Exportar(S21.Build(pdf));

        Assert.Single(S21Office.Body(docx).Descendants<W.Drawing>());
        Assert.Single(docx.MainDocumentPart!.ImageParts);
    }

    [Fact]
    public void Imagem_RespeitaOTamanhoEmEMU()
    {
        // 100 x 50 pt desenhados pelo content stream. EMU = 914400 / 72 por ponto.
        var pdf = SyntheticPdf.Build(
            SyntheticPdf.MakeJpeg(40, 20),
            SyntheticPdf.JpegDict(40, 20),
            SyntheticPdf.DefaultPageContent);

        using var docx = S21Office.Exportar(S21.Build(pdf));
        var extensao = Assert.Single(S21Office.Body(docx).Descendants<DocumentFormat.OpenXml.Drawing.Wordprocessing.Extent>());

        Assert.Equal(1270000, extensao.Cx!.Value);   // 100 pt
        Assert.Equal(635000, extensao.Cy!.Value);    // 50 pt
    }

    [Fact]
    public void DuasImagens_IdsDeDesenhoDistintos()
    {
        // `wp:docPr/@id` identifica a forma para o Word; repetir o mesmo id em
        // duas figuras faz o Word reclamar ao abrir.
        var pdf = SyntheticPdf.Build(
            SyntheticPdf.MakeJpeg(40, 20),
            SyntheticPdf.JpegDict(40, 20),
            "q 100 0 0 50 20 200 cm /Im1 Do Q q 100 0 0 50 20 100 cm /Im1 Do Q");

        using var docx = S21Office.Exportar(S21.Build(pdf));
        var ids = S21Office.Body(docx)
            .Descendants<DocumentFormat.OpenXml.Drawing.Wordprocessing.DocProperties>()
            .Select(p => p.Id?.Value)
            .ToList();

        Assert.Equal(2, ids.Count);
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    // -------------------------------------------------- quebra e secao --

    [Fact]
    public void TresPaginasDeMesmaGeometria_DuasQuebrasDePagina()
    {
        var pdf = SyntheticPdf.BuildText(
        [
            [new SyntheticPdf.TextLine(60, 700, "Pagina um")],
            [new SyntheticPdf.TextLine(60, 700, "Pagina dois")],
            [new SyntheticPdf.TextLine(60, 700, "Pagina tres")],
        ]);

        using var docx = S21Office.Exportar(S21.Build(pdf));

        var quebras = S21Office.Body(docx).Descendants<W.Break>().ToList();
        Assert.Equal(2, quebras.Count);
        Assert.All(quebras, b => Assert.Equal(W.BreakValues.Page, b.Type?.Value));

        // E uma secao so: a geometria nao muda entre as paginas.
        Assert.Single(S21Office.Body(docx).Descendants<W.SectionProperties>());
    }

    [Fact]
    public void PaginasDeGeometriaDiferente_ViramSecoesDistintas()
    {
        // Uma pagina A4 e uma 300x400: nao da para representar as duas com uma
        // secao so — o Word aplicaria um tamanho a ambas.
        var a4 = SyntheticPdf.BuildText([new SyntheticPdf.TextLine(60, 700, "Pagina A4")]);
        var pequena = SyntheticPdf.BuildText([new SyntheticPdf.TextLine(20, 300, "Pagina pequena")], 300, 400);

        var modelo = S21.Build(a4);
        var modeloPequeno = S21.Build(pequena);

        // As duas leituras comecam a numerar em zero; o documento combinado
        // precisa de indices distintos, senao a segunda pagina sobrescreveria a
        // primeira na busca de cabecalho/rodape.
        var paginas = new List<LayoutPage>([.. modelo.Pages]);
        paginas.AddRange(modeloPequeno.Pages.Select(p => Renumerar(p, paginas.Count)));

        var combinado = new LayoutDocument(paginas, new LayoutReport { PageCount = paginas.Count });

        using var docx = S21Office.Exportar(combinado);

        Assert.Equal(2, S21Office.Body(docx).Descendants<W.SectionProperties>().Count());
    }

    /// <summary>Copia a pagina com outro indice (as duas leituras comecam em zero).</summary>
    /// <remarks>
    /// <see cref="LayoutPage"/> nao e <c>record</c>, entao nao ha <c>with</c>: a
    /// copia e explicita e passa por <b>todos</b> os campos, para que um campo
    /// novo acrescentado ao modelo nao seja silenciosamente perdido aqui.
    /// </remarks>
    private static LayoutPage Renumerar(LayoutPage page, int index) => new()
    {
        PageIndex = index,
        WidthPt = page.WidthPt,
        HeightPt = page.HeightPt,
        Rotation = page.Rotation,
        Columns = page.Columns,
        Headers = page.Headers,
        Footers = page.Footers,
    };

    [Fact]
    public void TamanhoDaPaginaEMargens_VemDoPdf()
    {
        // A4 em twips: 595 pt x 20 = 11900; 842 pt x 20 = 16840. O PDF diz o
        // tamanho com precisao absoluta (`/MediaBox`), e o DOCX tem de honrar.
        var document = S21.Build(S21.HeadingAndBody());

        using var docx = S21Office.Exportar(document);
        var tamanho = Assert.Single(S21Office.Body(docx).Descendants<W.PageSize>());

        Assert.Equal(11900u, tamanho.Width!.Value);
        Assert.Equal(16840u, tamanho.Height!.Value);

        var margem = Assert.Single(S21Office.Body(docx).Descendants<W.PageMargin>());
        Assert.True(margem.Left!.Value > 0, "margem esquerda zerada");
        Assert.True(margem.Top!.Value > 0, "margem superior zerada");
    }

    [Fact]
    public void Margem_NaoPassaDeUmaPolegadaNemZera()
    {
        // Texto encostado na borda daria margem zero, e o Word jogaria o texto
        // fora da area imprimivel.
        var pdf = SyntheticPdf.BuildText([new SyntheticPdf.TextLine(2, 700, "Texto colado na borda")]);

        using var docx = S21Office.Exportar(S21.Build(pdf));
        var margem = Assert.Single(S21Office.Body(docx).Descendants<W.PageMargin>());

        // O piso de 1 pt e o teto de 1 polegada (1440 twips) sao a regra do
        // exportador: margem zero jogaria o texto fora da area imprimivel.
        Assert.InRange(margem.Left!.Value, 1u, 1440u);
    }

    // ------------------------------------------------- cabecalho/rodape --

    [Fact]
    public void CabecalhoERodape_ViramPartesDoPacote()
    {
        using var docx = S21Office.Exportar(S21.Build(S21.ThreePagesWithHeaderFooter()));

        Assert.NotEmpty(docx.MainDocumentPart!.HeaderParts);
        Assert.NotEmpty(docx.MainDocumentPart.FooterParts);
        Assert.Contains("Relatorio Interno 2026",
            string.Concat(docx.MainDocumentPart.HeaderParts.Select(p => p.Header?.InnerText ?? string.Empty)),
            StringComparison.Ordinal);
    }

    // -------------------------------------------------------- relatorio --

    [Fact]
    public void Relatorio_GravadoAoLadoQuandoPedido()
    {
        var document = S21.Build(S21.HeadingAndBody());

        var (resultado, caminho) = S21Office.ExportarComCaminho(
            document, new WordExportOptions { WriteReport = true });

        Assert.Equal(caminho + ".relatorio.txt", resultado.ReportPath);
        Assert.True(File.Exists(resultado.ReportPath));

        var texto = File.ReadAllText(resultado.ReportPath!);
        Assert.Contains("Relatorio de exportacao PDF -> DOCX", texto, StringComparison.Ordinal);
        Assert.Contains("Paragrafos reconhecidos: 1", texto, StringComparison.Ordinal);
    }

    [Fact]
    public void Relatorio_NaoGravadoQuandoNaoPedido()
    {
        var (resultado, _) = S21Office.ExportarComCaminho(
            S21.Build(S21.HeadingAndBody()), new WordExportOptions { WriteReport = false });

        Assert.Null(resultado.ReportPath);
    }

    // --------------------------------------------------------- validador --

    [Fact]
    public void WordDeDuasPaginas_ViraUmaQuebraDePaginaENegrito()
    {
        // Primeiro item do DoD, no arquivo que o Word abre: 2 paginas do Word ->
        // 1 quebra de pagina, paragrafos inteiros e negrito preservado. A amostra
        // e um PDF exportado pelo Word de verdade (real-04).
        var documento = S21.Build(File.ReadAllBytes(
            AnalysisTestSupport.CorpusPath("real-04-word-2paginas.pdf")));

        using var docx = S21Office.Exportar(documento);
        var body = S21Office.Body(docx);

        var quebras = body.Descendants<W.Break>().ToList();
        Assert.Single(quebras);
        Assert.Equal(W.BreakValues.Page, quebras[0].Type?.Value);

        // Uma secao so: a geometria nao muda entre as duas paginas.
        Assert.Single(body.Descendants<W.SectionProperties>());

        var paragrafos = body.Elements<W.Paragraph>()
            .Select(p => p.InnerText)
            .Where(t => t.Trim().Length > 0)
            .ToList();

        Assert.Contains(paragrafos, t => t.Contains(
            "picado em um paragrafo por linha do PDF", StringComparison.Ordinal));

        Assert.Contains(paragrafos, t => t.Contains("Relatorio de duas paginas", StringComparison.Ordinal));

        var negrito = body.Descendants<W.Run>()
            .Where(r => r.RunProperties?.GetFirstChild<W.Bold>() is not null)
            .Select(r => r.InnerText)
            .ToList();

        Assert.NotEmpty(negrito);
        Assert.Contains("Este paragrafo esta inteiro em negrito", string.Concat(negrito), StringComparison.Ordinal);
    }

    [Fact]
    public void Documento_PassaNoValidadorDeSchema()
    {
        using var docx = S21Office.Exportar(S21.Build(S21.SimpleTable()));

        Assert.Empty(S21Office.Validar(docx));
    }

    [Fact]
    public void DocumentoComImagem_PassaNoValidadorDeSchema()
    {
        var pdf = SyntheticPdf.Build(
            SyntheticPdf.MakeJpeg(40, 20),
            SyntheticPdf.JpegDict(40, 20),
            SyntheticPdf.DefaultPageContent);

        using var docx = S21Office.Exportar(S21.Build(pdf));

        Assert.Empty(S21Office.Validar(docx));
    }
}
