using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.ScannedEdit;
using PDFStudio.Tests.Unit.OCR;
using PDFStudio.Tests.Unit.Support;
using SkiaSharp;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.Unit.ScannedEdit;

/// <summary>
/// S20 — gravação: imagem nova e camada nova no <b>mesmo</b> incremental update.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que a comparação por pixel no arquivo, e não só no bitmap.</b> A edição
/// em memória pode estar perfeita e a gravação estragar tudo: um <c>/Length</c>
/// errado desalinha a imagem, um <c>/Contents</c> mal montado perde a camada, um
/// xref errado deixa o arquivo abrindo na versão antiga. Estes testes leem o PDF
/// salvo de volta — com o mesmo caminho de decodificação para o "antes" e para o
/// "depois" — e comparam.
/// </para>
/// <para>
/// <b>A imagem de teste é sem perda.</b> O PNG vira <c>/FlateDecode</c> com os
/// mesmos bytes de amostra, então "resto da imagem intacto" é igualdade exata de
/// pixel, não "parecido". Com JPEG no meio, a recompressão mudaria a imagem
/// inteira e a prova teria de virar tolerância.
/// </para>
/// <para>
/// <b>A prova da camada é a contagem de palavras.</b> O texto que o leitor extrai
/// da página vem exatamente dos content streams referenciados pelo
/// <c>/Contents</c>: se a camada antiga continuasse lá, o valor antigo apareceria
/// na contagem. Contar bytes no arquivo não serviria — o objeto órfão da camada
/// antiga <i>continua</i> no arquivo (apagá-lo exigiria reescrevê-lo), e é
/// justamente por isso que a prova tem de ser sobre o que a página desenha.
/// </para>
/// </remarks>
public sealed class S20GravacaoTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("s20-gravacao-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // Temporario preso por handle de leitor: nao invalida o teste.
        }
    }

    [Fact]
    public void GravaImagemNova_PrefixoByteIdentico_EIgualForaDaRegiao()
    {
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var origem = Path.Combine(_dir, "scan.pdf");
        S20Support.EscreverPdf(scan, origem);
        var bytesOriginais = S20Support.Bytes(origem);

        var linha = LinhaDoValor(scan);
        var regiao = S20Support.Regiao(linha);
        using var resultado = ScannedRegionEditor.Edit(scan, regiao, "R$ 750,00");
        var patch = S20Support.Patch(regiao, resultado, linha);

        var salvo = Path.Combine(_dir, "editado.pdf");
        new IncrementalPatchWriter().ApplyScannedEdit(origem, salvo, [patch]);

        var bytesSalvos = S20Support.Bytes(salvo);

        // Regra de ouro do contrato: o arquivo nao e reescrito, e sim acrescentado.
        Assert.True(bytesSalvos.Length > bytesOriginais.Length);
        Assert.True(
            bytesSalvos.Take(bytesOriginais.Length).SequenceEqual(bytesOriginais),
            "O prefixo do arquivo mudou: a gravacao nao foi incremental.");

        using var antes = S20Support.LerImagem(origem);
        using var depois = S20Support.LerImagem(salvo);

        var area = regiao.Bounds;
        var comMargem = (area.X - 3, area.Y - 3, area.Width + 6, area.Height + 6);
        Assert.Equal(0, S20Support.DiferencasFora(antes, depois, comMargem));

        var mudados = 0;
        for (var y = area.Y; y < area.Y + area.Height; y++)
        {
            for (var x = area.X; x < area.X + area.Width; x++)
            {
                if (antes.GetPixel(x, y) != depois.GetPixel(x, y))
                {
                    mudados++;
                }
            }
        }

        Assert.True(mudados > 500, $"So {mudados} pixels mudaram dentro da regiao no PDF salvo.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReplacingOcrPreservesVisibleContentAddedToTheSameStream(bool inside)
    {
        var source = Path.Combine(_dir, "pagina.pdf");
        var output = Path.Combine(_dir, "reconhecida.pdf");
        var line = new SearchableTextLine(30, 200, 100, 14, "escaneado");
        var stream = System.Text.Encoding.Latin1.GetString(SearchableTextLayerBuilder.BuildContentStream([line], "F1"));
        const string visible = "BT /F1 14 Tf 0 Tr 30 320 Td (ORIGINAL) Tj ET\n";
        var mixed = inside ? stream.Insert(stream.LastIndexOf("Q\n", StringComparison.Ordinal), visible) : stream + visible;
        File.WriteAllBytes(source, SyntheticPdf.BuildWithImageAndText([128, 128, 128], SyntheticPdf.RawRgbDict(1, 1), mixed));
        new IncrementalPatchWriter().ApplySearchableLayer(source, output, [new(0, [line with { Text = "adicionado" }])]);
        var words = Palavras(output);
        Assert.Contains("ORIGINAL", words);
        Assert.Contains("adicionado", words);
        Assert.DoesNotContain("escaneado", words);
        var renderer = new PDFStudio.Rendering.PdfiumDocumentService();
        using var before = renderer.Open(source);
        using var after = renderer.Open(output);
        using var originalPixels = before.RenderPage(0, 1);
        using var savedPixels = after.RenderPage(0, 1);
        Assert.True(originalPixels.GetPixelSpan().SequenceEqual(savedPixels.GetPixelSpan()));
    }

    [Theory]
    [InlineData("R$ 750,00")]
    [InlineData("")]
    public void CamadaPesquisavel_TrocaOTexto_ENaoDeixaOAntigo(string novoTexto)
    {
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var origem = Path.Combine(_dir, "scan.pdf");
        S20Support.EscreverPdf(scan, origem);
        var linha = LinhaDoValor(scan);

        // A pagina ja tinha passado pelo OCR (S19) antes da edicao: e o caso
        // real — o usuario roda o OCR, ve o texto, e corrige um valor.
        var comCamada = Path.Combine(_dir, "com-camada.pdf");
        var layer = SearchableTextLayerBuilder.FromOcr(
            S20Support.Pagina(linha), S20Support.LarguraPaginaPt, S20Support.AlturaPaginaPt);
        var writer = new IncrementalPatchWriter();
        writer.ApplySearchableLayer(origem, comCamada, [layer]);
        var reconhecidoDeNovo = Path.Combine(_dir, "ocr-repetido.pdf");
        writer.ApplySearchableLayer(comCamada, reconhecidoDeNovo, [layer]);

        Assert.Equal(["R$", "500,00"], Palavras(comCamada));
        Assert.Equal(["R$", "500,00"], Palavras(reconhecidoDeNovo));

        var regiao = S20Support.Regiao(linha);
        using var resultado = ScannedRegionEditor.Edit(scan, regiao, novoTexto);
        var patch = S20Support.Patch(regiao, resultado, linha);

        var salvo = Path.Combine(_dir, "editado.pdf");
        writer.ApplyScannedEdit(reconhecidoDeNovo, salvo, [patch]);

        // Uma vez cada: a camada antiga saiu do /Contents. Se as duas ficassem,
        // "500,00" apareceria e a busca acharia os dois valores.
        if (novoTexto.Length > 0) Assert.Equal(["R$", "750,00"], Palavras(salvo));
        else Assert.Empty(Palavras(salvo));
    }

    [Fact]
    public void DuasRegioesNaMesmaPagina_GeramUmaCamadaSo()
    {
        using var scan = S20Support.Desenhar([LinhaValor(), LinhaTotal()]);
        var origem = Path.Combine(_dir, "scan.pdf");
        S20Support.EscreverPdf(scan, origem);

        var valor = LinhaDoValor(scan);
        var total = LinhaDoTotal(scan);
        var pagina = S20Support.Pagina(valor, total);

        var regiaoValor = S20Support.Regiao(valor);
        using var edicaoValor = ScannedRegionEditor.Edit(scan, regiaoValor, "R$ 750,00");

        // A segunda edicao parte da imagem ja editada: e o que a interface faz.
        var regiaoTotal = S20Support.Regiao(total);
        using var edicaoTotal = ScannedRegionEditor.Edit(
            edicaoValor.Image, regiaoTotal, "TOTAL 950,00");

        var patch = ScannedEditWriter.BuildPagePatch(
            pagina,
            [
                new ScannedRegionOutcome(regiaoValor, edicaoValor),
                new ScannedRegionOutcome(regiaoTotal, edicaoTotal),
            ],
            S20Support.LarguraPaginaPt,
            S20Support.AlturaPaginaPt);

        var salvo = Path.Combine(_dir, "editado.pdf");
        new IncrementalPatchWriter().ApplyScannedEdit(origem, salvo, [patch]);

        // Cada valor novo aparece UMA vez. Duas camadas na pagina fariam o
        // texto aparecer duas vezes — e a busca acharia o mesmo numero em dois
        // lugares que nao existem.
        var palavras = Palavras(salvo);
        Assert.Equal(1, palavras.Count(p => p == "750,00"));
        Assert.Equal(1, palavras.Count(p => p == "950,00"));
        Assert.DoesNotContain("500,00", palavras, StringComparer.Ordinal);
        Assert.DoesNotContain("900,00", palavras, StringComparer.Ordinal);
    }

    [Fact]
    public void SemCamada_SoTrocaAImagem_E_NaoAcrescentaFonte()
    {
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var origem = Path.Combine(_dir, "scan.pdf");
        S20Support.EscreverPdf(scan, origem);

        var linha = LinhaDoValor(scan);
        var regiao = S20Support.Regiao(linha);
        using var resultado = ScannedRegionEditor.Edit(scan, regiao, "R$ 750,00");
        var patch = S20Support.Patch(regiao, resultado, linha, updateLayer: false);

        Assert.Null(patch.Layer);

        var salvo = Path.Combine(_dir, "editado.pdf");
        new IncrementalPatchWriter().ApplyScannedEdit(origem, salvo, [patch]);

        // Sem camada pedida, a pagina continua sem texto nenhum e o arquivo nao
        // ganha o objeto de fonte que so a camada usa.
        Assert.Empty(Palavras(salvo));
        Assert.DoesNotContain(
            "Helvetica", System.Text.Encoding.Latin1.GetString(S20Support.Bytes(salvo)), StringComparison.Ordinal);
    }

    [Fact]
    public void RecusaListaVazia()
    {
        var origem = Path.Combine(_dir, "scan.pdf");
        S20Support.EscreverPdf(S20Support.Desenhar([LinhaValor()]), origem);

        var erro = Assert.Throws<ArgumentException>(
            () => new IncrementalPatchWriter().ApplyScannedEdit(
                origem, Path.Combine(_dir, "x.pdf"), []));

        Assert.Contains("Nenhuma regiao editada", erro.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RecusaImagemInline()
    {
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var origem = Path.Combine(_dir, "scan.pdf");
        S20Support.EscreverPdf(scan, origem);

        var inline = new ImageObject
        {
            Id = "p0/i0",
            PageIndex = 0,
            IsInline = true,
            WidthInSamples = S20Support.Largura,
            HeightInSamples = S20Support.Altura,
            BitsPerComponent = 8,
        };

        var linha = LinhaDoValor(scan);
        var regiao = S20Support.RegiaoCrua(linha, inline);
        using var resultado = ScannedRegionEditor.Edit(scan, regiao, "R$ 750,00");
        var patch = S20Support.Patch(regiao, resultado, linha);

        var erro = Assert.Throws<NotSupportedException>(
            () => new IncrementalPatchWriter().ApplyScannedEdit(
                origem, Path.Combine(_dir, "x.pdf"), [patch]));

        Assert.Contains("inline", erro.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Planejador_RecusaImagemInline()
    {
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var inline = new ImageObject
        {
            Id = "p0/i0",
            PageIndex = 0,
            IsInline = true,
            WidthInSamples = S20Support.Largura,
            HeightInSamples = S20Support.Altura,
            BitsPerComponent = 8,
        };

        var plano = ScannedEditPlanner.Plan(
            S20Support.Classificacao(PageKind.Scanned),
            S20Support.Pagina(LinhaDoValor(scan)),
            [inline],
            pageRotation: 0);

        Assert.False(plano.SupportsRegionEditing);
        Assert.Contains("inline", plano.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void RecusaXObjectCompartilhado_PorPadrao()
    {
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var origem = Path.Combine(_dir, "scan.pdf");
        S20Support.EscreverPdf(scan, origem);

        var linha = LinhaDoValor(scan);
        var regiao = S20Support.Regiao(linha);
        using var resultado = ScannedRegionEditor.Edit(scan, regiao, "R$ 750,00");
        var patch = S20Support.Patch(regiao, resultado, linha, sharedReferenceCount: 2);

        var erro = Assert.Throws<NotSupportedException>(
            () => new IncrementalPatchWriter().ApplyScannedEdit(
                origem, Path.Combine(_dir, "x.pdf"), [patch]));

        Assert.Contains("mudaria tambem a outra pagina", erro.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EdicaoIsoladaDeScanCompartilhadoPreservaCadaPixelDaOutraPagina()
    {
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var original = Path.Combine(_dir, "original.pdf");
        var duplicated = Path.Combine(_dir, "duplicado.pdf");
        var saved = Path.Combine(_dir, "revisado.pdf");
        S20Support.EscreverPdf(scan, original);
        var sequence = new PageSequence(1);
        sequence.ApplyDuplicate(sequence.All[0].Id);
        var writer = new IncrementalPatchWriter();
        writer.Apply(original, duplicated, [], sequence);
        var model = new PDFStudio.Analysis.PdfAnalyzer().Analyze(duplicated);
        var image = model.Pages[0].ImageObjects.Single();
        Assert.Equal(image.XObjectObjectNumber, model.Pages[1].ImageObjects.Single().XObjectObjectNumber);
        var line = LinhaDoValor(scan);
        var region = S20Support.RegiaoCrua(line, image);
        using var edit = ScannedRegionEditor.Edit(scan, region, "R$ 750,00");
        var patch = S20Support.Patch(region, edit, line, sharedReferenceCount: 2) with { IsolateImage = true };
        writer.ApplyScannedEdit(duplicated, saved, [patch]);
        using var first = S20Support.LerImagem(saved);
        using var second = S20Support.LerImagem(saved, 2);
        using var baseline = S20Support.LerImagem(duplicated);
        Assert.False(first.GetPixelSpan().SequenceEqual(baseline.GetPixelSpan()));
        Assert.True(second.GetPixelSpan().SequenceEqual(baseline.GetPixelSpan()));
        using var pdf = PdfDocument.Open(saved);
        Assert.Contains("750,00", pdf.GetPage(1).Text);
        Assert.DoesNotContain("750,00", pdf.GetPage(2).Text);
    }

    [Fact]
    public void AceitaXObjectCompartilhado_QuandoConfirmado()
    {
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var origem = Path.Combine(_dir, "scan.pdf");
        S20Support.EscreverPdf(scan, origem);

        var linha = LinhaDoValor(scan);
        var regiao = S20Support.Regiao(linha);
        using var resultado = ScannedRegionEditor.Edit(scan, regiao, "R$ 750,00");
        var patch = S20Support.Patch(
            regiao, resultado, linha, sharedReferenceCount: 2, allowShared: true);

        var salvo = Path.Combine(_dir, "editado.pdf");
        new IncrementalPatchWriter().ApplyScannedEdit(origem, salvo, [patch]);

        Assert.Contains("750,00", Palavras(salvo), StringComparer.Ordinal);
    }

    [Fact]
    public void TintaColorida_SaiNaCorCertaNoArquivo()
    {
        // A cor e a unica prova da ORDEM DOS CANAIS no arquivo. Num scan em tons
        // de cinza R=G=B e trocar R por B nao muda um pixel — o defeito passaria
        // invisivel por todos os outros testes desta classe. Com tinta vermelha,
        // R e B sao valores diferentes, e a troca aparece como texto azul.
        using var scan = S20Support.Desenhar([LinhaValor()], corTinta: new SKColor(200, 30, 40));
        var origem = Path.Combine(_dir, "scan.pdf");
        S20Support.EscreverPdf(scan, origem);

        var linha = S20Support.Linha(
            "p0/o0",
            "R$ 500,00",
            S20Support.TintaNaFaixa(scan, 285, 345),
            baseline: 330,
            corpo: S20Support.Corpo,
            cor: new ModelColor(255, 200, 30, 40));

        var regiao = S20Support.Regiao(linha);
        using var resultado = ScannedRegionEditor.Edit(scan, regiao, "R$ 750,00");
        var patch = S20Support.Patch(regiao, resultado, linha);

        var salvo = Path.Combine(_dir, "editado.pdf");
        new IncrementalPatchWriter().ApplyScannedEdit(origem, salvo, [patch]);

        using var antes = S20Support.LerImagem(origem);
        using var depois = S20Support.LerImagem(salvo);

        var area = regiao.Bounds;
        var comMargem = (area.X - 3, area.Y - 3, area.Width + 6, area.Height + 6);
        Assert.Equal(0, S20Support.DiferencasFora(antes, depois, comMargem));

        // O texto novo foi pintado com a cor estimada pelo OCR: vermelho, nao azul.
        var vermelhos = 0;
        var azuis = 0;
        for (var y = area.Y; y < area.Y + area.Height; y++)
        {
            for (var x = area.X; x < area.X + area.Width; x++)
            {
                var p = depois.GetPixel(x, y);
                if (p.Red > 150 && p.Blue < 100)
                {
                    vermelhos++;
                }
                else if (p.Blue > 150 && p.Red < 100)
                {
                    azuis++;
                }
            }
        }

        Assert.True(vermelhos > 100, $"O texto novo nao saiu vermelho ({vermelhos} px no arquivo salvo).");
        Assert.Equal(0, azuis);
    }

    // -------------------------------------------------------------------
    //  Apoio
    // -------------------------------------------------------------------

    private static TestPageFactory.Linha LinhaValor() => new("R$ 500,00", 60f, 330f, S20Support.Corpo);

    private static TestPageFactory.Linha LinhaTotal() => new("TOTAL 900,00", 60f, 560f, S20Support.Corpo);

    private static OCRObject LinhaDoValor(SKBitmap scan) =>
        S20Support.Linha(
            "p0/o0", "R$ 500,00", S20Support.TintaNaFaixa(scan, 285, 345), baseline: 330, corpo: S20Support.Corpo);

    private static OCRObject LinhaDoTotal(SKBitmap scan) =>
        S20Support.Linha(
            "p0/o1", "TOTAL 900,00", S20Support.TintaNaFaixa(scan, 515, 575), baseline: 560, corpo: S20Support.Corpo);

    private static List<string> Palavras(string caminhoPdf)
    {
        using var documento = PdfDocument.Open(caminhoPdf);
        return [.. documento.GetPage(1).GetWords().Select(w => w.Text)];
    }
}
