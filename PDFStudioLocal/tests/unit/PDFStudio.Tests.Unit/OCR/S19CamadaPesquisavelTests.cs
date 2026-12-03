using System.Text;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.OCR;
using PDFStudio.Tests.Unit.Support;
using SkiaSharp;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.Unit.OCR;

/// <summary>
/// Rende o "scan" e roda o OCR <b>uma vez</b> para os testes da camada.
/// </summary>
/// <remarks>
/// <b>Por que uma fixture.</b> Tres testes precisam do mesmo scan reconhecido.
/// Cada passada sao alguns segundos de CPU dentro de um processo de teste que
/// roda a suite inteira em paralelo — e a CPU que sobra e o que o teste de
/// orcamento da S06 tem para trabalhar. Os testes continuam independentes nas
/// assercoes; so a entrada e compartilhada.
/// </remarks>
public sealed class ScanFixture : IDisposable
{
    public const int LarguraBitmap = 600;
    public const int AlturaBitmap = 800;

    /// <summary>A pagina em pontos: a imagem e desenhada cobrindo ela inteira.</summary>
    public const double LarguraPaginaPt = 300;
    public const double AlturaPaginaPt = 400;

    private static readonly string[] Linhas =
    [
        "RELATORIO DE AUDITORIA",
        "As demonstracoes financeiras",
        "foram revisadas sem ressalvas.",
    ];

    public ScanFixture()
    {
        Diretorio = Path.Combine(
            Path.GetTempPath(),
            "pdfstudio-s19-scan-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Diretorio);

        using var bitmap = Desenhar();
        using var imagem = SKImage.FromBitmap(bitmap);
        using var dados = imagem.Encode(SKEncodedImageFormat.Jpeg, 92);

        var bytes = SyntheticPdf.Build(
            dados.ToArray(),
            SyntheticPdf.JpegDict(LarguraBitmap, AlturaBitmap),
            $"q {LarguraPaginaPt.ToString(System.Globalization.CultureInfo.InvariantCulture)} 0 0 " +
            $"{AlturaPaginaPt.ToString(System.Globalization.CultureInfo.InvariantCulture)} 0 0 cm /Im1 Do Q");

        CaminhoScan = Path.Combine(Diretorio, "scan.pdf");
        File.WriteAllBytes(CaminhoScan, bytes);

        Resultado = OcrTestSupport.MotorPadrao.Recognize(bitmap, pageIndex: 0);
    }

    public string Diretorio { get; }

    /// <summary>PDF de uma pagina com <b>so</b> a imagem JPEG: nenhum texto.</summary>
    public string CaminhoScan { get; }

    public OcrPage Resultado { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Diretorio, recursive: true);
        }
        catch (IOException)
        {
            // Diretorio temporario preso por handle de leitor: nao invalida o teste.
        }
    }

    private static SKBitmap Desenhar()
    {
        var linhas = new List<TestPageFactory.Linha>();
        var y = 120f;
        foreach (var texto in Linhas)
        {
            linhas.Add(new TestPageFactory.Linha(texto, 60f, y, 34f));
            y += 60f;
        }

        return TestPageFactory.Renderizar(LarguraBitmap, AlturaBitmap, linhas);
    }
}

/// <summary>
/// A camada de texto invisivel (<c>Tr 3</c>) sobre um PDF escaneado.
/// </summary>
/// <remarks>
/// <b>O "scan" aqui e um JPEG de verdade.</b> A pagina sintetica e renderizada,
/// comprimida em JPEG e embutida num PDF sem nenhum texto. Se o teste usasse um
/// PDF que ja tivesse texto, "a busca achou" nao provaria nada — o texto ja
/// estava la.
/// </remarks>
[Collection(OcrCollection.Name)]
public sealed class S19CamadaPesquisavelTests : IClassFixture<ScanFixture>, IDisposable
{
    private readonly ScanFixture _scan;

    private readonly string _diretorio = Path.Combine(
        Path.GetTempPath(),
        "pdfstudio-s19-" + Guid.NewGuid().ToString("N")[..8]);

    public S19CamadaPesquisavelTests(ScanFixture scan)
    {
        _scan = scan;
        Directory.CreateDirectory(_diretorio);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_diretorio, recursive: true);
        }
        catch (IOException)
        {
            // Diretorio temporario preso por handle de leitor: nao invalida o teste.
        }
    }

    [Fact]
    public void ScanSemTexto_FicaPesquisavelDepoisDaCamada()
    {
        var camada = Camada();
        var salvo = Aplicar(camada);

        var texto = ExtrairTexto(salvo);
        foreach (var esperado in new[] { "RELATORIO", "demonstracoes", "ressalvas" })
        {
            Assert.Contains(esperado, texto, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void CamadaFicaSobreOTexto_InverteOYDosPixelsParaPontos()
    {
        var camada = Camada();

        Assert.True(
            camada.Lines.Count >= 3,
            $"O scan de teste tem 3 linhas; a camada devolveu {camada.Lines.Count}.");

        // As linhas foram desenhadas entre 120 e 240 px num bitmap de 800 px de
        // altura: na pagina de 400 pt elas teem de cair na METADE DE CIMA. Sem a
        // inversao do Y (pixels descem, pontos sobem) a camada nasce no pe da
        // pagina — e como o texto e invisivel, "a busca achou" continuaria
        // verde com o destaque apontando para o lugar errado.
        foreach (var linha in camada.Lines)
        {
            Assert.True(
                linha.BaselineY > ScanFixture.AlturaPaginaPt / 2.0,
                $"Baseline {linha.BaselineY:F1} pt: a linha '{linha.Text}' caiu na metade de " +
                $"baixo da pagina de {ScanFixture.AlturaPaginaPt} pt.");
        }

        // A ordem de leitura se mantem: a primeira linha fica acima da ultima.
        Assert.True(
            camada.Lines[0].BaselineY > camada.Lines[^1].BaselineY,
            $"Primeira linha em {camada.Lines[0].BaselineY:F1} pt, ultima em " +
            $"{camada.Lines[^1].BaselineY:F1} pt: a ordem vertical se inverteu.");
    }

    [Theory]
    [InlineData("IIIIII", "MMMMMM", 49.98)]
    [InlineData("漢漢漢漢漢漢", "世界天地文字", 30.0)]
    public void ASelecaoTemALarguraDaLinhaMesmoDepoisDeOutraEscala(string primeira, string segunda, double segundaLargura)
    {
        var page = new SearchablePageText(0, [
            new(18, 100, 92, 10, primeira),
            new(27, 70, segundaLargura, 10, segunda)
        ]);
        using var pdf = PdfDocument.Open(Aplicar(page));
        var letras = pdf.GetPage(1).Letters;
        foreach (var (y, x, width) in new[] { (100d, 18d, 92d), (70d, 27d, segundaLargura) })
        {
            var linha = letras.Where(l => Math.Abs(l.StartBaseLine.Y - y) < 0.01).ToArray();
            Assert.Equal(6, linha.Length);
            Assert.InRange(linha[0].StartBaseLine.X, x - 0.01, x + 0.01);
            Assert.InRange(linha[^1].EndBaseLine.X, x + width - 0.03, x + width + 0.03);
        }
    }

    [Fact]
    public void CamadaNaoReescreveOPdf_PrefixoByteIdentico()
    {
        var salvo = Aplicar(Camada());

        var original = File.ReadAllBytes(_scan.CaminhoScan);
        var depois = File.ReadAllBytes(salvo);
        Assert.True(
            depois.Length > original.Length,
            "A atualizacao incremental tem de ANEXAR; o arquivo nao pode encolher.");
        Assert.True(
            depois.AsSpan(0, original.Length).SequenceEqual(original),
            "O prefixo do arquivo original mudou: o PDF foi reescrito, nao atualizado.");
    }

    [Fact]
    public void TextoDaCamadaEInvisivel_Tr3()
    {
        var salvo = Aplicar(Camada());

        // O jeito de provar que e invisivel e ler o content stream novo: se
        // fosse visivel, o modo de renderizacao seria 0 (ou estaria ausente).
        var bruto = Encoding.Latin1.GetString(File.ReadAllBytes(salvo));
        Assert.Contains("3 Tr", bruto, StringComparison.Ordinal);
        Assert.Contains("/BaseFont /Helvetica", bruto, StringComparison.Ordinal);
    }

    [Fact]
    public void NenhumaPaginaComTexto_RecusaComMotivo()
    {
        var writer = new IncrementalPatchWriter();

        var ex = Assert.Throws<ArgumentException>(() =>
            writer.ApplySearchableLayer(
                _scan.CaminhoScan,
                Path.Combine(_diretorio, "vazio.pdf"),
                [new SearchablePageText(0, [])]));

        Assert.Contains("camada vazia", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------- apoio -----

    private SearchablePageText Camada()
    {
        Assert.True(_scan.Resultado.HasText, "O OCR nao achou texto no scan de teste.");
        return SearchableTextLayerBuilder.FromOcr(
            _scan.Resultado, ScanFixture.LarguraPaginaPt, ScanFixture.AlturaPaginaPt);
    }

    private string Aplicar(SearchablePageText camada)
    {
        var destino = Path.Combine(_diretorio, "com-camada.pdf");
        new IncrementalPatchWriter().ApplySearchableLayer(_scan.CaminhoScan, destino, [camada]);
        return destino;
    }

    private static string ExtrairTexto(string caminho)
    {
        using var documento = PdfDocument.Open(caminho);
        var sb = new StringBuilder();
        foreach (var pagina in documento.GetPages())
        {
            foreach (var palavra in pagina.GetWords())
            {
                sb.Append(palavra.Text).Append(' ');
            }
        }

        return sb.ToString();
    }
}
