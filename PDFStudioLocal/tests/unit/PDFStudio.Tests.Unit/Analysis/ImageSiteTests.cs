using System.Text;
using PDFStudio.Analysis;
using PDFStudio.DocumentModel;

namespace PDFStudio.Tests.Unit.Analysis;

/// <summary>
/// S14b — a imagem sabe <b>onde</b> e desenhada.
/// </summary>
/// <remarks>
/// <para>
/// <b>Como estas assercoes provam o range.</b> Nao se compara o range com um
/// numero escrito a mao (esse numero muda se o gerador do corpus mudar). O que
/// se faz e <b>fatiar o content stream decodificado</b> no intervalo que o
/// modelo publicou e conferir o que saiu: se a fatia e <c>Do</c>, o range
/// aponta para o operador certo. Um range deslocado em um byte produz
/// <c>oD</c> ou <c>Do </c> e o teste acusa.
/// </para>
/// <para>
/// <b>Guarda de vacuidade.</b> Todo teste aqui falha se o arquivo nao tiver
/// imagem: sem isso, "0 imagens, 0 erros" passaria como sucesso.
/// </para>
/// </remarks>
public sealed class ImageSiteTests
{
    private const string InlineAndXObject = "hard-08-imagens-inline-xobject.pdf";
    private const string ScanWithOcr = "hard-11-scan-com-camada-ocr.pdf";
    private const string MixedImageText = "hard-15-misto-imagem-texto.pdf";

    private static ImageObject[] ImagesOf(string file, int pageIndex = 0)
    {
        var images = AnalysisTestSupport.Analyze(file).Pages[pageIndex].ImageObjects.ToArray();
        Assert.True(images.Length > 0, $"{file} nao tem imagem: o teste nao estaria medindo nada.");
        return images;
    }

    private static string SliceOf(string file, ImageObject image, OperatorRange range)
    {
        var stream = AnalysisTestSupport.DecodePageContentStream(file, image.PageIndex);
        Assert.True(
            range.IsValid && range.End <= stream.Length,
            $"Range {range} fora do stream de {file} ({stream.Length} bytes).");
        return Encoding.Latin1.GetString(stream, (int)range.Start, (int)range.Length);
    }

    [Fact]
    public void XObject_O_range_cobre_os_operandos_e_o_operador_Do()
    {
        var image = ImagesOf(InlineAndXObject).Single(i => !i.IsInline);

        Assert.Equal("Im1", image.ResourceName);

        // O range cobre OPERANDOS + OPERADOR (mesma convencao do
        // OperatorRange do texto): "/Im1 Do". E o que torna apagar seguro —
        // removendo a fatia inteira nao sobra um "Do" sem argumento.
        Assert.Equal("/Im1 Do", SliceOf(InlineAndXObject, image, image.Range).Trim());
    }

    [Fact]
    public void XObject_Guarda_o_numero_do_objeto_a_redefinir()
    {
        var image = ImagesOf(InlineAndXObject).Single(i => !i.IsInline);

        // 5 0 obj e a imagem no gerador de hard-08. E este numero que a troca
        // redefine — errar aqui redefiniria a pagina ou a fonte.
        Assert.Equal(5, image.XObjectObjectNumber);
        Assert.True(image.CanReplaceInPlace);
    }

    [Fact]
    public void XObject_O_range_da_matriz_cobre_o_cm()
    {
        var image = ImagesOf(InlineAndXObject).Single(i => !i.IsInline);

        var slice = SliceOf(InlineAndXObject, image, image.MatrixRange).Trim();

        // O cm tem operandos: a fatia e "200 0 0 80 60 700 cm".
        Assert.EndsWith("cm", slice, StringComparison.Ordinal);
        Assert.StartsWith("200", slice, StringComparison.Ordinal);

        // E a matriz declarada tem de ser a dos operandos, nao a identidade.
        Assert.Equal(200, image.DrawMatrix.A, 6);
        Assert.Equal(80, image.DrawMatrix.D, 6);
        Assert.Equal(60, image.DrawMatrix.E, 6);
        Assert.Equal(700, image.DrawMatrix.F, 6);
    }

    [Fact]
    public void Inline_O_range_cobre_o_bloco_BI_ate_o_fim_do_EI()
    {
        var image = ImagesOf(InlineAndXObject).Single(i => i.IsInline);

        var slice = SliceOf(InlineAndXObject, image, image.Range).Trim();

        // Medido com o tokenizador do PdfPig: o EI NAO sai como OperatorToken,
        // ele e consumido dentro do InlineImageDataToken. Registrar so o BI
        // deixaria o range curto e apagar a imagem produziria um BI pendurado.
        Assert.StartsWith("BI", slice, StringComparison.Ordinal);
        Assert.EndsWith("EI", slice, StringComparison.Ordinal);
        Assert.Contains("/CS /G", slice, StringComparison.Ordinal);
    }

    [Fact]
    public void Inline_Nao_tem_objeto_para_redefinir()
    {
        var image = ImagesOf(InlineAndXObject).Single(i => i.IsInline);

        Assert.Null(image.ResourceName);
        Assert.Equal(0, image.XObjectObjectNumber);
        Assert.False(image.CanReplaceInPlace);
    }

    [Fact]
    public void As_duas_imagens_do_hard08_saem_na_ordem_do_stream()
    {
        var images = ImagesOf(InlineAndXObject);

        Assert.Equal(2, images.Length);

        // Ordem do arquivo: XObject primeiro (y=700), inline depois (y=560).
        Assert.False(images[0].IsInline);
        Assert.True(images[1].IsInline);
        Assert.True(
            images[0].Range.Start < images[1].Range.Start,
            "os ranges saem fora de ordem: a correlacao posicional com o PdfPig quebraria.");
    }

    [Fact]
    public void Toda_imagem_do_corpus_tem_range_dentro_do_stream()
    {
        var checados = 0;

        foreach (var file in new[] { InlineAndXObject, ScanWithOcr, MixedImageText })
        {
            foreach (var image in AnalysisTestSupport.Analyze(file).Pages[0].ImageObjects)
            {
                var stream = AnalysisTestSupport.DecodePageContentStream(file, 0);
                Assert.True(image.Range.IsValid, $"{file} {image.Id}: range invalido.");
                Assert.True(
                    image.Range.End <= stream.Length,
                    $"{file} {image.Id}: range {image.Range} passa do stream ({stream.Length}).");
                checados++;
            }
        }

        // Guarda de vacuidade: se nenhuma imagem foi medida, o teste nao provou nada.
        Assert.True(checados >= 4, $"apenas {checados} imagem(ns) medidas.");
    }

    [Fact]
    public void O_cm_esta_dentro_de_um_q_entao_a_imagem_XObject_pode_ser_transformada()
    {
        foreach (var file in new[] { InlineAndXObject, ScanWithOcr, MixedImageText })
        {
            foreach (var image in AnalysisTestSupport.Analyze(file).Pages[0].ImageObjects)
            {
                // Nos tres sinteticos o desenho e "q <cm> Do Q": profundidade 1.
                Assert.Equal(1, image.GraphicsStateDepth);
                Assert.True(image.MatrixRange.IsValid, $"{file} {image.Id} sem range de cm.");

                // A inline tem cm e profundidade, mas NAO e transformavel: ela
                // nao tem objeto a redefinir, e a politica desta sessao e
                // recusar mexer em inline em vez de gravar por um caminho que
                // nao passa pela validacao de XObject. Registrado em PENDENCIAS.
                if (image.IsInline)
                {
                    Assert.False(image.CanTransform);
                }
                else
                {
                    Assert.True(image.CanTransform, $"{file} {image.Id} deveria ser transformavel.");
                }
            }
        }
    }

    [Fact]
    public void Dpi_efetivo_e_a_razao_entre_amostras_e_espaco_impresso()
    {
        var image = ImagesOf(MixedImageText).Single();

        // hard-15: 4x4 amostras desenhadas em 400x760 pt.
        // 4 * 72 / 400 = 0,72 dpi no eixo X; 4 * 72 / 760 = 0,379 no eixo Y.
        // Vale o menor: e o eixo que denuncia a falta de resolucao.
        Assert.Equal(4, image.WidthInSamples);
        Assert.Equal(760, image.BoundingBox.Height, 6);
        Assert.Equal(4 * 72.0 / 760.0, image.EffectiveDpi, 6);
    }

    [Fact]
    public void Imagem_do_corpus_nao_vem_marcada_como_editada()
    {
        var image = ImagesOf(MixedImageText).Single();

        Assert.False(image.IsInserted);
        Assert.False(image.IsModified);
        Assert.False(image.IsMovedOrResized);
        Assert.Null(image.Replacement);
        Assert.Equal(image.BoundingBox, image.CurrentBounds);
    }

    [Fact]
    public void Clone_nao_deixa_a_mudanca_vazar_para_o_snapshot()
    {
        var original = ImagesOf(MixedImageText).Single();
        var copia = original.Clone();

        // Muta a COPIA, nunca o original: o modelo vem do cache compartilhado
        // do AnalysisTestSupport (o xUnit roda classes em paralelo), e mexer no
        // objeto "vivo" envenenaria os outros testes desta classe — foi o que
        // aconteceu na primeira execucao deste arquivo.
        copia.CurrentBounds = copia.CurrentBounds.Offset(10, 10);
        copia.IsDeleted = true;

        Assert.True(copia.IsModified);
        Assert.True(copia.IsMovedOrResized);
        Assert.False(original.IsModified);
        Assert.False(original.IsDeleted);
        Assert.NotEqual(copia.CurrentBounds, original.CurrentBounds);
    }
}
