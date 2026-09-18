using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using DocumentFormat.OpenXml.Packaging;
using D = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;
using PDFStudio.Layout;
using PDFStudio.Office;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Analysis;
using PDFStudio.Tests.Unit.Layout;
using PDFStudio.Tests.Unit.Support;
using SkiaSharp;
using Xunit;

namespace PDFStudio.Tests.Unit.Office;

/// <summary>
/// S23a — a S23 contra material que ela <b>nao</b> fabricou.
/// </summary>
/// <remarks>
/// <para>
/// <b>Existe por causa da revisao da S23.</b> A S23 tinha 7 testes, todos lendo o
/// pacote gravado com o SDK — o que e correto —, mas todos partiam de
/// <c>S21.Build(...)</c>: <c>grep -c "corpus\|CorpusPath"</c> no arquivo dela
/// devolvia <b>0</b>. A S21 versionou o <c>real-04</c> e a S22 roda o
/// <c>real-03</c>; a S23 era a unica das tres exportacoes sem documento real.
/// </para>
/// <para>
/// <b>Dois buracos a mais, medidos.</b> (1) O modo Fidelidade nunca executou a
/// implementacao de producao: o unico teste dele injeta um
/// <c>FakePageImageSource</c>, e o <see cref="PdfiumPageImageSource"/> nao era
/// usado por nenhum teste. (2) Os dois testes de proporcao afirmavam <b>so
/// <c>Cx</c></b> — 2 ocorrencias de <c>Cx</c> e <b>0</b> de <c>Cy</c> no arquivo
/// inteiro, entao trocar os eixos ou fixar a proporcao sobrevivia.
/// </para>
/// <para>
/// <b>O gate do PDFium.</b> <see cref="PdfiumDocumentService"/> e
/// <c>PdfiumDocument</c> tomam <c>PdfiumLibrary.Gate</c> por dentro (medido em
/// <c>PdfiumDocument.cs</c>: <c>Wait</c>/<c>Release</c> em volta de todo acesso a
/// nativa). O teste <b>nao</b> pode tomar o gate de novo — e um
/// <c>SemaphoreSlim</c> de contagem 1, e uma segunda aquisicao na mesma thread
/// trava para sempre.
/// </para>
/// </remarks>
public sealed class S23aCorpusTests : IDisposable
{
    /// <summary>Slide 16:9 (13,333 pol), em EMU — o mesmo numero do exportador.</summary>
    private const long Slide16x9Cx = 12192000L;

    /// <summary>Slide 4:3 (10 pol), em EMU.</summary>
    private const long Slide4x3Cx = 9144000L;

    /// <summary>Altura dos dois slides (7,5 pol), em EMU.</summary>
    private const long SlideCy = 6858000L;

    private readonly List<string> _temporarios = [];

    // --- R2: o documento real ------------------------------------------------

    [Fact]
    public void Corpus_TresPaginas_TresSlides()
    {
        var doc = BuildFromCorpus("sample-02-texto-3paginas.pdf");
        Assert.Equal(3, doc.Pages.Count);

        var outPath = TempPptx();
        var result = new PowerPointExporter().Export(doc, outPath);

        Assert.True(result.Success);
        Assert.Equal(3, result.SlideCount);

        using var p = PresentationDocument.Open(outPath, false);
        var ids = p.PresentationPart!.Presentation.SlideIdList!.Elements<P.SlideId>().ToList();
        Assert.Equal(3, ids.Count);

        // Uma pagina -> um slide, na ordem: a relacao e o que prova que nao ha
        // slide repetido nem pagina engolida.
        Assert.Equal(3, ids.Select(i => i.RelationshipId!.Value).Distinct().Count());
    }

    [Theory]
    [InlineData("sample-02-texto-3paginas.pdf")]
    [InlineData("real-01-chromium.pdf")]
    public void Corpus_TextoDoPdfChegaAosSlides(string arquivo)
    {
        var doc = BuildFromCorpus(arquivo);

        // O fragmento esperado sai do PROPRIO modelo lido, nao de uma string
        // escrita no teste: o que o analisador leu tem de aparecer no slide.
        var esperado = doc.Pages
            .SelectMany(pg => pg.Columns)
            .SelectMany(c => c.Blocks)
            .Where(b => b.Kind is LayoutBlockKind.Paragraph
                or LayoutBlockKind.Heading
                or LayoutBlockKind.Header
                or LayoutBlockKind.Footer)
            .SelectMany(b => b.Spans)
            .Select(s => s.Text.Trim())
            .Where(t => t.Length >= 12)
            .OrderByDescending(t => t.Length)
            .First();

        var outPath = TempPptx();
        var result = new PowerPointExporter().Export(doc, outPath);

        Assert.True(result.Success);

        using var p = PresentationDocument.Open(outPath, false);
        Assert.Contains(esperado, TodosOsTextos(p));
    }

    // --- R1: os DOIS eixos da proporcao --------------------------------------

    [Fact]
    public void Proporcao_PaginaDeitada_TemOsDoisEixos()
    {
        var doc = S21.Build(SyntheticPdf.BuildText(
            [new SyntheticPdf.TextLine(60, 400, "paisagem")], width: 842, height: 595));

        var outPath = TempPptx();
        new PowerPointExporter().Export(doc, outPath);

        using var p = PresentationDocument.Open(outPath, false);
        var size = p.PresentationPart!.Presentation.SlideSize!;

        Assert.Equal(Slide16x9Cx, size.Cx!.Value);
        Assert.Equal(SlideCy, size.Cy!.Value);

        // A razao e a do slide (16:9), nao a da pagina: e ela que o PowerPoint
        // mostra. Trocar os eixos inverte a razao e o slide vira um selo no meio
        // da tela — por isso os dois eixos, e nao so a largura.
        Assert.Equal(16.0 / 9.0, (double)size.Cx.Value / size.Cy.Value, 3);
    }

    [Fact]
    public void Proporcao_PaginaEmPe_TemOsDoisEixos()
    {
        var doc = S21.Build(SyntheticPdf.BuildText(
            [new SyntheticPdf.TextLine(60, 700, "retrato")]));

        var outPath = TempPptx();
        new PowerPointExporter().Export(doc, outPath);

        using var p = PresentationDocument.Open(outPath, false);
        var size = p.PresentationPart!.Presentation.SlideSize!;

        Assert.Equal(Slide4x3Cx, size.Cx!.Value);
        Assert.Equal(SlideCy, size.Cy!.Value);
        Assert.Equal(4.0 / 3.0, (double)size.Cx.Value / size.Cy.Value, 3);
    }

    // --- R3: o PDFium de producao no modo Fidelidade -------------------------

    [Fact]
    public void Fidelidade_ComPdfiumDeProducao_FundoDecodifica()
    {
        const string arquivo = "sample-02-texto-3paginas.pdf";
        var doc = BuildFromCorpus(arquivo);
        var outPath = TempPptx();

        using var pdfium = new PdfiumDocumentService().Open(AnalysisTestSupport.CorpusPath(arquivo));

        var resultado = new PowerPointExporter(new PdfiumPageImageSource(pdfium))
            .Export(doc, outPath, new PowerPointExportOptions { Mode = ExportMode.Fidelity });

        Assert.True(resultado.Success);
        Assert.DoesNotContain(resultado.Warnings, w => w.Contains("Fidelidade", StringComparison.Ordinal));

        using var p = PresentationDocument.Open(outPath, false);
        var slides = SlideParts(p);

        Assert.Equal(3, slides.Count);

        var digitais = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < slides.Count; i++)
        {
            var bytes = BytesDoFundo(slides[i]);
            digitais.Add(Convert.ToHexString(MD5.HashData(bytes)));

            using var bitmap = SKBitmap.Decode(bytes);
            Assert.NotNull(bitmap);
            Assert.True(bitmap.Width > 0 && bitmap.Height > 0, "o fundo decodificou com dimensao zero.");

            // O tamanho e o do render a 150 dpi (o padrao de producao), tirado do
            // tamanho da pagina — nao um numero escrito no teste.
            var pagina = pdfium.GetPageSize(i);
            var escala = PdfiumPageImageSource.DefaultDpi / 72.0;
            Assert.InRange(bitmap.Width, (int)(pagina.Width * escala) - 2, (int)(pagina.Width * escala) + 2);
            Assert.InRange(bitmap.Height, (int)(pagina.Height * escala) - 2, (int)(pagina.Height * escala) + 2);

            // Decodificar nao prova que a pagina foi DESENHADA: um PNG branco
            // decodifica igual. Tinta escura e o que separa as duas coisas.
            Assert.True(TemTinta(bitmap), $"o fundo do slide {i + 1} decodificou em branco.");
        }

        // O fundo nao engole o texto: os elementos de alta confianca continuam
        // editaveis por cima. Medido nesta fixture: 15 de 15 blocos passam pelo
        // portao, entao "nenhum texto" e sempre defeito — e um portao que
        // descartasse tudo passaria em todas as outras assercoes deste teste.
        Assert.NotEmpty(slides[0].Slide.Descendants<D.Text>());

        // Paginas diferentes, fundos diferentes. Sem isso, "usa o fundo" fica
        // verdadeiro para um exportador que rasteriza sempre a pagina 1.
        Assert.True(digitais.Count > 1, "todos os slides ficaram com o mesmo fundo.");
    }

    [Fact]
    public void Editavel_NaoViraImagemDePagina()
    {
        var doc = S21.Build(S21.HeadingAndBody());
        var outPath = TempPptx();

        // A fonte e passada DE PROPOSITO: o modo editavel nao pode nem perguntar
        // por ela. Sem isso, o teste passaria por nao haver fonte alguma.
        var fonte = new FakePageImageSource();
        var resultado = new PowerPointExporter(fonte)
            .Export(doc, outPath, new PowerPointExportOptions { Mode = ExportMode.Editable });

        Assert.True(resultado.Success);
        Assert.False(fonte.Perguntado, "o modo editavel pediu imagem de pagina.");
        Assert.Empty(resultado.Warnings);

        using var p = PresentationDocument.Open(outPath, false);
        var slidePart = SlideParts(p)[0];
        var slide = slidePart.Slide;

        Assert.Null(slide.CommonSlideData?.Background);
        Assert.Empty(slide.Descendants<D.Blip>());
        Assert.Empty(slidePart.ImageParts);

        // O negativo so tem valor com o positivo ao lado: o texto esta la.
        Assert.NotEmpty(slide.Descendants<D.Text>());
    }

    // --- R7: a tabela por dentro ---------------------------------------------

    [Fact]
    public void Tabela_TemLinhasColunasETexto()
    {
        var doc = S21.Build(S21.SimpleTable());
        var outPath = TempPptx();

        var resultado = new PowerPointExporter().Export(doc, outPath);
        Assert.True(resultado.Success);

        using var p = PresentationDocument.Open(outPath, false);
        var slide = SlideParts(p)[0].Slide;

        var tabela = slide.Descendants<D.Table>().First();
        var colunas = tabela.Elements<D.TableGrid>().First().Elements<D.GridColumn>().Count();
        var linhas = tabela.Elements<D.TableRow>().ToList();

        // 3 colunas (Item/Qtd/Preco) e 3 linhas (cabecalho + 2) — o fixture.
        Assert.Equal(3, colunas);
        Assert.Equal(3, linhas.Count);
        Assert.All(linhas, l => Assert.Equal(3, l.Elements<D.TableCell>().Count()));

        var textos = tabela.Descendants<D.Text>().Select(t => t.Text ?? string.Empty).ToList();
        Assert.Contains("Parafuso", textos);
        Assert.Contains("120", textos);
        Assert.Contains("0,45", textos);
    }

    // --- apoio ---------------------------------------------------------------

    /// <summary>Pdf real do corpus pelo caminho de producao, sem atalho.</summary>
    private static LayoutDocument BuildFromCorpus(string arquivo) =>
        new LayoutEngine().Build(AnalysisTestSupport.Analyze(arquivo));

    private string TempPptx()
    {
        var path = Path.Combine(Path.GetTempPath(), $"s23a-{Guid.NewGuid():N}.pptx");
        _temporarios.Add(path);
        return path;
    }

    private static List<SlidePart> SlideParts(PresentationDocument doc)
    {
        var presPart = doc.PresentationPart!;
        return presPart.Presentation.SlideIdList!.Elements<P.SlideId>()
            .Select(id => (SlidePart)presPart.GetPartById(id.RelationshipId!))
            .ToList();
    }

    private static IReadOnlyList<string> TodosOsTextos(PresentationDocument doc) =>
        SlideParts(doc)
            .SelectMany(s => s.Slide.Descendants<D.Text>())
            .Select(t => t.Text ?? string.Empty)
            .ToList();

    /// <summary>Bytes do PNG que o slide usa como fundo, resolvidos pelo relacionamento.</summary>
    private static byte[] BytesDoFundo(SlidePart slidePart)
    {
        var background = slidePart.Slide.CommonSlideData?.Background;
        Assert.NotNull(background);

        var blip = background!.Descendants<D.Blip>().FirstOrDefault();
        Assert.NotNull(blip);
        Assert.False(string.IsNullOrEmpty(blip!.Embed?.Value), "o Blip do fundo ficou sem relacionamento.");

        var part = (ImagePart)slidePart.GetPartById(blip.Embed!);
        using var stream = part.GetStream();
        using var memoria = new MemoryStream();
        stream.CopyTo(memoria);
        return memoria.ToArray();
    }

    /// <summary>Ha algum pixel escuro? Varre de 3 em 3 px e para no primeiro.</summary>
    /// <remarks>
    /// <b>Existe porque decodificar nao prova desenho.</b> Um PNG branco do
    /// tamanho certo passa em qualquer assercao de dimensao. A varredura e
    /// amostrada de proposito: a pagina a 150 dpi tem ~2,2 M pixels, e o custo de
    /// ler todos nao compra nada — o primeiro pixel escuro ja responde.
    /// </remarks>
    private static bool TemTinta(SKBitmap bitmap)
    {
        var pixels = bitmap.GetPixels(out _);

        for (var y = 0; y < bitmap.Height; y += 3)
        {
            var linha = y * bitmap.RowBytes;
            for (var x = 0; x < bitmap.Width; x += 3)
            {
                var offset = linha + (x * 4);
                var b = Marshal.ReadByte(pixels, offset);
                var g = Marshal.ReadByte(pixels, offset + 1);
                var r = Marshal.ReadByte(pixels, offset + 2);

                if (r < 128 && g < 128 && b < 128)
                {
                    return true;
                }
            }
        }

        return false;
    }

    public void Dispose()
    {
        foreach (var path in _temporarios)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (IOException)
            {
                // Temporario preso: nao e motivo para derrubar o teste.
            }
        }
    }

    /// <summary>Fonte de pagina que <b>registra</b> se alguem perguntou por ela.</summary>
    private sealed class FakePageImageSource : IPageImageSource
    {
        public bool Perguntado { get; private set; }

        public bool TryGetPageImage(int pageIndex, out LayoutPageImage image)
        {
            Perguntado = true;
            image = null!;
            return false;
        }
    }
}
