using System.Text;
using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Analysis;
using PDFStudio.Tests.Unit.Support;
using SkiaSharp;

namespace PDFStudio.Tests.Unit.Editing.Commands;

/// <summary>
/// S14b — <see cref="ReplaceImageCommand"/>: trocar os bytes de uma imagem
/// mantendo posicao e tamanho.
/// </summary>
/// <remarks>
/// <para>
/// <b>O que estes testes protegem.</b> Trocar uma imagem parece a operacao mais
/// simples das quatro, e e a que tem mais modos de falhar em silencio:
/// </para>
/// <list type="bullet">
///   <item>o <c>Do</c> continua apontando para o <b>mesmo nome de recurso</b>, e
///   o nome e o que o dicionario define — trocar o objeto errado nao da erro,
///   da a imagem errada;</item>
///   <item>um <c>/SMask</c>, um <c>/Decode</c> ou um <c>/Interpolate</c> que
///   ficam da imagem antiga fazem o leitor aplicar uma mascara do tamanho errado
///   ou reinterpretar os canais com a escala antiga — <b>sem erro de
///   sintaxe</b>, e o <c>qpdf --check</c> passa;</item>
///   <item>um stream sem <c>/Length</c> nao tem fim conhecido e o leitor
///   <b>nao ve a imagem</b>: nenhum diagnostico, 0 imagens em vez de excecao.</item>
/// </list>
/// <para>
/// Por isso a prova central nao e "o comando nao lancou": e
/// <see cref="Writer_Troca_LimpaOsCamposQueDependemDosPixels"/> e
/// <see cref="Writer_Troca_EmbuteOsBytesCrusDoJpeg"/>, que olham os
/// <b>bytes do objeto gravado</b>.
/// </para>
/// <para>
/// <b>A pagina de origem e montada byte a byte</b> (<see cref="SyntheticPdf"/>).
/// Nenhum PDF do corpus tem imagem com filtro, e a imagem do corpus nao tem
/// caixa conhecida de antemao — a medicao de tinta precisa de uma caixa cuja
/// posicao o teste controle, senao "a tinta esta no lugar" mede a caixa que o
/// proprio analyzer calculou.
/// </para>
/// <para>
/// <b>Nunca usar <c>AnalysisTestSupport.Analyze</c> aqui.</b> Ele devolve um
/// modelo do cache compartilhado e o xUnit roda classes em paralelo; estes
/// testes <b>mutam</b> o modelo.
/// </para>
/// </remarks>
public sealed class ReplaceImageCommandTests : IDisposable
{
    /// <summary>Arquivo de origem: imagem crua 20x10 azul no quadrado 100x50 em (20,30).</summary>
    private const int SourceImageWidth = 20;
    private const int SourceImageHeight = 10;

    /// <summary>A caixa que o <c>cm</c> do PDF sintetico desenha: 100x50 (proporcao 2:1).</summary>
    private static readonly ModelBounds Box = new(20, 30, 100, 50);

    private static readonly SKColor Red = new(255, 0, 0);

    private readonly string _dir = Directory.CreateTempSubdirectory("s14b-replace-").FullName;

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

    // ======================================== A. o modelo ----

    [Fact]
    public void Execute_grava_o_pedido_de_troca()
    {
        var (page, image, _) = SourcePage();
        Assert.Null(image.Replacement);
        Assert.False(image.IsModified);

        var novo = WriteJpeg("novo.jpg", 8, 4);
        new ReplaceImageCommand(image, new ImageReplacement(novo)).Execute();

        Assert.NotNull(image.Replacement);
        Assert.Equal(novo, image.Replacement!.SourceFilePath);
        Assert.True(image.IsModified);
    }

    [Fact]
    public void Undo_devolve_o_estado_anterior()
    {
        var (page, image, _) = SourcePage();
        var cmd = new ReplaceImageCommand(image, new ImageReplacement(WriteJpeg("novo.jpg", 8, 4)));

        cmd.Execute();
        cmd.Undo();

        Assert.Null(image.Replacement);
        Assert.False(image.IsModified);
    }

    [Fact]
    public void Undo_volta_para_a_troca_anterior_quando_ja_havia_uma()
    {
        var (page, image, _) = SourcePage();
        var primeira = WriteJpeg("primeira.jpg", 8, 4);
        var segunda = WriteJpeg("segunda.jpg", 8, 4);

        new ReplaceImageCommand(image, new ImageReplacement(primeira)).Execute();

        var cmd = new ReplaceImageCommand(image, new ImageReplacement(segunda));
        cmd.Execute();
        Assert.Equal(segunda, image.Replacement!.SourceFilePath);

        // Desfazer a SEGUNDA tem de devolver a primeira, e nao limpar tudo: o
        // memento guarda o valor que estava no campo, nao "nenhum".
        cmd.Undo();
        Assert.Equal(primeira, image.Replacement!.SourceFilePath);
    }

    [Fact]
    public void Par_execute_undo_volta_ao_estado_inicial()
    {
        var (page, image, _) = SourcePage();
        var cmd = new ReplaceImageCommand(image, new ImageReplacement(WriteJpeg("novo.jpg", 8, 4)));

        // Redo: a pilha chama Execute de novo. Tem de ser idempotente.
        cmd.Execute();
        cmd.Undo();
        cmd.Execute();
        Assert.NotNull(image.Replacement);

        cmd.Undo();
        Assert.Null(image.Replacement);
    }

    // ======================================== B. o que a gravacao recebe ----

    [Fact]
    public void A_gravacao_enxerga_a_troca()
    {
        var (page, image, _) = SourcePage();

        new ReplaceImageCommand(image, new ImageReplacement(WriteJpeg("novo.jpg", 8, 4))).Execute();

        var plans = EditPlanBuilder.CollectDirtyPlans([page], new TextEngine());

        var plano = Assert.Single(plans);
        Assert.NotNull(plano.Image);
        Assert.Equal(ImageEditKind.Replace, plano.Image!.Kind);
        Assert.True(plano.Image.CanApply, plano.Image.Warning);

        // Trocar NAO reescreve operador nenhum: o content stream fica intacto e a
        // posicao/tamanho sao preservados justamente por isso.
        Assert.Empty(plano.Image.ReplacementOperator);
        Assert.False(plano.Image.ReplaceRange.IsValid);
    }

    [Fact]
    public void Antes_de_trocar_nao_ha_plano_nenhum()
    {
        var (page, image, _) = SourcePage();

        // Guarda de vacuidade do teste acima.
        Assert.Empty(EditPlanBuilder.CollectDirtyPlans([page], new TextEngine()));
    }

    // ======================================== C. filtro e journal ----

    [Fact]
    public void O_filtro_sai_do_conteudo_do_arquivo_e_nao_do_nome()
    {
        var (page, image, _) = SourcePage();

        // Um JPEG chamado ".png". O nome mente; o marcador SOF, nao. Se a escolha
        // do filtro olhasse a extensao, os bytes de JPEG entrariam declarados como
        // /FlateDecode e a imagem sairia como lixo — sem erro de sintaxe.
        var jpegDisfarcado = Path.Combine(_dir, "foto.png");
        File.WriteAllBytes(jpegDisfarcado, SyntheticPdf.MakeJpeg(8, 4));

        var porJpeg = new ReplaceImageCommand(image, new ImageReplacement(jpegDisfarcado));
        Assert.Equal("DCTDecode", porJpeg.FilterName);
        Assert.Equal((8, 4), porJpeg.NewSampleSize);

        // E o contrario: um PNG chamado ".jpg" vira amostras + FlateDecode.
        var pngDisfarcado = Path.Combine(_dir, "desenho.jpg");
        File.WriteAllBytes(pngDisfarcado, SyntheticPdf.MakeSolidPng(8, 4, Red));

        var porPng = new ReplaceImageCommand(image, new ImageReplacement(pngDisfarcado));
        Assert.Equal("FlateDecode", porPng.FilterName);
        Assert.Equal((8, 4), porPng.NewSampleSize);
    }

    [Fact]
    public void Journal_registra_arquivo_filtro_e_dimensoes()
    {
        var (page, image, _) = SourcePage();
        var novo = WriteJpeg("novo.jpg", 8, 4);

        var registro = new ReplaceImageCommand(image, new ImageReplacement(novo)).Serialize();
        var payload = registro.Payload;

        // O arquivo de origem pode mudar ou sumir depois: o journal tem de dizer
        // COM QUE a imagem foi gravada, senao "troquei o logo" nao tem como ser
        // conferido mais tarde.
        Assert.Contains("novo.jpg", payload, StringComparison.Ordinal);
        Assert.Contains("DCTDecode", payload, StringComparison.Ordinal);
        Assert.Contains("\"widthInSamples\":8", payload, StringComparison.Ordinal);
        Assert.Contains("\"heightInSamples\":4", payload, StringComparison.Ordinal);
        Assert.Equal(image.Id, registro.ObjectHash);
    }

    // ======================================== D. recusas ----

    [Fact]
    public void Imagem_inline_e_recusada()
    {
        var model = new PdfAnalyzer().Analyze(AnalysisTestSupport.CorpusPath("hard-08-imagens-inline-xobject.pdf"));
        var inline = model.Pages[0].ImageObjects.FirstOrDefault(i => i.IsInline);

        // Guarda de vacuidade: sem imagem inline o teste nao estaria medindo a
        // recusa que ele nomeia.
        Assert.True(inline is not null, "hard-08 deveria ter uma imagem inline (BI/ID/EI).");

        // BI/ID/EI nao tem XObject para redefinir.
        var ex = Assert.Throws<InvalidOperationException>(
            () => new ReplaceImageCommand(inline!, new ImageReplacement(WriteJpeg("novo.jpg", 8, 4))));
        Assert.Contains("inline", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Imagem_dentro_de_Form_XObject_e_recusada()
    {
        var (page, image, _) = FormImagePage();

        var ex = Assert.Throws<InvalidOperationException>(
            () => new ReplaceImageCommand(image, new ImageReplacement(WriteJpeg("novo.jpg", 8, 4))));
        Assert.Contains("Form XObject", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void XObject_compartilhado_e_recusado_sem_confirmacao()
    {
        var (page, image, _) = SourcePage();

        // O MESMO XObject desenhado numa segunda pagina.
        var ex = Assert.Throws<InvalidOperationException>(
            () => new ReplaceImageCommand(
                image, new ImageReplacement(WriteJpeg("novo.jpg", 8, 4)), sharedReferenceCount: 2));

        Assert.Contains("2 vezes", ex.Message, StringComparison.Ordinal);

        // E a mensagem tem de dizer o que fazer, nao so o que houve.
        Assert.Contains("Confirme", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void XObject_compartilhado_e_aceito_com_confirmacao()
    {
        var (page, image, _) = SourcePage();
        var novo = WriteJpeg("novo.jpg", 8, 4);

        var cmd = new ReplaceImageCommand(
            image,
            new ImageReplacement(novo, AllowShared: true),
            sharedReferenceCount: 2);

        cmd.Execute();

        Assert.True(image.Replacement!.AllowShared);
        Assert.Equal(novo, image.Replacement.SourceFilePath);
    }

    [Fact]
    public void Proporcao_incompativel_e_recusada_quando_o_usuario_pede_para_preservar()
    {
        var (page, image, _) = SourcePage();

        // A caixa e 100x50 (2:1). Uma imagem quadrada dentro dela sairia
        // espremida, e o usuario marcou "preservar proporcao".
        var quadrada = WriteJpeg("quadrada.jpg", 8, 8);

        var ex = Assert.Throws<InvalidOperationException>(
            () => new ReplaceImageCommand(
                image, new ImageReplacement(quadrada, PreserveAspectRatio: true)));

        Assert.Contains("proporcao", ex.Message, StringComparison.Ordinal);

        // A saida tem de estar na mensagem: sem ela o usuario so sabe que nao
        // pode, nao o que fazer.
        Assert.Contains("preservar proporcao", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Esticar_e_o_padrao_quando_o_usuario_nao_pede_proporcao()
    {
        var (page, image, _) = SourcePage();
        var quadrada = WriteJpeg("quadrada.jpg", 8, 8);

        // Sem pedir nada, a troca preenche a caixa — que e o que redefinir o
        // XObject faz. O caso comum ("troquei o logo") nao pode ser recusado.
        var cmd = new ReplaceImageCommand(image, new ImageReplacement(quadrada));
        cmd.Execute();

        Assert.NotNull(image.Replacement);
        Assert.False(image.Replacement!.PreserveAspectRatio);
    }

    [Fact]
    public void Proporcao_proxima_o_bastante_e_aceita_mesmo_preservando()
    {
        var (page, image, _) = SourcePage();

        // 8x8 e 1:1 (50% de diferenca) seria recusado. O que se testa aqui e que
        // o arredondamento de quem exporta nao dispara a recusa: 200x101 contra
        // 100x50 e 1% de diferenca.
        var quase = WriteJpeg("quase.jpg", 200, 101);

        var cmd = new ReplaceImageCommand(
            image, new ImageReplacement(quase, PreserveAspectRatio: true));
        cmd.Execute();

        Assert.NotNull(image.Replacement);
    }

    [Fact]
    public void Arquivo_inexistente_e_recusado()
    {
        var (page, image, _) = SourcePage();

        var ex = Assert.Throws<InvalidOperationException>(
            () => new ReplaceImageCommand(image, new ImageReplacement(Path.Combine(_dir, "nao-existe.jpg"))));

        Assert.Contains("nao existe", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Substituir_por_uma_imagem_transparente_remove_a_tinta_anterior()
    {
        var (page, image, pdf) = SourcePage();
        var path = Path.Combine(_dir, "transparente.png");

        var info = new SKImageInfo(8, 4, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using (var bitmap = new SKBitmap(info))
        {
            bitmap.Erase(SKColors.Transparent);
            using var skImage = SKImage.FromBitmap(bitmap);
            using var data = skImage.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path, data.ToArray());
        }

        new ReplaceImageCommand(image, new ImageReplacement(path)).Execute();
        var plans = EditPlanBuilder.CollectDirtyPlans([page], new TextEngine());
        new IncrementalPatchWriter().Apply(pdf, pdf, plans);
        using var document = new PDFStudio.Rendering.PdfiumDocumentService().Open(pdf);
        using var rendered = document.RenderPage(0, 1);
        var box = image.BoundingBox;
        Assert.Equal(SKColors.White, rendered.GetPixel((int)(box.Left + box.Width / 2), rendered.Height - (int)(box.Bottom + box.Height / 2)));
    }

    // ======================================== E. aviso ----

    [Fact]
    public void Aviso_de_resolucao_baixa_e_da_imagem_que_entra()
    {
        var (page, image, _) = SourcePage();

        // A imagem de ORIGEM e 20x10 na caixa 100x50: 14,4 dpi. A que entra e
        // 4x2 na mesma caixa: 2,88 dpi. Se o aviso viesse do objeto do modelo,
        // diria 14,4 — o dpi da imagem que esta SAINDO, que e a informacao errada.
        Assert.Equal(14.4, image.EffectiveDpi, 6);

        var cmd = new ReplaceImageCommand(image, new ImageReplacement(WriteJpeg("minuscula.jpg", 4, 2)));

        Assert.NotNull(cmd.Warning);
        Assert.Contains("2.9 dpi", cmd.Warning, StringComparison.Ordinal);
    }

    [Fact]
    public void Imagem_com_amostras_de_sobra_nao_gera_aviso()
    {
        var (page, image, _) = SourcePage();

        // 400x200 na caixa 100x50 = 288 dpi: ha amostra de sobra. Um aviso aqui
        // seria ruido, e ruido ensina o usuario a ignorar o aviso.
        var cmd = new ReplaceImageCommand(image, new ImageReplacement(WriteJpeg("grande.jpg", 400, 200)));

        Assert.Null(cmd.Warning);
    }

    // ======================================== F. a gravacao de verdade ----

    [Fact]
    public void Writer_Troca_NaoTocaNoConteudoOriginalDoArquivo()
    {
        var (page, image, pdf) = SourcePage();
        var original = File.ReadAllBytes(pdf);
        var contentBefore = AnalysisTestSupport.DecodePageContentStreamFromPath(pdf, 0);

        new ReplaceImageCommand(image, new ImageReplacement(WriteJpeg("novo.jpg", 8, 4))).Execute();

        var plans = EditPlanBuilder.CollectDirtyPlans([page], new TextEngine());
        new IncrementalPatchWriter().Apply(pdf, pdf, plans);

        var saved = File.ReadAllBytes(pdf);

        // 1. A regra de ouro: o original e prefixo byte-identico do salvo.
        Assert.True(saved.Length > original.Length, "o writer nao anexou nada");
        Assert.True(
            saved.AsSpan(0, original.Length).SequenceEqual(original),
            "o prefixo do salvo nao e byte-identico ao original");

        // 2. Trocar NAO reescreve o content stream: e o que preserva posicao e
        //    tamanho de graca. Um writer que regenerasse a pagina passaria na
        //    medicao de tinta e falharia aqui.
        Assert.Equal(contentBefore, AnalysisTestSupport.DecodePageContentStreamFromPath(pdf, 0));
    }

    [Fact]
    public void Writer_Troca_EmbuteOsBytesCrusDoJpeg()
    {
        var (page, image, pdf) = SourcePage();
        var jpeg = SyntheticPdf.MakeJpeg(8, 4);

        var novo = Path.Combine(_dir, "novo.jpg");
        File.WriteAllBytes(novo, jpeg);

        new ReplaceImageCommand(image, new ImageReplacement(novo)).Execute();
        new IncrementalPatchWriter().Apply(
            pdf, pdf, EditPlanBuilder.CollectDirtyPlans([page], new TextEngine()));

        var saved = File.ReadAllBytes(pdf);

        // O JPEG entra CRU: os bytes do arquivo aparecem inteiros no PDF. Nao ha
        // recodificacao — reamostrar perderia qualidade e mudaria o tamanho, e
        // "sem perda" e a razao de o /DCTDecode existir.
        Assert.True(
            saved.AsSpan().IndexOf(jpeg) >= 0,
            "os bytes do JPEG nao apareceram inteiros no PDF salvo.");
    }

    [Fact]
    public void Writer_Troca_LimpaOsCamposQueDependemDosPixels()
    {
        var (page, image, pdf) = SourcePage(withPixelKeys: true);

        // Guarda de vacuidade: as chaves que o teste quer ver sumir tem de estar
        // no arquivo ANTES, senao "sumiu" passaria por nunca ter existido.
        var antes = ObjectDictionary(File.ReadAllBytes(pdf), image.XObjectObjectNumber);
        Assert.Contains("/Interpolate", antes, StringComparison.Ordinal);
        Assert.Contains("/Decode", antes, StringComparison.Ordinal);
        Assert.Contains("/Width 20", antes, StringComparison.Ordinal);

        var jpeg = SyntheticPdf.MakeJpeg(8, 4);
        var novo = Path.Combine(_dir, "novo.jpg");
        File.WriteAllBytes(novo, jpeg);

        new ReplaceImageCommand(image, new ImageReplacement(novo)).Execute();
        new IncrementalPatchWriter().Apply(
            pdf, pdf, EditPlanBuilder.CollectDirtyPlans([page], new TextEngine()));

        var depois = ObjectDictionary(File.ReadAllBytes(pdf), image.XObjectObjectNumber);

        // Armadilha nº 3: /Decode e /Interpolate da imagem ANTIGA reinterpretam
        // os canais novos com a escala antiga. Nada acusa erro de sintaxe.
        Assert.DoesNotContain("/Interpolate", depois, StringComparison.Ordinal);
        Assert.DoesNotContain("/Decode", depois, StringComparison.Ordinal);

        // E o contrato com os bytes: as dimensoes declaradas sao as novas.
        Assert.Contains("/Width 8", depois, StringComparison.Ordinal);
        Assert.Contains("/Height 4", depois, StringComparison.Ordinal);
        Assert.Contains("/Filter /DCTDecode", depois, StringComparison.Ordinal);

        // Um stream sem /Length nao tem fim conhecido: o leitor simplesmente nao
        // ve a imagem, sem erro nenhum. O /Length tem de casar com os bytes.
        Assert.Contains($"/Length {jpeg.Length}", depois, StringComparison.Ordinal);
    }

    [Fact]
    public void Writer_Troca_PreservaPosicaoETamanho()
    {
        var (page, image, pdf) = SourcePage();

        // Guarda de vacuidade: a caixa e AZUL antes. Sem medir isto, "a caixa
        // ficou vermelha" tambem passaria se o PDF ja tivesse vermelho ali.
        Assert.Equal(Box, image.BoundingBox);
        using (var antes = EditPixelSupport.Render(pdf))
        {
            var azul = EditPixelSupport.BlueDominantCount(antes, image.BoundingBox);
            var area = (int)(image.BoundingBox.Width * EditPixelSupport.Scale
                * image.BoundingBox.Height * EditPixelSupport.Scale);
            Assert.True(azul >= 0.95 * area, $"a caixa tinha {azul} de {area} pixels azuis antes da troca.");
            Assert.Equal(0, EditPixelSupport.RedDominantCount(antes, image.BoundingBox));
        }

        // 40x20 e a MESMA proporcao 2:1 da caixa, entao o filtro de proporcao
        // deixa passar — e o vermelho solido preenche a caixa inteira.
        new ReplaceImageCommand(image, new ImageReplacement(WriteSolidPng("vermelho.png", 40, 20, Red)))
            .Execute();
        new IncrementalPatchWriter().Apply(
            pdf, pdf, EditPlanBuilder.CollectDirtyPlans([page], new TextEngine()));

        using var depois = EditPixelSupport.Render(pdf);

        var vermelho = EditPixelSupport.RedDominantCount(depois, image.BoundingBox);
        var areaDepois = (int)(image.BoundingBox.Width * EditPixelSupport.Scale
            * image.BoundingBox.Height * EditPixelSupport.Scale);
        Assert.True(
            vermelho >= 0.95 * areaDepois,
            $"o vermelho cobriu {vermelho} de {areaDepois} pixels da caixa.");

        // E nao ha vermelho fora dela: a troca nao mexeu no cm nem no tamanho.
        Assert.Equal(0, EditPixelSupport.RedDominantCount(depois, Box.Offset(0, 200)));
        Assert.Equal(0, EditPixelSupport.RedDominantCount(depois, Box.Offset(200, 0)));
    }

    [Fact]
    public void Writer_Troca_DeixaOPdfReabrivel()
    {
        var (page, image, pdf) = SourcePage();

        new ReplaceImageCommand(image, new ImageReplacement(WriteJpeg("novo.jpg", 8, 4))).Execute();
        new IncrementalPatchWriter().Apply(
            pdf, pdf, EditPlanBuilder.CollectDirtyPlans([page], new TextEngine()));

        // Reabrir com o mesmo leitor que a aplicacao usa e a prova de que a
        // estrutura continua valida: xref novo, /Size cobrindo o objeto
        // redefinido, /Length presente.
        var model = new PdfAnalyzer().Analyze(pdf);

        var imagem = Assert.Single(model.Pages[0].ImageObjects);

        // As dimensoes novas vieram do arquivo, e o nome do recurso continuou o
        // mesmo — e ele que liga o Do a esta imagem.
        Assert.Equal(8, imagem.WidthInSamples);
        Assert.Equal(4, imagem.HeightInSamples);
        Assert.Equal(image.ResourceName, imagem.ResourceName);

        // E a posicao/tamanho continuam os do cm, que ninguem tocou.
        Assert.Equal(Box, imagem.BoundingBox);
    }

    // ======================================== Apoio ----

    /// <summary>
    /// Pagina sintetica com uma imagem crua 20x10 <b>azul</b> desenhada no
    /// quadrado 100x50 em (20,30).
    /// </summary>
    /// <remarks>
    /// Azul de proposito: a troca grava uma imagem <b>vermelha</b>, e medir
    /// "sumiu o azul, apareceu o vermelho" na mesma caixa prova de uma vez que a
    /// troca aconteceu <i>e</i> que a caixa nao mudou. Se as duas fossem da mesma
    /// cor, o teste passaria sem trocar nada.
    /// </remarks>
    /// <param name="withPixelKeys">
    /// Acrescenta <c>/Interpolate</c> e <c>/Decode</c> ao dicionario da imagem,
    /// que sao justamente as chaves que a troca tem de limpar.
    /// </param>
    private (PageModel Page, ImageObject Image, string PdfPath) SourcePage(bool withPixelKeys = false)
    {
        var pixels = new byte[SourceImageWidth * SourceImageHeight * 3];
        for (var i = 0; i < pixels.Length; i += 3)
        {
            pixels[i + 2] = 255;
        }

        var dict = withPixelKeys
            ? SyntheticPdf.RawRgbDict(SourceImageWidth, SourceImageHeight)
                .Replace(">>", " /Interpolate true /Decode [0 1 0 1 0 1] >>", StringComparison.Ordinal)
            : SyntheticPdf.RawRgbDict(SourceImageWidth, SourceImageHeight);

        var pdf = Path.Combine(_dir, $"origem-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(pdf, SyntheticPdf.Build(pixels, dict, SyntheticPdf.DefaultPageContent));

        var (page, image) = FreshPage(pdf);
        return (page, image, pdf);
    }

    /// <summary>Pagina com a imagem desenhada <b>dentro</b> de um Form XObject.</summary>
    private (PageModel Page, ImageObject Image, string PdfPath) FormImagePage()
    {
        var pdf = Path.Combine(_dir, $"form-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(
            pdf,
            SyntheticPdf.BuildWithFormImage(
                SyntheticPdf.MakeJpeg(8, 4), SyntheticPdf.JpegDict(8, 4)));

        var (page, image) = FreshPage(pdf);

        // Guarda de vacuidade: sem isto o teste estaria medindo a recusa errada.
        Assert.True(
            image.InsideFormXObject,
            "a imagem deveria ter saido marcada como dentro do Form XObject.");

        return (page, image, pdf);
    }

    /// <summary>Analisa o arquivo <b>na hora</b> e devolve a pagina e a primeira imagem.</summary>
    private static (PageModel Page, ImageObject Image) FreshPage(string path)
    {
        var model = new PdfAnalyzer().Analyze(path);
        var page = model.Pages[0];
        var image = page.ImageObjects.FirstOrDefault();

        Assert.True(image is not null, $"{Path.GetFileName(path)} nao tem imagem: o teste nao mediria nada.");
        return (page, image!);
    }

    private string WriteJpeg(string name, int width, int height)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, SyntheticPdf.MakeJpeg(width, height));
        return path;
    }

    private string WriteSolidPng(string name, int width, int height, SKColor color)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, SyntheticPdf.MakeSolidPng(width, height, color));
        return path;
    }

    /// <summary>
    /// Dicionario do objeto indireto, lido dos bytes do arquivo salvo.
    /// </summary>
    /// <remarks>
    /// <b>Lido dos bytes, e nao do modelo.</b> O defeito que este arquivo existe
    /// para pegar (<c>/Decode</c> orfao, <c>/Length</c> ausente) nao aparece no
    /// modelo: o <c>PdfAnalyzer</c> le o que ele mesmo sabe procurar. A unica
    /// prova e o texto que o writer escreveu. Usa a <b>ultima</b> definicao do
    /// objeto: a gravacao incremental anexa, e a nova e a que vale.
    /// </remarks>
    private static string ObjectDictionary(byte[] pdf, long objectNumber)
    {
        var text = Encoding.Latin1.GetString(pdf);
        var marker = $"\n{objectNumber} 0 obj\n";
        var at = text.LastIndexOf(marker, StringComparison.Ordinal);
        Assert.True(at >= 0, $"o objeto {objectNumber} nao foi encontrado no arquivo salvo.");

        var start = at + marker.Length;
        var end = text.IndexOf("\nstream\n", start, StringComparison.Ordinal);
        Assert.True(end > start, $"o objeto {objectNumber} nao e um stream.");

        return text[start..end];
    }
}
