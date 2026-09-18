using System.Globalization;
using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Analysis;
using SkiaSharp;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// Ferramentas compartilhadas pelos testes de evidencia de sessao
/// (<c>S14bEvidenceTests</c>, <c>S14cEvidenceTests</c>).
/// </summary>
/// <remarks>
/// <para>
/// <b>Extraido da S14b para a S14c, e nao copiado.</b> A regra de ouro, a
/// gravacao, a leitura do corpus e a medicao de tinta eram metodos privados de
/// <c>S14bEvidenceTests</c>. A S14c mede os mesmos fatos em outro arquivo; uma
/// segunda copia significaria duas versoes da mesma conta — e o
/// <c>BleedPixels</c> e um numero <b>medido</b> (a folga de antialias da borda),
/// nao um chute: duplicado, um dos dois lados ficaria para tras sem ninguem
/// notar.
/// </para>
/// <para>
/// <b>Nada aqui afirma sobre a interface.</b> Estes testes rodam no projeto de
/// teste de unidade, que nao referencia <c>PDFStudio.UI</c>: o que se prova e o
/// arquivo gravado. O gesto na tela e a captura de janela.
/// </para>
/// </remarks>
internal static class EvidenceSupport
{
    /// <summary>
    /// Quantos pixels de folga a exclusao leva em volta da regiao.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A caixa do modelo nao e a tinta renderizada, e a diferenca e de um
    /// pixel.</b> O retangulo desenhado sai com a borda <i>antialiasada</i>: o
    /// pixel da borda e coberto em parte e recebe uma cor misturada. Essa mistura
    /// cai, em parte, no pixel <b>vizinho</b> a caixa mapeada para pixels —
    /// medido: 561 pixels diferentes num anel de 1 pixel em volta da caixa.
    /// </para>
    /// <para>
    /// <b>Dois pixels, e nao "uma tolerancia".</b> A folga e pequena e constante
    /// para todas as operacoes. A assercao continua com dentes: fora da caixa
    /// mais a folga sobram ~2 milhoes de pixels, e um writer que redesepenhasse a
    /// pagina falharia por uma ordem de grandeza. Alargar ate o numero passar
    /// seria o oposto — foi o que a S11b documentou como achado falso.
    /// </para>
    /// </remarks>
    public const int BleedPixels = 2;

    /// <summary>
    /// Copia o arquivo do corpus para o destino e devolve o modelo do
    /// <b>arquivo copiado</b>, os bytes do original e os do destino.
    /// </summary>
    /// <remarks>
    /// <b>Nunca analisar o arquivo do corpus e editar o modelo dele.</b> A
    /// gravacao escreve no caminho que recebe; analisar o original e gravar no
    /// original destruiria o corpus versionado. A copia e o que mantem o teste
    /// repetivel.
    /// </remarks>
    /// <param name="corpusFile">Nome do arquivo em <c>tests/corpus/pdf</c>.</param>
    /// <param name="savedName">Nome do arquivo de trabalho dentro de <paramref name="directory"/>.</param>
    /// <param name="directory">Diretorio de evidencia, ja criado.</param>
    public static (PdfDocumentModel Model, string Saved, byte[] Original, string OriginalPath) Abrir(
        string corpusFile, string savedName, string directory)
    {
        var originalPath = AnalysisTestSupport.CorpusPath(corpusFile);
        var saved = Path.Combine(directory, savedName);
        File.Copy(originalPath, saved, overwrite: true);

        return (new PdfAnalyzer().Analyze(saved), saved, File.ReadAllBytes(originalPath), originalPath);
    }

    /// <summary>Grava os planos sujos das paginas no proprio arquivo.</summary>
    public static void Gravar(string path, IEnumerable<PageModel> pages) =>
        new IncrementalPatchWriter().Apply(
            path, path, EditPlanBuilder.CollectDirtyPlans(pages, new TextEngine()));

    /// <summary>
    /// A regra de ouro do incremental update: o original e <b>prefixo
    /// byte-identico</b> do salvo.
    /// </summary>
    /// <remarks>
    /// Falhando aqui, toda a evidencia do arquivo perde valor: um writer que
    /// reescrevesse o PDF inteiro ainda produziria um arquivo que "abre e mostra
    /// a imagem certa".
    /// </remarks>
    public static void RegraDeOuro(byte[] original, string saved)
    {
        var savedBytes = File.ReadAllBytes(saved);

        Assert.True(
            savedBytes.Length > original.Length,
            $"{Path.GetFileName(saved)}: o writer nao anexou nada.");
        Assert.True(
            savedBytes.AsSpan(0, original.Length).SequenceEqual(original),
            $"{Path.GetFileName(saved)}: o prefixo do salvo nao e byte-identico ao original.");
    }

    /// <summary>
    /// Mede a edicao em <b>tinta renderizada</b>: quanto mudou dentro da regiao
    /// que a operacao devia tocar, e quanto mudou <b>fora</b> dela.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Os dois numeros sao necessarios, e um so nao prova nada.</b> "Mudou
    /// dentro" sem "nao mudou fora" passaria com um writer que redesenhasse a
    /// pagina inteira; "nao mudou fora" sem "mudou dentro" passaria com um
    /// writer que nao fizesse nada. E o item "pixel diff nas regioes nao
    /// tocadas" do DoD.
    /// </para>
    /// <para>
    /// <b>Medido na tinta, nunca no dicionario.</b> A caixa do modelo pode nao
    /// coincidir com o que foi pintado (medido na S11b: 407,86 pt de modelo x
    /// 428 pt de tinta no <c>hard-09</c>), e uma captura de tela reduzida ja
    /// enganou duas vezes. Aqui a comparacao e pixel a pixel entre dois renders
    /// do mesmo tamanho.
    /// </para>
    /// </remarks>
    /// <param name="antes">Render do arquivo original.</param>
    /// <param name="depois">Render do arquivo salvo.</param>
    /// <param name="tocada">Regiao que a operacao tinha direito de mudar.</param>
    public static (double Dentro, double Fora) MedirTinta(
        SKBitmap antes, SKBitmap depois, ModelBounds tocada)
    {
        var rect = EditPixelSupport.ToPixels(tocada, antes.Height);
        var folga = new EditPixelSupport.PixelRect(
            rect.X0 - BleedPixels, rect.Y0 - BleedPixels,
            rect.X1 + BleedPixels, rect.Y1 + BleedPixels);

        return (
            EditPixelSupport.DiffRatioInside(antes, depois, rect),
            EditPixelSupport.DiffRatio(antes, depois, folga));
    }

    /// <summary>Fracao de pixels diferentes dentro de uma faixa, em pontos.</summary>
    /// <remarks>
    /// <b>Faixa, e nao caixa inteira.</b> Numa imagem com degradê esticado, boa
    /// parte da area sobreposta continua parecida depois de um ajuste de caixa
    /// (medido na S14b: 47,5% na uniao das duas caixas de um movimento de 40 pt).
    /// Um limiar sobre a uniao seria um numero escolhido a dedo. A faixa nao:
    /// ela esta dentro de UMA caixa e fora da outra, entao ali a imagem esta
    /// presente num render e ausente no outro.
    /// </remarks>
    public static double DiffNaFaixa(SKBitmap antes, SKBitmap depois, ModelBounds faixa) =>
        EditPixelSupport.DiffRatioInside(antes, depois, EditPixelSupport.ToPixels(faixa, antes.Height));

    /// <summary>PNG solido, para servir de imagem de origem nos testes de insercao/troca.</summary>
    public static byte[] SolidPng(int width, int height, SKColor color)
    {
        var info = new SKImageInfo(width, height, SKColorType.Rgb888x, SKAlphaType.Opaque);
        using var bitmap = new SKBitmap(info);

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                bitmap.SetPixel(x, y, color);
            }
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public static SKBitmap Render(string path)
    {
        using var document = new PdfiumDocumentService().Open(path);
        return document.RenderPage(0, EditPixelSupport.Scale);
    }

    public static void SavePng(SKBitmap bitmap, string path)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var file = File.OpenWrite(path);
        data.SaveTo(file);
    }

    /// <summary>
    /// Tamanho do arquivo gravado, em bytes.
    /// </summary>
    /// <remarks>
    /// <b>Nao usar <c>saved.Length</c>:</b> <c>saved</c> e o <i>caminho</i>, e
    /// <c>string.Length</c> conta caracteres. O primeiro levantamento da S14b
    /// imprimiu "salvo: 74 bytes" para um arquivo de alguns kilobytes — o numero
    /// era o comprimento do caminho. Um relatorio de evidencia com um numero
    /// errado e pior que relatorio nenhum: quem audita confia nele.
    /// </remarks>
    public static long TamanhoDe(string path) => new FileInfo(path).Length;

    /// <summary>Numero de linha do PDF: cultura invariante, sem notacao cientifica.</summary>
    public static string Num(double value) =>
        value.ToString("0.####", CultureInfo.InvariantCulture);
}
