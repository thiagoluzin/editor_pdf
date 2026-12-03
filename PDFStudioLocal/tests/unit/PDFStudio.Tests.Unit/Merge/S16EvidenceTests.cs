using System.Text;
using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Merge;
using PDFStudio.Tests.Unit.Analysis;
using PDFStudio.Tests.Unit.Editing;
using SkiaSharp;
using UglyToad.PdfPig;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Merge;

/// <summary>
/// S16 — evidência do merge em arquivos de verdade, com qpdf de verdade.
/// </summary>
public class S16EvidenceTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly string _dir;

    public S16EvidenceTests(ITestOutputHelper output)
    {
        _output = output;
        _dir = Path.Combine(Path.GetTempPath(), $"s16-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Temporário: não derruba a suíte.
        }
    }

    private MergePipeline Pipeline() => new(new QpdfTool());

    private string Criar(string nome, byte[] bytes)
    {
        var path = Path.Combine(_dir, nome);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private string Saida(string nome) => Path.Combine(_dir, nome);

    private static string Corpus(string nome) => AnalysisTestSupport.CorpusPath(nome);

    private static IReadOnlyList<string> Textos(string pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return Enumerable.Range(1, document.NumberOfPages)
            .Select(p => document.GetPage(p).Text.Replace("\r", " ").Replace("\n", " "))
            .ToList();
    }

    // ==================================================================
    //  DoD: PDF + JPG + PNG + TXT → um PDF com as páginas na ordem
    // ==================================================================

    [Fact]
    public async Task Merge_de_pdf_imagem_e_txt_respeita_a_ordem_da_lista()
    {
        var png = Criar("vermelho.png", S16Fixtures.SolidPng(600, 400, SKColors.Red));
        var jpg = Criar("azul.jpg", S16Fixtures.Jpeg(600, 400, SKColors.CornflowerBlue));
        var txt = Criar("nota.txt", Encoding.UTF8.GetBytes("Linha um\nLinha dois\n"));

        var items = new[]
        {
            new MergeItem { Path = Corpus("sample-02-texto-3paginas.pdf"), Kind = MergeItemKind.Pdf },
            new MergeItem { Path = png, Kind = MergeItemKind.Image },
            new MergeItem { Path = jpg, Kind = MergeItemKind.Image },
            new MergeItem { Path = txt, Kind = MergeItemKind.Text },
        };

        var saida = Saida("final.pdf");
        var report = await Pipeline().RunAsync(items, saida, MergeOptions.A4);

        _output.WriteLine(report.ToDisplayText());

        Assert.False(report.HasFailures, report.ToDisplayText());
        Assert.Equal(6, report.PageCount); // 3 do PDF + 1 PNG + 1 JPG + 1 TXT

        var textos = Textos(saida);
        for (var i = 0; i < textos.Count; i++)
        {
            _output.WriteLine($"  pagina {i + 1}: {textos[i]}");
        }

        // Ordem: as tres paginas do PDF vem primeiro e na sua ordem interna.
        Assert.Contains("Pagina 1 de 3", textos[0], StringComparison.Ordinal);
        Assert.Contains("Pagina 2 de 3", textos[1], StringComparison.Ordinal);
        Assert.Contains("Pagina 3 de 3", textos[2], StringComparison.Ordinal);

        // O TXT e o ultimo da lista: tem de ser a ultima pagina.
        Assert.Contains("Linha um", textos[5], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Inverter_a_lista_inverte_a_ordem_no_resultado()
    {
        var txt = Criar("nota.txt", Encoding.UTF8.GetBytes("PRIMEIRO\n"));

        // TXT antes do PDF de 3 paginas.
        var items = new[]
        {
            new MergeItem { Path = txt, Kind = MergeItemKind.Text },
            new MergeItem { Path = Corpus("sample-02-texto-3paginas.pdf"), Kind = MergeItemKind.Pdf },
        };

        var saida = Saida("invertido.pdf");
        var report = await Pipeline().RunAsync(items, saida, MergeOptions.A4);

        Assert.False(report.HasFailures, report.ToDisplayText());
        Assert.Equal(4, report.PageCount);

        var textos = Textos(saida);

        // Agora o texto do TXT e a PRIMEIRA pagina.
        Assert.Contains("PRIMEIRO", textos[0], StringComparison.Ordinal);
        Assert.Contains("Pagina 1 de 3", textos[1], StringComparison.Ordinal);
    }

    // ==================================================================
    //  DoD complementar
    // ==================================================================

    [Fact]
    public async Task Nome_de_arquivo_hostil_nao_vira_flag_do_qpdf()
    {
        // "--output=x.pdf" comecando com '-' e o caso classico de injecao de
        // argumento. "nota & espaco.pdf" e o caso de caminho com caracteres.
        var hostil = Criar("--output=invasor.pdf", S16Fixtures.SolidPng(300, 200, SKColors.Green));
        var comEspaco = Criar("nota & espaco.pdf", S16Fixtures.SolidPng(300, 200, SKColors.Blue));

        var items = new[]
        {
            new MergeItem { Path = hostil, Kind = MergeItemKind.Image },
            new MergeItem { Path = comEspaco, Kind = MergeItemKind.Image },
        };

        var saida = Saida("hostil.pdf");
        var report = await Pipeline().RunAsync(items, saida, MergeOptions.A4);

        _output.WriteLine(report.ToDisplayText());

        Assert.False(report.HasFailures, report.ToDisplayText());
        Assert.Equal(2, report.PageCount);

        // Se o nome virasse flag, o qpdf teria escrito em outro lugar.
        Assert.True(File.Exists(saida));
    }

    [Fact]
    public async Task Foto_com_exif_orientation_6_sai_girada()
    {
        // 64x32 (deitada) com orientation 6: girada 90° vira 32x64 (em pe).
        var girada = Criar("celular.jpg", S16Fixtures.JpegWithExif(6, 64, 32));
        var reta = Criar("reta.jpg", S16Fixtures.JpegWithExif(1, 64, 32));

        var saidaGirada = Saida("girada.pdf");
        var saidaReta = Saida("reta.pdf");

        await Pipeline().RunAsync(
            [new MergeItem { Path = girada, Kind = MergeItemKind.Image }],
            saidaGirada, MergeOptions.A4);
        await Pipeline().RunAsync(
            [new MergeItem { Path = reta, Kind = MergeItemKind.Image }],
            saidaReta, MergeOptions.A4);

        using var bmpGirada = EvidenceSupport.Render(saidaGirada);
        using var bmpReta = EvidenceSupport.Render(saidaReta);

        EvidenceSupport.SavePng(bmpGirada, Saida("evidencia-girada.png"));
        EvidenceSupport.SavePng(bmpReta, Saida("evidencia-reta.png"));

        var caixaGirada = CaixaDaTinta(bmpGirada);
        var caixaReta = CaixaDaTinta(bmpReta);

        _output.WriteLine($"com EXIF 6: {caixaGirada.w}x{caixaGirada.h}  |  sem EXIF: {caixaReta.w}x{caixaReta.h}");

        // CONTROLE POSITIVO: sem EXIF a imagem continua deitada (mais larga
        // que alta). E o que prova que a medição enxerga a orientação.
        Assert.True(caixaReta.w > caixaReta.h,
            $"controle falhou: sem EXIF a mancha saiu {caixaReta.w}x{caixaReta.h} (deveria ser deitada)");

        // ALVO: com orientation 6 a mancha fica em pé (mais alta que larga).
        Assert.True(caixaGirada.h > caixaGirada.w,
            $"a orientação EXIF não foi aplicada: a mancha saiu {caixaGirada.w}x{caixaGirada.h}");
    }

    /// <summary>
    /// Caixa (largura, altura) dos pixels que não são brancos.
    /// </summary>
    /// <remarks>
    /// O tamanho da <b>página</b> é sempre A4 — medir
    /// <c>GetPage(1).Width</c> não diz nada sobre a imagem. O que diz é a
    /// mancha de tinta: com a foto girada ela fica alta e estreita; sem
    /// girar, larga e baixa.
    /// </remarks>
    private static (int w, int h) CaixaDaTinta(SKBitmap bmp)
    {
        var minX = bmp.Width;
        var minY = bmp.Height;
        var maxX = -1;
        var maxY = -1;

        for (var y = 0; y < bmp.Height; y++)
        {
            for (var x = 0; x < bmp.Width; x++)
            {
                var p = bmp.GetPixel(x, y);
                if (p.Red > 240 && p.Green > 240 && p.Blue > 240)
                {
                    continue;
                }

                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }

        return maxX < 0 ? (0, 0) : (maxX - minX + 1, maxY - minY + 1);
    }

    [Fact]
    public async Task Png_transparente_vira_fundo_branco_e_nao_preto()
    {
        // CONTROLE POSITIVO no mesmo ponto: um PNG preto opaco tem de sair
        // preto. Sem ele, "nao achou preto" valeria para qualquer coisa.
        var transparente = Criar("transp.png", S16Fixtures.FullyTransparentPng(400, 400));
        var preto = Criar("preto.png", S16Fixtures.SolidPng(400, 400, SKColors.Black));

        var saidaTransp = Saida("transp.pdf");
        var saidaPreto = Saida("preto.pdf");

        await Pipeline().RunAsync(
            [new MergeItem { Path = transparente, Kind = MergeItemKind.Image }],
            saidaTransp, MergeOptions.A4);

        await Pipeline().RunAsync(
            [new MergeItem { Path = preto, Kind = MergeItemKind.Image }],
            saidaPreto, MergeOptions.A4);

        using var claro = EvidenceSupport.Render(saidaTransp);
        using var escuro = EvidenceSupport.Render(saidaPreto);

        var meioClaro = claro.GetPixel(claro.Width / 2, claro.Height / 2);
        var meioEscuro = escuro.GetPixel(escuro.Width / 2, escuro.Height / 2);

        _output.WriteLine($"transparente -> {meioClaro}   preto -> {meioEscuro}");

        // Controle: o preto opaco rende preto.
        Assert.True(meioEscuro.Red < 60 && meioEscuro.Green < 60 && meioEscuro.Blue < 60,
            $"controle positivo falhou: o PNG preto rendeu {meioEscuro}");

        // Alvo: o transparente rende branco, nao preto (armadilha 12).
        Assert.True(meioClaro.Red > 200 && meioClaro.Green > 200 && meioClaro.Blue > 200,
            $"o fundo saiu {meioClaro}; o alfa nao foi composto sobre branco");
    }

    [Fact]
    public async Task Rotacao_de_90_graus_e_preservada_no_merge()
    {
        var rotacionado = Corpus("sample-03-rotacionado-90.pdf");
        var normal = Corpus("sample-01-texto-1pagina.pdf");

        var items = new[]
        {
            new MergeItem { Path = normal, Kind = MergeItemKind.Pdf },
            new MergeItem { Path = rotacionado, Kind = MergeItemKind.Pdf },
        };

        var saida = Saida("rotacao.pdf");
        var report = await Pipeline().RunAsync(items, saida, MergeOptions.A4);

        Assert.False(report.HasFailures, report.ToDisplayText());
        Assert.Equal(2, report.PageCount);

        var tree = IncrementalPatchWriter.ReadPageTree(saida);
        var primeira = tree.EffectiveRotation(tree.PageOrder[0]);
        var segunda = tree.EffectiveRotation(tree.PageOrder[1]);

        _output.WriteLine($"pagina 1 (sem rotacao): {primeira}  pagina 2 (rotacionada): {segunda}");

        // Armadilha 6: misturar scan girado com PDF de Word e o caso normal.
        Assert.Equal(0, primeira);
        Assert.Equal(90, segunda);
    }

    [Fact]
    public async Task Pdf_criptografado_aparece_no_relatorio_e_nao_corta_pagina_em_silencio()
    {
        var protegido = Corpus("sample-04-protegido.pdf");
        var normal = Corpus("sample-02-texto-3paginas.pdf");

        var items = new[]
        {
            new MergeItem { Path = normal, Kind = MergeItemKind.Pdf },
            new MergeItem { Path = protegido, Kind = MergeItemKind.Pdf },
        };

        var saida = Saida("com-protegido.pdf");
        var report = await Pipeline().RunAsync(items, saida, MergeOptions.A4);

        _output.WriteLine(report.ToDisplayText());

        // Armadilha 7: o item falha, mas o lote continua.
        Assert.Single(report.Failed);
        Assert.Contains("senha", report.Failed[0].FailureReason!, StringComparison.OrdinalIgnoreCase);

        // E o PDF final sai com as paginas que deram — sem buraco escondido.
        Assert.Equal(3, report.PageCount);
    }

    [Fact]
    public async Task Id_do_resultado_e_diferente_do_id_das_entradas()
    {
        var saida = Saida("id.pdf");
        var entrada = Corpus("sample-02-texto-3paginas.pdf");

        await Pipeline().RunAsync(
            [new MergeItem { Path = entrada, Kind = MergeItemKind.Pdf }],
            saida, MergeOptions.A4);

        var idEntrada = PdfTrailerProbe.Probe(entrada).Id;
        var idSaida = PdfTrailerProbe.Probe(saida).Id;

        _output.WriteLine($"entrada: {idEntrada ?? "(nenhum)"}   saida: {idSaida ?? "(nenhum)"}");

        // Armadilha 9: reaproveitar /ID causa problema em leitor com cache.
        Assert.NotNull(idSaida);
        Assert.NotEqual(idEntrada, idSaida);
    }

    [Fact]
    public async Task Cancelar_deixa_zero_tmp_para_tras()
    {
        var png = Criar("a.png", S16Fixtures.SolidPng(300, 200, SKColors.Gray));
        var saida = Saida("cancelado.pdf");

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var report = await Pipeline().RunAsync(
            [new MergeItem { Path = png, Kind = MergeItemKind.Image }],
            saida, MergeOptions.A4, null, cts.Token);

        Assert.True(report.Canceled);
        Assert.Null(report.OutputPath);

        // Armadilha 26: .tmp esquecido e indistinguivel de PDF pela metade.
        Assert.False(File.Exists(saida));
        Assert.False(File.Exists(saida + ".tmp"));
    }

    [Fact]
    public void ArchiveKeepsNativePixelsWhenTiffOmitsPhysicalResolution()
    {
        var source = Criar("sem-resolucao.tif", S16Fixtures.MultiPageTiff(2, 60, 35));
        var output = Saida("sem-resolucao.pdf");
        ArchivalScanDocument.Write(source, output, default);
        using var doc = UglyToad.PdfPig.PdfDocument.Open(output);
        Assert.Equal(2, doc.NumberOfPages);
        foreach (var page in doc.GetPages())
        {
            Assert.Equal(ImagePageLayout.A4WidthPt, page.Width, 2);
            Assert.Equal(ImagePageLayout.A4HeightPt, page.Height, 2);
            var image = Assert.Single(page.GetImages());
            Assert.Equal((60, 35), (image.WidthInSamples, image.HeightInSamples));
            Assert.Equal(60d / 35, image.BoundingBox.Width / image.BoundingBox.Height, 3);
        }
    }

    [Fact]
    public async Task Tiff_multipagina_grava_todas_as_paginas()
    {
        var tiff = Criar("multi.tiff", S16Fixtures.MultiPageTiff(3, 64, 64));

        var items = new[] { new MergeItem { Path = tiff, Kind = MergeItemKind.Image } };
        var report = await Pipeline().RunAsync(items, Saida("tiff.pdf"), MergeOptions.A4);

        _output.WriteLine(report.ToDisplayText());

        Assert.Empty(report.Failed);
        using var doc = UglyToad.PdfPig.PdfDocument.Open(Saida("tiff.pdf"));
        Assert.Equal(3, doc.NumberOfPages);
    }

    [Fact]
    public async Task Item_office_falha_sem_derruabar_o_lote()
    {
        var docx = Criar("relatorio.docx", Encoding.UTF8.GetBytes("PK\x03\x04 falso"));
        var png = Criar("ok.png", S16Fixtures.SolidPng(300, 200, SKColors.Orange));

        var items = new[]
        {
            new MergeItem { Path = png, Kind = MergeItemKind.Image },
            new MergeItem { Path = docx, Kind = MergeItemKind.Office },
        };

        var saida = Saida("com-office.pdf");
        var report = await Pipeline().RunAsync(items, saida, MergeOptions.A4);

        _output.WriteLine(report.ToDisplayText());

        Assert.Single(report.Failed);
        Assert.Equal(1, report.PageCount);
        Assert.True(File.Exists(saida));
    }
}
