using System.Globalization;
using System.Text;
using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Analysis;
using SkiaSharp;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// Gera a evidencia da S14b em <c>artifacts/analysis/s14b/</c>: as quatro
/// operacoes de imagem rodadas nos <b>documentos reais do corpus</b>, os PNGs
/// antes/depois e o levantamento com os numeros.
/// </summary>
/// <remarks>
/// <para>
/// Como <c>artifacts/</c> esta no <c>.gitignore</c>, a evidencia <b>nao</b> e
/// versionada — ela e regenerada rodando este teste. O que fica versionado sao
/// as classes de teste de comando e de gravacao, que medem os mesmos fatos.
/// </para>
/// <para>
/// <b>Estes testes medem coisas de verdade.</b> Cada um assere a regra de ouro
/// (o prefixo do salvo e byte-identico ao original), que o content stream
/// original continua intacto nas operacoes que so acrescentam, e que a leitura
/// de volta ve o resultado. Sem essas assercoes seriam geradores de arquivo
/// disfarcados.
/// </para>
/// <para>
/// <b>Os tres documentos, um por promessa do DoD.</b> <c>hard-08</c> tem uma
/// imagem XObject <b>e</b> uma inline na mesma pagina — e o unico arquivo em que
/// apagar uma prova que a outra ficou. <c>hard-11</c> e um scan cinza cobrindo
/// 91,6% da pagina com camada de OCR: apagar a imagem tem de deixar o texto.
/// <c>hard-15</c> e imagem + 5 blocos de texto, e serve para trocar e mover sem
/// perder o texto.
/// </para>
/// <para>
/// <b>O que o corpus NAO prova, e por que nao se inventa.</b> Nenhum PDF real do
/// corpus tem imagem: os tres arquivos acima sao sinteticos, e as imagens deles
/// sao <b>sem filtro</b> (bytes crus). <c>/DCTDecode</c>, <c>/SMask</c>,
/// <c>ICCBased</c> e CMYK <b>nao tem amostra versionada</b> — os casos
/// correspondentes sao fixture construida dentro do teste, e a lacuna esta
/// registrada em <c>SESSOES/PENDENCIAS.md</c>.
/// </para>
/// </remarks>
public sealed class S14bEvidenceTests
{
    private const string TwoImagesFile = "hard-08-imagens-inline-xobject.pdf";
    private const string ScanFile = "hard-11-scan-com-camada-ocr.pdf";
    private const string MixedFile = "hard-15-misto-imagem-texto.pdf";

    /// <summary>Arquivo com texto e <b>sem imagem nenhuma</b>: a pagina do DoD.</summary>
    private const string NoImageFile = "sample-01-texto-1pagina.pdf";

    private static readonly SKColor Red = new(255, 0, 0);

    private static string Directory =>
        Path.Combine(AnalysisTestSupport.ArtifactsDirectory, "s14b");

    // ================================================== A. remover ----

    [Fact]
    public void Gerar_Evidencia_Remover_Imagem_Em_Documento_Real()
    {
        var dir = EnsureDirectory();
        var linhas = new List<string>();

        // --- hard-08: duas imagens, uma XObject e uma inline.
        var (model, saved, original, originalPath) = EvidenceSupport.Abrir(TwoImagesFile, "remover-hard-08.pdf", dir);
        var page = model.Pages[0];
        Assert.Equal(2, page.ImageObjects.Count);

        var xobject = page.ImageObjects.Single(i => !i.IsInline);
        var inline = page.ImageObjects.Single(i => i.IsInline);

        new DeleteImageCommand(page, xobject).Execute();
        EvidenceSupport.Gravar(saved, model.Pages);

        var relido = new PdfAnalyzer().Analyze(saved).Pages[0];

        // A inline FICOU: e o que prova que o range do Do nao engoliu o vizinho.
        var sobrevivente = Assert.Single(relido.ImageObjects);
        Assert.True(sobrevivente.IsInline, "a imagem que sobrou deveria ser a inline.");

        EvidenceSupport.RegraDeOuro(original, saved);
        linhas.Add($"`{TwoImagesFile}`: apagada a XObject; sobrou a inline (`{sobrevivente.Id}`).");

        // --- hard-08 de novo, agora apagando a inline (o range cobre BI..EI).
        var (model2, saved2, original2, _) = EvidenceSupport.Abrir(TwoImagesFile, "remover-hard-08-inline.pdf", dir);
        var page2 = model2.Pages[0];
        var inline2 = page2.ImageObjects.Single(i => i.IsInline);
        var textoAntes = page2.TextObjects.Count;

        new DeleteImageCommand(page2, inline2).Execute();
        EvidenceSupport.Gravar(saved2, model2.Pages);

        var relido2 = new PdfAnalyzer().Analyze(saved2).Pages[0];

        // Sobrou a XObject, e o texto continua la: apagar a inline nao pode ter
        // deixado um BI pendurado (o que quebraria a leitura) nem levado o texto.
        Assert.Single(relido2.ImageObjects);
        Assert.False(relido2.ImageObjects[0].IsInline);
        Assert.Equal(textoAntes, relido2.TextObjects.Count);

        EvidenceSupport.RegraDeOuro(original2, saved2);
        linhas.Add($"`{TwoImagesFile}`: apagada a inline (range BI..EI); a XObject e o texto ficaram.");

        // --- hard-11: o scan de 91,6% da pagina, com camada de OCR.
        var (model3, saved3, original3, originalPath3) = EvidenceSupport.Abrir(ScanFile, "remover-hard-11.pdf", dir);
        var page3 = model3.Pages[0];
        var scan = Assert.Single(page3.ImageObjects);
        var textosDoScan = page3.TextObjects.Count;
        Assert.True(textosDoScan > 0, "hard-11 precisa da camada de OCR para esta prova valer.");

        new DeleteImageCommand(page3, scan).Execute();
        EvidenceSupport.Gravar(saved3, model3.Pages);

        var relido3 = new PdfAnalyzer().Analyze(saved3).Pages[0];
        Assert.Empty(relido3.ImageObjects);

        // O texto do OCR continua legivel: apagar o fundo nao pode levar a
        // camada de texto junto.
        Assert.Equal(textosDoScan, relido3.TextObjects.Count);
        using (var antes = PdfDocument.Open(original3))
        using (var depois = PdfDocument.Open(saved3))
        {
            var textoOriginal = antes.GetPage(1).Text;
            Assert.False(string.IsNullOrWhiteSpace(textoOriginal));
            Assert.Equal(textoOriginal, depois.GetPage(1).Text);
        }

        EvidenceSupport.RegraDeOuro(original3, saved3);
        linhas.Add($"`{ScanFile}`: apagado o scan; os {textosDoScan} blocos de texto do OCR ficaram.");

        // --- hard-15: imagem + 5 blocos de texto.
        var (model4, saved4, original4, originalPath4) = EvidenceSupport.Abrir(MixedFile, "remover-hard-15.pdf", dir);
        var page4 = model4.Pages[0];
        var textoAntes15 = page4.TextObjects.Count;
        Assert.Equal(5, textoAntes15);

        new DeleteImageCommand(page4, Assert.Single(page4.ImageObjects)).Execute();
        EvidenceSupport.Gravar(saved4, model4.Pages);

        var relido4 = new PdfAnalyzer().Analyze(saved4).Pages[0];
        Assert.Empty(relido4.ImageObjects);
        Assert.Equal(textoAntes15, relido4.TextObjects.Count);

        EvidenceSupport.RegraDeOuro(original4, saved4);
        linhas.Add($"`{MixedFile}`: apagada a imagem; os {textoAntes15} blocos de texto ficaram.");

        // --- PNG antes/depois e medicao de tinta na pagina mista.
        using var antes4 = EvidenceSupport.Render(originalPath4);
        using var depois4 = EvidenceSupport.Render(saved4);

        EvidenceSupport.SavePng(antes4, Path.Combine(dir, "remover-antes.png"));
        EvidenceSupport.SavePng(depois4, Path.Combine(dir, "remover-depois.png"));

        var caixa = Assert.Single(model4.Pages[0].ImageObjects).BoundingBox;
        var (dentro, fora) = EvidenceSupport.MedirTinta(antes4, depois4, caixa);

        // A imagem sai; o texto que estava por cima dela FICA. Por isso "dentro"
        // nao chega a 1: os pixels do texto sao os mesmos antes e depois.
        Assert.True(dentro > 0.5, $"a tinta mudou so {dentro:P1} dentro da caixa da imagem apagada.");

        // E fora da caixa, nada mudou — nem um pixel. Um writer que
        // redesenhasse a pagina passaria no teste de texto e falharia aqui.
        Assert.Equal(0.0, fora);

        var tintaAntes = EditPixelSupport.InkColor(antes4, caixa);
        var tintaDepois = EditPixelSupport.InkColor(depois4, caixa);
        Assert.True(
            tintaDepois.Count < tintaAntes.Count,
            $"a tinta na caixa deveria ter diminuido: {tintaAntes.Count} -> {tintaDepois.Count}.");

        var report = new StringBuilder();
        report.AppendLine("S14b — remover imagem em documento real (gerado por S14bEvidenceTests)");
        report.AppendLine();
        foreach (var linha in linhas)
        {
            report.AppendLine("- " + linha);
        }

        report.AppendLine();
        report.AppendLine($"medicao de tinta em `{MixedFile}` (caixa {caixa}):");
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"  pixels diferentes DENTRO da caixa : {dentro:P1}"));
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"  pixels diferentes FORA da caixa   : {fora:P1}"));
        report.AppendLine($"  tinta na caixa                    : {tintaAntes.Count} -> {tintaDepois.Count} pixels");
        report.AppendLine("  prefixo byte-identico             : sim (nos quatro arquivos)");
        File.WriteAllText(Path.Combine(dir, "remover.txt"), report.ToString(), new UTF8Encoding(false));
    }

    // ================================================== B. substituir ----

    [Fact]
    public void Gerar_Evidencia_Substituir_Imagem_Em_Documento_Real()
    {
        var dir = EnsureDirectory();
        var (model, saved, original, originalPath) = EvidenceSupport.Abrir(MixedFile, "substituir-hard-15.pdf", dir);
        var page = model.Pages[0];

        var image = Assert.Single(page.ImageObjects);
        Assert.True(image.CanReplaceInPlace, "a imagem do hard-15 deveria ser um XObject redefinivel.");

        // A caixa do hard-15 e 400x760 (proporcao 0,526). A imagem nova e gerada
        // nessa proporcao: sem isso a troca seria recusada pelo filtro de
        // proporcao, e o teste mediria a recusa em vez da gravacao.
        var box = image.BoundingBox;
        var novo = Path.Combine(dir, "novo-logo.png");
        File.WriteAllBytes(novo, EvidenceSupport.SolidPng(40, 76, Red));

        var cmd = new ReplaceImageCommand(image, new ImageReplacement(novo));
        Assert.Equal("FlateDecode", cmd.FilterName);
        cmd.Execute();

        var contentBefore = AnalysisTestSupport.DecodePageContentStreamFromPath(originalPath, 0);
        EvidenceSupport.Gravar(saved, model.Pages);

        EvidenceSupport.RegraDeOuro(original, saved);

        // A troca NAO reescreve o content stream: e o que preserva posicao e
        // tamanho de graca, sem recalcular matriz nenhuma.
        Assert.Equal(
            contentBefore,
            AnalysisTestSupport.DecodePageContentStreamFromPath(saved, 0));

        var relido = new PdfAnalyzer().Analyze(saved).Pages[0];
        var imagem = Assert.Single(relido.ImageObjects);

        Assert.Equal(40, imagem.WidthInSamples);
        Assert.Equal(76, imagem.HeightInSamples);
        Assert.Equal(box, imagem.BoundingBox);
        Assert.Equal(image.ResourceName, imagem.ResourceName);
        Assert.Equal(5, relido.TextObjects.Count);

        using var antes = EvidenceSupport.Render(originalPath);
        using var depois = EvidenceSupport.Render(saved);

        EvidenceSupport.SavePng(antes, Path.Combine(dir, "substituir-antes.png"));
        EvidenceSupport.SavePng(depois, Path.Combine(dir, "substituir-depois.png"));

        // Guarda de vacuidade: a caixa tem de estar SEM vermelho antes, senao
        // "apareceu vermelho" poderia ser tinta que ja estava no arquivo.
        var area = (int)(box.Width * EditPixelSupport.Scale * box.Height * EditPixelSupport.Scale);
        Assert.Equal(0, EditPixelSupport.RedDominantCount(antes, box));

        var vermelho = EditPixelSupport.RedDominantCount(depois, box);
        Assert.True(
            vermelho >= 0.5 * area,
            $"o logo novo cobriu {vermelho} de {area} pixels da caixa preservada.");

        var (dentro, fora) = EvidenceSupport.MedirTinta(antes, depois, box);
        Assert.True(dentro > 0.5, $"a tinta mudou so {dentro:P1} dentro da caixa trocada.");
        Assert.Equal(0.0, fora);

        var report = new StringBuilder();
        report.AppendLine("S14b — substituir imagem em documento real (gerado por S14bEvidenceTests)");
        report.AppendLine();
        report.AppendLine($"arquivo            : {MixedFile}");
        report.AppendLine($"imagem             : {image.Id} {image.WidthInSamples}x{image.HeightInSamples}" +
            $" bpc={image.BitsPerComponent} cs={image.ColorSpace}");
        report.AppendLine($"caixa preservada   : {box}");
        report.AppendLine($"filtro escolhido   : {cmd.FilterName} (do conteudo do arquivo, nao do nome)");
        report.AppendLine($"original           : {original.Length} bytes");
        report.AppendLine($"salvo              : {EvidenceSupport.TamanhoDe(saved)} bytes");
        report.AppendLine($"acrescimo          : {EvidenceSupport.TamanhoDe(saved) - original.Length} bytes");
        report.AppendLine("prefixo byte-identico: sim");
        report.AppendLine("content stream original: byte a byte o mesmo (verificado)");
        report.AppendLine();
        report.AppendLine("medicao de tinta:");
        report.AppendLine($"  pixels vermelhos na caixa (antes) : 0 de {area}");
        report.AppendLine($"  pixels vermelhos na caixa (depois): {vermelho} de {area}");
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"  pixels diferentes DENTRO da caixa : {dentro:P1}"));
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"  pixels diferentes FORA da caixa   : {fora:P1}"));
        File.WriteAllText(Path.Combine(dir, "substituir.txt"), report.ToString(), new UTF8Encoding(false));
    }

    // ================================================== C. mover ----

    [Fact]
    public void Gerar_Evidencia_Mover_Imagem_Em_Documento_Real()
    {
        var dir = EnsureDirectory();
        var (model, saved, original, originalPath) = EvidenceSupport.Abrir(MixedFile, "mover-hard-15.pdf", dir);
        var page = model.Pages[0];

        var image = Assert.Single(page.ImageObjects);
        Assert.True(image.CanTransform, "a imagem do hard-15 deveria ter cm proprio dentro de um q.");

        var contentBefore = Encoding.Latin1.GetString(
            AnalysisTestSupport.DecodePageContentStreamFromPath(originalPath, 0));

        var de = image.BoundingBox;
        new MoveImageCommand(image, dx: 40, dy: -20).Execute();
        var para = image.CurrentBounds;
        Assert.Equal(de.Offset(40, -20), para);

        EvidenceSupport.Gravar(saved, model.Pages);
        EvidenceSupport.RegraDeOuro(original, saved);

        var contentAfter = Encoding.Latin1.GetString(
            AnalysisTestSupport.DecodePageContentStreamFromPath(saved, 0));

        // A edicao ficou confinada ao cm: devolver os operandos antigos ao stream
        // novo tem de reconstruir o stream original BYTE A BYTE.
        var operandosAntes = $"{EvidenceSupport.Num(de.Width)} 0 0 {EvidenceSupport.Num(de.Height)} {EvidenceSupport.Num(de.Left)} {EvidenceSupport.Num(de.Bottom)} cm";
        var operandosDepois = $"{EvidenceSupport.Num(para.Width)} 0 0 {EvidenceSupport.Num(para.Height)} {EvidenceSupport.Num(para.Left)} {EvidenceSupport.Num(para.Bottom)} cm";
        Assert.NotEqual(contentBefore, contentAfter);
        Assert.Equal(contentBefore, contentAfter.Replace(operandosDepois, operandosAntes, StringComparison.Ordinal));

        var relido = new PdfAnalyzer().Analyze(saved).Pages[0];
        var imagem = Assert.Single(relido.ImageObjects);
        Assert.Equal(para, imagem.BoundingBox);
        Assert.Equal(5, relido.TextObjects.Count);

        using var antes = EvidenceSupport.Render(originalPath);
        using var depois = EvidenceSupport.Render(saved);

        EvidenceSupport.SavePng(antes, Path.Combine(dir, "mover-antes.png"));
        EvidenceSupport.SavePng(depois, Path.Combine(dir, "mover-depois.png"));

        // A regiao que a operacao tinha direito de tocar e a UNIAO das duas
        // caixas: o lugar de onde a imagem saiu e o lugar para onde ela foi.
        var tocada = de.Union(para);

        var (dentro, fora) = EvidenceSupport.MedirTinta(antes, depois, tocada);
        Assert.True(dentro > 0.1, $"a tinta praticamente nao mudou: {dentro:P1} na uniao das caixas.");
        Assert.Equal(0.0, fora);

        // <b>As duas FAIXAS, e nao a uniao.</b> A imagem do hard-15 e um degrade
        // de 4x4 esticado em 400x760: deslocar 40 pt desloca o degrade em 10% da
        // largura, e a maior parte da area sobreposta continua parecida (medido:
        // 47,5% na uniao). Um limiar sobre a uniao seria um numero escolhido a
        // dedo. As faixas nao: cada uma esta dentro de UMA caixa e fora da outra,
        // entao ali a imagem esta presente num render e ausente no outro, e a
        // diferenca tem de ser praticamente total.
        var faixaDeixada = ModelBounds.FromEdges(de.Left, de.Bottom, Math.Min(de.Right, para.Left), de.Top);
        var faixaOcupada = ModelBounds.FromEdges(
            para.Left, para.Bottom, para.Right, Math.Min(para.Top, de.Bottom));

        // Guarda de vacuidade: se o deslocamento nao deixasse faixa nenhuma, as
        // duas medicoes abaixo nao mediriam nada.
        Assert.False(faixaDeixada.IsEmpty, "o deslocamento nao deixou faixa desocupada na origem.");
        Assert.False(faixaOcupada.IsEmpty, "o deslocamento nao deixou faixa nova no destino.");

        var saiuDe = EditPixelSupport.DiffRatioInside(
            antes, depois, EditPixelSupport.ToPixels(faixaDeixada, antes.Height));
        var chegouEm = EditPixelSupport.DiffRatioInside(
            antes, depois, EditPixelSupport.ToPixels(faixaOcupada, antes.Height));

        Assert.True(saiuDe > 0.9, $"a tinta saiu de so {saiuDe:P1} da faixa que a imagem deixou.");
        Assert.True(chegouEm > 0.9, $"a tinta chegou em so {chegouEm:P1} da faixa nova.");

        var report = new StringBuilder();
        report.AppendLine("S14b — mover imagem em documento real (gerado por S14bEvidenceTests)");
        report.AppendLine();
        report.AppendLine($"arquivo          : {MixedFile}");
        report.AppendLine($"caixa de origem  : {de}");
        report.AppendLine($"caixa de destino : {para}");
        report.AppendLine($"cm gravado       : {operandosDepois}");
        report.AppendLine($"original         : {original.Length} bytes");
        report.AppendLine($"salvo            : {EvidenceSupport.TamanhoDe(saved)} bytes");
        report.AppendLine("prefixo byte-identico: sim");
        report.AppendLine("stream, fora do cm: byte a byte o mesmo (verificado)");
        report.AppendLine();
        report.AppendLine("medicao de tinta (faixas que cada imagem ocupa sozinha):");
        report.AppendLine($"  faixa deixada na origem : {faixaDeixada}");
        report.AppendLine($"  faixa nova no destino   : {faixaOcupada}");
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"  tinta que SAIU da faixa deixada  : {saiuDe:P1}"));
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"  tinta que CHEGOU na faixa nova   : {chegouEm:P1}"));
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"  uniao das duas caixas (degrade)  : {dentro:P1}"));
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"  FORA das duas caixas (+{EvidenceSupport.BleedPixels}px de folga): {fora:P1}"));
        File.WriteAllText(Path.Combine(dir, "mover.txt"), report.ToString(), new UTF8Encoding(false));
    }

    // ================================================== D. inserir ----

    [Fact]
    public void Gerar_Evidencia_Inserir_Imagem_Em_Documento_Real()
    {
        var dir = EnsureDirectory();
        var (model, saved, original, originalPath) = EvidenceSupport.Abrir(NoImageFile, "inserir-sample-01.pdf", dir);
        var page = model.Pages[0];

        // Guarda de vacuidade: o arquivo tem de ser mesmo uma pagina sem imagem,
        // senao "a imagem apareceu" nao prova insercao nenhuma.
        Assert.Empty(page.ImageObjects);
        Assert.Empty(page.InsertedImageObjects);

        var textoAntes = page.TextObjects.Count;
        Assert.True(textoAntes > 0, $"{NoImageFile} precisa ter texto para a guarda do DoD valer.");

        var contentBefore = AnalysisTestSupport.DecodePageContentStreamFromPath(originalPath, 0);

        var png = Path.Combine(dir, "bloco-novo.png");
        File.WriteAllBytes(png, EvidenceSupport.SolidPng(120, 80, Red));

        var box = new ModelBounds(200, 400, 160, 120);
        var cmd = new InsertImageCommand(page, box, png);
        cmd.Execute();

        EvidenceSupport.Gravar(saved, model.Pages);
        EvidenceSupport.RegraDeOuro(original, saved);

        // O DoD: "inserir imagem em pagina sem imagem funciona e NAO ALTERA o
        // texto existente". O content stream original byte a byte e a prova.
        Assert.Equal(
            contentBefore,
            AnalysisTestSupport.DecodePageContentStreamFromPath(saved, 0));

        // E o desenho novo foi para um stream PROPRIO, anexado depois.
        var anexado = Encoding.Latin1.GetString(
            AnalysisTestSupport.DecodePageContentStreamFromPath(saved, 0, streamIndex: 1));
        Assert.Contains("cm", anexado, StringComparison.Ordinal);
        Assert.Contains(" Do", anexado, StringComparison.Ordinal);
        Assert.Contains("/PSI", anexado, StringComparison.Ordinal);

        var relido = new PdfAnalyzer().Analyze(saved).Pages[0];
        var inserida = Assert.Single(relido.ImageObjects);

        Assert.Equal(120, inserida.WidthInSamples);
        Assert.Equal(80, inserida.HeightInSamples);
        Assert.Equal(box, inserida.BoundingBox);
        Assert.Equal(textoAntes, relido.TextObjects.Count);

        using var antes = EvidenceSupport.Render(originalPath);
        using var depois = EvidenceSupport.Render(saved);

        EvidenceSupport.SavePng(antes, Path.Combine(dir, "inserir-antes.png"));
        EvidenceSupport.SavePng(depois, Path.Combine(dir, "inserir-depois.png"));

        // Guarda de vacuidade: a pagina nao tinha imagem NENHUMA, entao nao pode
        // haver vermelho na caixa antes.
        var area = (int)(box.Width * EditPixelSupport.Scale * box.Height * EditPixelSupport.Scale);
        Assert.Equal(0, EditPixelSupport.RedDominantCount(antes, box));

        var vermelho = EditPixelSupport.RedDominantCount(depois, box);
        Assert.True(
            vermelho >= 0.95 * area,
            $"o bloco novo cobriu {vermelho} de {area} pixels da caixa desenhada.");

        // O DoD em pixels: "inserir imagem em pagina sem imagem funciona e NAO
        // ALTERA o texto existente". Fora da caixa desenhada, zero pixels
        // diferentes - o texto inteiro esta intacto.
        var (dentro, fora) = EvidenceSupport.MedirTinta(antes, depois, box);
        Assert.Equal(0.0, fora);

        var report = new StringBuilder();
        report.AppendLine("S14b — inserir imagem em documento real (gerado por S14bEvidenceTests)");
        report.AppendLine();
        report.AppendLine($"arquivo            : {NoImageFile}");
        report.AppendLine($"caixa desenhada    : {box}");
        report.AppendLine($"imagem             : {inserida.WidthInSamples}x{inserida.HeightInSamples} (do arquivo)");
        report.AppendLine($"dpi efetivo        : {inserida.EffectiveDpi.ToString("0.#", CultureInfo.InvariantCulture)}");
        report.AppendLine($"blocos de texto    : {textoAntes} antes, {relido.TextObjects.Count} depois");
        report.AppendLine($"original           : {original.Length} bytes");
        report.AppendLine($"salvo              : {EvidenceSupport.TamanhoDe(saved)} bytes");
        report.AppendLine($"acrescimo          : {EvidenceSupport.TamanhoDe(saved) - original.Length} bytes");
        report.AppendLine("prefixo byte-identico: sim");
        report.AppendLine("content stream original: byte a byte o mesmo (verificado)");
        report.AppendLine();
        report.AppendLine("trecho anexado:");
        report.AppendLine(anexado.TrimEnd());
        report.AppendLine();
        report.AppendLine("medicao de tinta:");
        report.AppendLine($"  pixels vermelhos na caixa (antes) : 0 de {area}");
        report.AppendLine($"  pixels vermelhos na caixa (depois): {vermelho} de {area}");
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"  pixels diferentes FORA da caixa   : {fora:P1} (o texto inteiro intacto)"));
        File.WriteAllText(Path.Combine(dir, "inserir.txt"), report.ToString(), new UTF8Encoding(false));
    }

    // ================================================== apoio ----
    //
    // A copia do corpus, a gravacao, a regra de ouro e a medicao de tinta sairam
    // daqui para `EvidenceSupport` na S14c: os mesmos fatos passaram a ser medidos
    // em dois arquivos de evidencia, e duas copias da mesma conta divergem. O que
    // sobra nesta classe e o que e proprio dela — os quatro cenarios e os
    // relatorios.

    private static string EnsureDirectory()
    {
        var dir = Directory;
        System.IO.Directory.CreateDirectory(dir);
        return dir;
    }
}
