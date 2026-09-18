using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Analysis;
using SkiaSharp;
using UglyToad.PdfPig;
using Xunit;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// S14 tarefa 3 — <b>embutir a fonte nova</b>: o writer cria objetos
/// (<c>/FontFile2</c>, <c>/FontDescriptor</c>, <c>/Font</c>) e redefine
/// <c>/Resources</c> de quem desenha o texto.
/// </summary>
/// <remarks>
/// <para>
/// <b>O caso do corpus.</b> <c>hard-09-fontes-std14-subset.pdf</c> tem
/// <c>/F2 = /ABCDEE+ArialMT</c> com <c>/FirstChar 32 /LastChar 126</c>: 'ç'
/// (<c>0xE7</c>) esta <b>fora</b> da faixa, logo o glifo nao existe na fonte do
/// PDF. Escrever o byte daria um quadrado vazio descoberto so depois de salvar —
/// e o unico caminho correto e trocar de fonte.
/// </para>
/// <para>
/// <b>Como a evidencia e medida.</b> "O caractere apareceu" nao se prova lendo o
/// texto de volta: o PdfPig le o que o arquivo diz, nao o que o leitor desenha.
/// Prova-se por <b>tinta renderizada</b>, com <b>par de assercoes</b> — a regiao
/// a direita do texto original esta vazia antes e tem tinta depois. Assercao
/// unica que passa com o arquivo intocado e a armadilha classica desta familia
/// de teste.
/// </para>
/// </remarks>
public sealed class FontEmbeddingTests
{
    private const string NarrowSubsetFile = "hard-09-fontes-std14-subset.pdf";

    /// <summary>Texto com 'ç' — o glifo que o subset estreito nao tem.</summary>
    private const string TextWithCedilla = "ArialMT com prefixo de subset ABCDEE+ com cedilha: çç";

    /// <summary>Pixels por ponto na renderizacao das provas de tinta.</summary>
    private const double Scale = 2.0;

    private const string SyntheticPageContent = "BT /F1 12 Tf 20 100 Td (Pagina) Tj ET";
    private const string SyntheticXObjectContent = "BT /FX 12 Tf 20 50 Td (Dentro) Tj ET";

    private static readonly Encoding Latin1 = Encoding.Latin1;

    private static TextEngine Engine() => new();

    // ===================================================================
    //  A. O plano (TextEngine + resolvedor real)
    // ===================================================================

    [Fact]
    public void SubsetEstreito_DetectaGlifoAusenteEPlanejaEmbutir()
    {
        var obj = AnalysisTestSupport.TextContaining(NarrowSubsetFile, "ArialMT com prefixo");

        // Guarda de vacuidade da premissa: a fonte e um subset que declara a
        // faixa que exclui o 'ç'. O corpus NAO tem /Widths — se a leitura da
        // faixa voltar a depender dele, esta guarda acusa antes das outras.
        Assert.NotNull(obj.Font);
        Assert.True(obj.Font!.IsSubset, "o corpus mudou: /F2 deixou de ser subset");
        Assert.True(obj.Font.FirstChar >= 0, "a fonte do corpus perdeu /FirstChar");
        Assert.True(obj.Font.IsGlyphAbsentFor(0xE7), "o corpus mudou: 'ç' deixou de estar fora da faixa");
        Assert.True(obj.RawFontSize > 0, "o Tf cru nao foi capturado pelo analyzer");

        var plan = Engine().Edit(obj, TextWithCedilla);

        Assert.Equal(TextEditLevel.FontReconstruction, plan.Level);
        Assert.True(plan.CanApply, $"nao ficou aplicavel: {plan.Warning}");
        Assert.NotNull(plan.EmbeddedFont);
        Assert.NotNull(plan.Substitution);
        Assert.True(plan.Substitution!.EmbeddingAllowed);
        Assert.Equal(TextEncodingKind.Literal, plan.EncodingKind);
        Assert.Empty(plan.MissingGlyphs);

        // O texto foi normalizado para NFC: a cedilha e um caractere, nao dois.
        Assert.Contains('ç', plan.NewText);
        Assert.DoesNotContain('\u0327', plan.NewText);

        // O recurso original tem de ser conhecido para o writer poder voltar a ele.
        Assert.Equal("F2", plan.EmbeddedFont!.OriginalResourceName);
    }

    [Fact]
    public void CedilhaPrecompostaEComposta_ProduzemOMesmoPlano()
    {
        // Armadilha nº 5: 'ç' chega como U+00E7 ou como 'c' + U+0327 conforme o
        // teclado. Normalizados para NFC, os dois tem de dar o MESMO byte.
        var obj = AnalysisTestSupport.TextContaining(NarrowSubsetFile, "ArialMT com prefixo");

        var precomposta = Engine().Edit(obj, "cedilha pre: \u00E7\u00E7");
        var composta = Engine().Edit(obj, "cedilha pre: c\u0327c\u0327");

        Assert.True(precomposta.CanApply, precomposta.Warning);
        Assert.True(composta.CanApply, composta.Warning);
        Assert.Equal(precomposta.NewText, composta.NewText);
        Assert.Equal(precomposta.EncodedBytes, composta.EncodedBytes);
        Assert.Equal(precomposta.EmbeddedFont!.Family, composta.EmbeddedFont!.Family);
    }

    [Fact]
    public void SemTfCru_Recusa()
    {
        // Sem o Tf cru nao ha como reemitir o operador com a fonte nova. Gravar o
        // tamanho efetivo aplicaria Tm e o CTM uma segunda vez.
        var obj = MakeObject(rawFontSize: 0);
        var plan = Engine().Edit(obj, "texto com ç");

        Assert.False(plan.CanApply);
        Assert.Equal(TextEditLevel.FontReconstruction, plan.Level);
        Assert.Contains("Tf cru", plan.Warning!);
    }

    [Fact]
    public void MetricasDivergentes_Recusa()
    {
        // Armadilha nº 1: fonte substituta com largura diferente desloca o resto
        // da linha. Sem recalcular as posicoes seguintes, recusar e o certo.
        var obj = MakeObject();
        var engine = new TextEngine(new StubResolver(metricCompatible: false, embeddingAllowed: true));

        var plan = engine.Edit(obj, "texto com ç");

        Assert.False(plan.CanApply);
        Assert.Equal(TextEditLevel.FontReconstruction, plan.Level);
        Assert.Contains("metricas", plan.Warning!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LicencaRestrita_Recusa()
    {
        var obj = MakeObject();
        var engine = new TextEngine(new StubResolver(metricCompatible: true, embeddingAllowed: false));

        var plan = engine.Edit(obj, "texto com ç");

        Assert.False(plan.CanApply);
        Assert.Equal(TextEditLevel.FontReconstruction, plan.Level);
        Assert.Contains("licenca", plan.Warning!, StringComparison.OrdinalIgnoreCase);
    }

    // ===================================================================
    //  B. A gravacao (corpus real, ponta a ponta)
    // ===================================================================

    [Fact]
    public void PlanoDeEmbutir_Grava_EPdfPigLeOCaractere()
    {
        var (original, saved, _, _) = ApplyEmbeddingEdit();

        try
        {
            using var document = PdfDocument.Open(saved);
            var text = string.Concat(document.GetPage(1).Letters.Select(l => l.Value));

            Assert.Contains("ç", text);
            Assert.DoesNotContain('\uFFFD', text);

            // O arquivo cresceu: os objetos da fonte foram anexados.
            Assert.True(
                new FileInfo(saved).Length > new FileInfo(original).Length,
                "o PDF salvo nao cresceu: a fonte nao foi embutida");
        }
        finally
        {
            File.Delete(saved);
        }
    }

    [Fact]
    public void PdfSalvo_PrefixoOriginalByteIdentico()
    {
        // A regra de ouro: tudo o que veio antes do anexo tem de ser byte a byte
        // o arquivo original. Vale tambem quando objetos NOVOS sao criados.
        var (original, saved, _, _) = ApplyEmbeddingEdit();

        try
        {
            var originalBytes = File.ReadAllBytes(original);
            var savedBytes = File.ReadAllBytes(saved);

            Assert.True(savedBytes.Length > originalBytes.Length);
            Assert.Equal(originalBytes, savedBytes.Take(originalBytes.Length).ToArray());
        }
        finally
        {
            File.Delete(saved);
        }
    }

    [Fact]
    public void PdfSalvo_TemFontFile2EFonteNovaNoResourcesDaPagina()
    {
        var (_, saved, _, _) = ApplyEmbeddingEdit();

        try
        {
            var text = Latin1.GetString(File.ReadAllBytes(saved));

            // Os tres objetos da S14 existem.
            Assert.Contains("/FontFile2", text);
            Assert.Contains("/Type /FontDescriptor", text);
            Assert.Contains("/Subtype /TrueType", text);
            Assert.Contains("/Length1 ", text);

            // O recurso novo esta declarado e aponta para um objeto que E uma fonte.
            var fontObjectNumber = FontObjectNumberForResource(text, "PSF0");
            Assert.True(fontObjectNumber > 0, "o /PSF0 nao esta declarado nos /Resources");

            var fontObject = ObjectText(text, fontObjectNumber);
            Assert.Contains("/Subtype /TrueType", fontObject);
            Assert.Contains("/Encoding /WinAnsiEncoding", fontObject);
            Assert.Contains("/FontDescriptor", fontObject);

            // E o descritor aponta para o arquivo embutido.
            var descriptorNumber = ReferencedObjectNumber(fontObject, "/FontDescriptor");
            Assert.Contains("/FontFile2", ObjectText(text, descriptorNumber));
        }
        finally
        {
            File.Delete(saved);
        }
    }

    [Fact]
    public void TextoNaoEditado_MantemAFonteOriginal()
    {
        // Armadilha nº 8: a fonte nova atende SO o texto novo. As outras tres
        // linhas continuam com /F1, /F3 e /F4.
        var (_, saved, _, _) = ApplyEmbeddingEdit();

        try
        {
            var content = Latin1.GetString(AnalysisTestSupport.DecodePageContentStreamFromPath(saved, 0));

            Assert.Contains("(Helvetica Standard-14 nao embutida) Tj", content);
            Assert.Contains("(Times-Roman com Differences no encoding) Tj", content);
            Assert.Contains("(Courier monoespacada) Tj", content);

            // A linha editada comeca com a fonte nova e volta para /F2 no fim.
            Assert.Contains("/PSF0 ", content);
            Assert.Contains("/F2 ", content);

            // Nenhuma linha nao editada foi reescrita com a fonte nova.
            Assert.Equal(1, CountOccurrences(content, "/PSF0 "));
        }
        finally
        {
            File.Delete(saved);
        }
    }

    [Fact]
    public void WidthsDaFonteNova_CobremACedilha()
    {
        // O risco registrado no BLOQUEIOS: /Widths errado produz texto
        // "aceitavel" no editor e quebrado em qualquer outro leitor.
        var (_, saved, _, _) = ApplyEmbeddingEdit();

        try
        {
            var text = Latin1.GetString(File.ReadAllBytes(saved));
            var fontObjectNumber = FontObjectNumberForResource(text, "PSF0");
            var widths = ReadWidthsArray(ObjectText(text, fontObjectNumber), out var firstChar, out var lastChar);

            Assert.True(widths.Count > 0, "o PDF salvo nao tem /Widths");
            Assert.Equal(lastChar - firstChar + 1, widths.Count);

            var cedilla = widths[0xE7 - firstChar];
            Assert.True(cedilla > 0, "largura da cedilha saiu zero — o glifo nao seria desenhado");

            // Sanidade: 'A' tambem tem largura, e nao e o mesmo numero por
            // coincidencia de um array constante.
            var a = widths['A' - firstChar];
            Assert.True(a > 0);
            Assert.NotEqual(a, cedilla);
        }
        finally
        {
            File.Delete(saved);
        }
    }

    [Fact]
    public void Reprodutibilidade_MesmaEdicaoEscolheAMesmaFonte()
    {
        // Armadilha nº 12: sem isso o resultado muda entre sessoes.
        var obj = AnalysisTestSupport.TextContaining(NarrowSubsetFile, "ArialMT com prefixo");

        var first = Engine().Edit(obj, TextWithCedilla);
        var second = Engine().Edit(obj, TextWithCedilla);

        Assert.Equal(first.EmbeddedFont!.Family, second.EmbeddedFont!.Family);
        Assert.Equal(first.EmbeddedFont!.FontFilePath, second.EmbeddedFont!.FontFilePath);
        Assert.Equal(first.EncodedBytes, second.EncodedBytes);
    }

    // ===================================================================
    //  C. Evidencia por pixel: o glifo aparece de fato
    // ===================================================================

    [Fact]
    public void PdfSalvo_PdfiumDesenhaOGlyfoNovo()
    {
        var (original, saved, obj, _) = ApplyEmbeddingEdit();

        try
        {
            using var before = Render(original);
            using var after = Render(saved);

            Assert.Equal(before.Width, after.Width);
            Assert.Equal(before.Height, after.Height);

            // A faixa da linha vem do modelo (as LINHAS concordam: medido, a
            // caixa do modelo da linhas 156..221 e a tinta esta em 160..219).
            var band = ToPixels(obj.BoundingBox, before.Height);

            // Onde a linha TERMINA vem da tinta, nao do modelo — ver o porque em
            // RightmostInk.
            var lineEnd = RightmostInk(before, band);
            Assert.True(lineEnd > 0, "nao ha tinta na faixa da linha original");

            // Sonda: a faixa logo a direita do fim da linha, na altura dela.
            var region = new PixelRect(
                lineEnd + 4,
                band.Y0,
                lineEnd + 4 + (int)(80 * Scale),
                band.Y1);

            var inkBefore = DarkRatioIn(before, region);
            var inkAfter = DarkRatioIn(after, region);

            // Controle: sem a edicao a regiao esta vazia. Se isto falhar, a regiao
            // esta mal escolhida e a assercao seguinte nao provaria nada.
            Assert.True(
                inkBefore < 0.001,
                $"controle falhou: a regiao ja tinha tinta antes da edicao ({inkBefore:P3})");

            Assert.True(
                inkAfter > 0.002,
                $"o glifo novo nao foi desenhado: tinta na regiao = {inkAfter:P4}");
        }
        finally
        {
            File.Delete(saved);
        }
    }

    [Fact]
    public void PdfSalvo_RestoDaPaginaNaoMuda()
    {
        // O pixel diff da S13 continua valendo: o incremental acrescenta objetos
        // e nao pode mexer no que ja estava na pagina.
        var (original, saved, obj, _) = ApplyEmbeddingEdit();

        try
        {
            using var before = Render(original);
            using var after = Render(saved);

            // A linha inteira mais a faixa a direita onde os caracteres novos
            // caem. Em pixels, com a mesma escala do render.
            var edited = new ModelBounds(
                obj.BoundingBox.Left - 2,
                obj.BoundingBox.Bottom - 6,
                obj.BoundingBox.Width + 64,
                obj.BoundingBox.Height + 12);

            var outside = DiffRatio(before, after, ToPixels(edited, before.Height));

            Assert.True(
                outside <= 0.005,
                $"o resto da pagina mudou: {outside:P3} dos pixels fora da regiao editada");
        }
        finally
        {
            File.Delete(saved);
        }
    }

    // ===================================================================
    //  D. Writer sintetico: /Resources indireto, XObject e revalidacao
    // ===================================================================

    [Fact]
    public void ResourcesIndireto_RedefineOObjetoDeResourcesSemTocarNaPagina()
    {
        // Com /Resources indireto o writer reusa o numero do objeto: a pagina
        // fica byte-identica — a forma mais barata de preservar o prefixo.
        var pdf = BuildSyntheticPdf(indirectResources: true, withXObject: false);
        var source = Path.Combine(Path.GetTempPath(), $"s14-ind-{Guid.NewGuid():N}.pdf");
        var output = source + ".out.pdf";
        File.WriteAllBytes(source, pdf);

        try
        {
            var (start, end) = LiteralRange(SyntheticPageContent);
            var plan = MakeEmbeddedPlan("p0/c0", start, end, "Recursos indiretos ç", resourceName: "F1");

            new IncrementalPatchWriter().Apply(source, output, [plan]);

            var savedText = Latin1.GetString(File.ReadAllBytes(output));

            // O dicionario de /Resources ganhou o recurso novo, preservando /F1.
            Assert.Contains("/Font << /F1 5 0 R /PSF0 ", savedText);

            using var document = PdfDocument.Open(output);
            Assert.Equal(1, document.NumberOfPages);
            Assert.Contains("ç", string.Concat(document.GetPage(1).Letters.Select(l => l.Value)));
        }
        finally
        {
            File.Delete(source);
            if (File.Exists(output)) File.Delete(output);
        }
    }

    [Fact]
    public void FormXObject_FonteVaiParaOResourcesDoXObject()
    {
        // Armadilha nº 7: o recurso novo vai para QUEM desenha o texto. Se a
        // fonte entrasse no /Resources da pagina, o XObject nao a enxergaria.
        var pdf = BuildSyntheticPdf(indirectResources: false, withXObject: true);
        var source = Path.Combine(Path.GetTempPath(), $"s14-xobj-{Guid.NewGuid():N}.pdf");
        var output = source + ".out.pdf";
        File.WriteAllBytes(source, pdf);

        try
        {
            var (start, end) = LiteralRange(SyntheticXObjectContent);
            var plan = MakeEmbeddedPlan("p0/c0/Fm1", start, end, "Dentro do XObject ç", resourceName: "FX");

            new IncrementalPatchWriter().Apply(source, output, [plan]);

            var savedText = Latin1.GetString(File.ReadAllBytes(output));

            // O /Resources do XObject ganhou o recurso novo...
            Assert.Contains("/Font << /FX 5 0 R /PSF0 ", savedText);

            // ...e o dicionario do XObject manteve o que nao era para mexer.
            Assert.Contains("/Subtype /Form", savedText);
            Assert.Contains("/BBox", savedText);

            // O /Resources da pagina NAO recebeu o recurso.
            var pageFonts = ResourceFontDictionary(savedText, "/MediaBox");
            Assert.DoesNotContain("PSF0", pageFonts);

            using var document = PdfDocument.Open(output);
            Assert.Equal(1, document.NumberOfPages);
        }
        finally
        {
            File.Delete(source);
            if (File.Exists(output)) File.Delete(output);
        }
    }

    [Fact]
    public void FormXObject_SemResourcesProprio_CopiaOsDaPagina()
    {
        // O mesmo caso do teste acima, um passo mais fundo: o XObject pode NAO
        // declarar /Resources. Ele nao tem /Parent — por especificacao herda os
        // /Resources da PAGINA onde e desenhado.
        //
        // O defeito que este teste pega: procurar /Parent no XObject devolve
        // vazio, o writer cria um /Resources do zero e o /FX que o proprio
        // XObject usa deixa de existir. O arquivo salvo abre sem erro e desenha
        // errado — corrupcao silenciosa, o pior tipo.
        var pdf = BuildSyntheticPdf(
            indirectResources: false, withXObject: true, xObjectOwnResources: false);

        var source = Path.Combine(Path.GetTempPath(), $"s14-herd-{Guid.NewGuid():N}.pdf");
        var output = source + ".out.pdf";
        File.WriteAllBytes(source, pdf);

        try
        {
            var (start, end) = LiteralRange(SyntheticXObjectContent);
            var plan = MakeEmbeddedPlan("p0/c0/Fm1", start, end, "Herdado ç", resourceName: "FX");

            new IncrementalPatchWriter().Apply(source, output, [plan]);

            var savedText = Latin1.GetString(File.ReadAllBytes(output));

            // O /Resources copiado trouxe o /FX herdado junto com o recurso novo.
            Assert.Contains("/Font << /F1 5 0 R /FX 5 0 R /PSF0 ", savedText);

            // O /XObject da pagina tambem veio: sem ele o proprio /Fm1 se perde.
            Assert.Contains("/XObject << /Fm1 6 0 R >>", savedText);

            // A pagina continua intacta.
            Assert.DoesNotContain("PSF0", ResourceFontDictionary(savedText, "/MediaBox"));

            using var document = PdfDocument.Open(output);
            Assert.Equal(1, document.NumberOfPages);
            Assert.Contains("ç", string.Concat(document.GetPage(1).Letters.Select(l => l.Value)));
        }
        finally
        {
            File.Delete(source);
            if (File.Exists(output)) File.Delete(output);
        }
    }

    [Fact]
    public void Writer_RevalidaLicencaERecusaSemGravar()
    {
        // A politica nao pode depender de uma checagem feita minutos antes, em
        // outro objeto: entre planejar e salvar a fonte pode ter mudado.
        var restrictedFont = Path.Combine(Path.GetTempPath(), $"s14-restrito-{Guid.NewGuid():N}.ttf");
        File.WriteAllBytes(restrictedFont, BuildSfntWithFsType(FontEmbeddingPolicy.RestrictedLicense));

        var pdf = BuildSyntheticPdf(indirectResources: false, withXObject: false);
        var source = Path.Combine(Path.GetTempPath(), $"s14-lic-{Guid.NewGuid():N}.pdf");
        var output = source + ".out.pdf";
        File.WriteAllBytes(source, pdf);

        try
        {
            var (start, end) = LiteralRange(SyntheticPageContent);
            var plan = MakeEmbeddedPlan("p0/c0", start, end, "Texto ç", "F1", restrictedFont);

            var error = Assert.Throws<NotSupportedException>(
                () => new IncrementalPatchWriter().Apply(source, output, [plan]));

            Assert.Contains("nao pode ser embutida", error.Message);
            Assert.False(File.Exists(output), "o writer gravou mesmo tendo recusado a licenca");
        }
        finally
        {
            File.Delete(restrictedFont);
            File.Delete(source);
            if (File.Exists(output)) File.Delete(output);
        }
    }

    // ===================================================================
    //  Apoio
    // ===================================================================

    /// <summary>
    /// Edita o caso do corpus ponta a ponta e devolve os caminhos.
    /// </summary>
    /// <remarks>
    /// Guarda de vacuidade embutida: se o corpus deixar de ter o caso (fonte
    /// estreita sem 'ç'), o teste <b>falha</b> em vez de passar sem medir.
    /// </remarks>
    private static (string Original, string Saved, TextObject Object, TextEditPlan Plan) ApplyEmbeddingEdit()
    {
        var obj = AnalysisTestSupport.TextContaining(NarrowSubsetFile, "ArialMT com prefixo");
        var plan = Engine().Edit(obj, TextWithCedilla);

        Assert.True(plan.CanApply, $"o plano de embutir nao ficou aplicavel: {plan.Warning}");
        Assert.NotNull(plan.EmbeddedFont);

        var original = AnalysisTestSupport.CorpusPath(NarrowSubsetFile);
        var saved = Path.Combine(Path.GetTempPath(), $"s14-embed-{Guid.NewGuid():N}.pdf");
        File.Copy(original, saved, overwrite: true);

        new IncrementalPatchWriter().Apply(saved, saved, [plan]);
        return (original, saved, obj, plan);
    }

    private static SKBitmap Render(string path)
    {
        using var document = new PdfiumDocumentService().Open(path);
        return document.RenderPage(0, Scale);
    }

    /// <summary>Converte uma caixa em pontos PDF (Y para cima) para pixels (Y para baixo).</summary>
    /// <remarks>
    /// <b>Sem isto a medida mente.</b> A caixa do modelo esta em pontos e o
    /// bitmap em <see cref="Scale"/> pixels por ponto: usar a caixa crua como
    /// retangulo de pixels erra por um fator de dois — o controle do teste de
    /// tinta olharia uma regiao que nao tem relacao com o texto.
    /// </remarks>
    private static PixelRect ToPixels(ModelBounds box, int bitmapHeight)
    {
        var x0 = (int)Math.Floor(box.Left * Scale);
        var x1 = (int)Math.Ceiling(box.Right * Scale);
        var yTop = (int)Math.Floor(bitmapHeight - (box.Top * Scale));
        var yBottom = (int)Math.Ceiling(bitmapHeight - (box.Bottom * Scale));

        return new PixelRect(
            Math.Max(0, x0),
            Math.Max(0, yTop),
            x1,
            Math.Max(0, yBottom));
    }

    /// <summary>
    /// Coluna do pixel escuro mais a direita dentro da faixa, ou <c>-1</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Ancorar na tinta, nao no modelo.</b> Medido em <c>hard-09</c>: o
    /// retangulo do modelo da linha termina em <b>407,86 pt</b> e a tinta
    /// renderizada vai ate <b>428 pt</b> — <b>20 pt</b> de diferenca.
    /// </para>
    /// <para>
    /// A causa nao e defeito do writer: a fonte <c>/ABCDEE+ArialMT</c> nao esta
    /// embutida e <b>nao declara <c>/Widths</c></b>, entao cada lado estima a
    /// largura por uma fonte diferente — o analyzer pelo que o dicionario diz, o
    /// PDFium pelas metricas da fonte que ele substituiu. Escolher a sonda pelo
    /// modelo coloca-a <i>dentro</i> da linha, e o controle do teste reprova
    /// ("a regiao ja tinha tinta antes da edicao") — foi exatamente o que
    /// aconteceu na primeira versao desta prova.
    /// </para>
    /// </remarks>
    private static int RightmostInk(SKBitmap bitmap, PixelRect band)
    {
        var bytes = CopyPixels(bitmap);
        var y0 = Math.Max(band.Y0, 0);
        var y1 = Math.Min(band.Y1, bitmap.Height);

        // Varre a LARGURA INTEIRA, de proposito: limitar a busca ao retangulo do
        // modelo devolveria a borda do modelo, nao o fim da tinta — que e
        // justamente os 20 pt que os dois nao concordam.
        for (var x = bitmap.Width - 1; x >= 0; x--)
        {
            for (var y = y0; y < y1; y++)
            {
                var offset = (y * bitmap.RowBytes) + (x * 4);
                if (bytes[offset] < 128 && bytes[offset + 1] < 128 && bytes[offset + 2] < 128)
                {
                    return x;
                }
            }
        }

        return -1;
    }

    /// <summary>Fracao de pixels escuros (R, G e B abaixo de 128) na regiao.</summary>
    private static double DarkRatioIn(SKBitmap bitmap, PixelRect region)
    {
        var x0 = Math.Max(region.X0, 0);
        var y0 = Math.Max(region.Y0, 0);
        var x1 = Math.Min(region.X1, bitmap.Width);
        var y1 = Math.Min(region.Y1, bitmap.Height);

        if (x1 <= x0 || y1 <= y0)
        {
            return 0;
        }

        var bytes = CopyPixels(bitmap);
        long dark = 0;
        long total = 0;

        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                var offset = (y * bitmap.RowBytes) + (x * 4);
                total++;
                if (bytes[offset] < 128 && bytes[offset + 1] < 128 && bytes[offset + 2] < 128)
                {
                    dark++;
                }
            }
        }

        return total == 0 ? 0 : (double)dark / total;
    }

    /// <summary>Faixa de bytes do operando <c>(...)</c> ate o <c>Tj</c>, no stream.</summary>
    private static (long Start, long End) LiteralRange(string content)
    {
        var start = content.IndexOf('(', StringComparison.Ordinal);
        var tj = content.IndexOf("Tj", start, StringComparison.Ordinal);
        return (start, tj + 2);
    }

    /// <summary>Numero do objeto de fonte referenciado pelo recurso <c>/PSFn</c>.</summary>
    /// <remarks>
    /// Procura a forma de <b>referencia</b> (<c>/PSF0 9 0 R</c>), nao a primeira
    /// ocorrencia do nome: o content stream tambem escreve <c>/PSF0 12 Tf</c>, e
    /// aceitar a primeira ocorrencia leria o <i>tamanho da fonte</i> como numero
    /// de objeto — o teste passaria a medir outro objeto.
    /// </remarks>
    private static int FontObjectNumberForResource(string pdfText, string resourceName)
    {
        var match = Regex.Match(pdfText, $"/{Regex.Escape(resourceName)}\\s+(\\d+)\\s+0\\s+R");
        return match.Success
            ? int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)
            : -1;
    }

    private static int ReferencedObjectNumber(string text, string key)
    {
        var at = key.Length == 0 ? 0 : text.IndexOf(key, StringComparison.Ordinal);
        if (at < 0) return -1;

        var i = at + key.Length;
        while (i < text.Length && !char.IsAsciiDigit(text[i])) i++;
        var s = i;
        while (i < text.Length && char.IsAsciiDigit(text[i])) i++;
        return i == s ? -1 : int.Parse(text[s..i], System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Texto do objeto <c>N 0 obj ... endobj</c>.</summary>
    private static string ObjectText(string pdfText, int objectNumber)
    {
        // Exigir o inicio de linha evita casar "8 0 obj" dentro de "18 0 obj".
        var marker = $"\n{objectNumber} 0 obj";
        var at = pdfText.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(at >= 0, $"objeto {objectNumber} nao encontrado no PDF salvo");
        var end = pdfText.IndexOf("endobj", at, StringComparison.Ordinal);
        return pdfText[at..end];
    }

    /// <summary>Dicionario <c>/Font</c> dos /Resources que contem <paramref name="anchor"/>.</summary>
    private static string ResourceFontDictionary(string pdfText, string anchor)
    {
        var at = pdfText.IndexOf(anchor, StringComparison.Ordinal);
        if (at < 0) return string.Empty;
        var font = pdfText.IndexOf("/Font", at, StringComparison.Ordinal);
        return font < 0 ? string.Empty : pdfText[font..(font + 120)];
    }

    private static int CountOccurrences(string text, string needle)
    {
        var count = 0;
        var p = 0;
        while ((p = text.IndexOf(needle, p, StringComparison.Ordinal)) >= 0)
        {
            count++;
            p += needle.Length;
        }

        return count;
    }

    private static List<int> ReadWidthsArray(string fontObjectText, out int firstChar, out int lastChar)
    {
        var widthsAt = fontObjectText.IndexOf("/Widths", StringComparison.Ordinal);
        Assert.True(widthsAt >= 0, "a fonte nova nao declara /Widths");

        firstChar = ReadIntAfterKey(fontObjectText, "/FirstChar");
        lastChar = ReadIntAfterKey(fontObjectText, "/LastChar");

        var open = fontObjectText.IndexOf('[', widthsAt);
        var close = fontObjectText.IndexOf(']', open);

        return fontObjectText[(open + 1)..close]
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(v => int.Parse(v, System.Globalization.CultureInfo.InvariantCulture))
            .ToList();
    }

    private static int ReadIntAfterKey(string text, string key)
    {
        var at = text.IndexOf(key, StringComparison.Ordinal);
        Assert.True(at >= 0, $"a fonte nova nao declara {key}");

        var i = at + key.Length;
        while (i < text.Length && !char.IsAsciiDigit(text[i]) && text[i] != '-') i++;
        var s = i;
        if (i < text.Length && text[i] == '-') i++;
        while (i < text.Length && char.IsAsciiDigit(text[i])) i++;
        return int.Parse(text[s..i], System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Objeto com a <b>forma exata</b> da fonte do corpus: subset declarado
    /// (<c>ABCDEE+</c>), faixa <c>32..126</c> e <b>sem <c>/Widths</c></b>.
    /// </summary>
    /// <remarks>
    /// Copiar a forma real importa: foi justamente o <c>/Widths</c> ausente que
    /// desligou a deteccao na primeira versao. Um objeto de teste "mais
    /// completo" que o arquivo real teria escondido o defeito.
    /// </remarks>
    private static TextObject MakeObject(double rawFontSize = 12, string resourceName = "F1") => new()
    {
        Id = "p0/t0",
        PageIndex = 0,
        BoundingBox = new ModelBounds(0, 0, 200, 20),
        Quad = new ModelQuad(
            new ModelPoint(0, 0), new ModelPoint(200, 0),
            new ModelPoint(200, 20), new ModelPoint(0, 20)),
        TransformMatrix = ModelMatrix.FromValues(10, 0, 0, 10, 0, 2),
        SourceStreamId = "p0/c0",
        OriginalText = "x",
        CurrentText = "x",
        Confidence = 1.0,
        EditCapability = EditCapability.Native,
        Encoding = "WinAnsiEncoding",
        ResourceName = resourceName,
        RawFontSize = rawFontSize,
        Font = new FontInfo
        {
            ResourceName = resourceName,
            BaseFont = "ABCDEE+ArialMT",
            Subtype = "Type1",
            Encoding = "WinAnsiEncoding",
            IsSubset = true,
            SubsetPrefix = "ABCDEE+",
            FirstChar = 32,
            LastChar = 126,
            HasWidths = false,
        },
    };

    /// <summary>Plano de embutir montado a mao, para exercitar o writer isolado.</summary>
    private static TextEditPlan MakeEmbeddedPlan(
        string sourceStreamId,
        long start,
        long end,
        string newText,
        string resourceName,
        string? fontFilePath = null)
    {
        var path = fontFilePath ?? ArialPath();
        var encoded = new List<byte>();
        foreach (var ch in newText.Normalize(NormalizationForm.FormC))
        {
            if (WinAnsiEncoding.TryToByte(ch, out var b))
            {
                encoded.Add(b);
            }
        }

        var state = new TextEditState(
            ObjectId: "p0/t0",
            SourceStreamId: sourceStreamId,
            OperatorRange: new OperatorRange(start, end),
            FontBaseFont: "ABCDEE+ArialMT",
            FontWeight: 400,
            FontIsItalic: false,
            FontSize: 12,
            HorizScale: 100,
            Rise: 0,
            RotationDegrees: 0,
            BaselineX: 0,
            BaselineY: 0,
            FillColor: ModelColor.Black,
            FillColorUnresolved: false,
            RawFontSize: 12);

        var substitution = new FontSubstitution(
            OriginalFamily: "Arial",
            UsedFamily: "Arial",
            Source: FontSubstitutionSource.OriginalInstalled,
            Reason: "teste",
            OriginalMetrics: null,
            UsedMetrics: new FontMetrics(500, 550, 500, 700, 900, -200),
            MetricDistance: 0,
            IsMetricCompatible: true,
            EmbeddingAllowed: true,
            EmbeddingBlockReason: null,
            FontFilePath: path);

        return new TextEditPlan(
            TextEditLevel.FontReconstruction, true, newText, state, [], "teste", 1.0,
            [.. encoded], TextEncodingKind.Literal, 0, 0, false,
            null, substitution,
            new EmbeddedFontPlan("Arial", path, resourceName));
    }

    private static string ArialPath()
    {
        var path = new WindowsFontFileLocator().Locate("Arial");
        Assert.True(
            !string.IsNullOrEmpty(path),
            "guarda de vacuidade: Arial nao esta instalada neste host — a embutida nao pode ser medida");
        return path!;
    }

    /// <summary>
    /// PDF sintetico com a fonte estreita (<c>32..126</c>), opcionalmente com
    /// <c>/Resources</c> indireto e com um Form XObject.
    /// </summary>
    private static byte[] BuildSyntheticPdf(
        bool indirectResources, bool withXObject, bool xObjectOwnResources = true)
    {
        var pageContent = withXObject
            ? $"q 1 0 0 1 10 10 cm /Fm1 Do Q\n{SyntheticPageContent}"
            : SyntheticPageContent;

        // Quando o XObject nao declara /Resources proprio, quem tem de declarar
        // /FX e a pagina — e por isso que o XObject o alcanca (heranca).
        var pageFonts = withXObject && !xObjectOwnResources
            ? "<< /F1 5 0 R /FX 5 0 R >>"
            : "<< /F1 5 0 R >>";

        var resources = withXObject
            ? $"<< /Font {pageFonts} /XObject << /Fm1 6 0 R >> >>"
            : $"<< /Font {pageFonts} >>";

        var bodies = new List<(int num, string body)>
        {
            (1, "<< /Type /Catalog /Pages 2 0 R >>"),
            (2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
        };

        var resourcesReference = indirectResources ? "/Resources 7 0 R" : $"/Resources {resources}";
        bodies.Add((3, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 150] /Contents 4 0 R {resourcesReference} >>"));
        bodies.Add((4, $"<< /Length {pageContent.Length} >>\nstream\n{pageContent}\nendstream"));
        // Copia exata do /F2 de hard-09: subset, /Type1, faixa 32..126 e SEM
        // /Widths. O /Subtype nao e decorativo — com /TrueType e sem /Widths o
        // PdfPig recusa o dicionario ("did not have a /FirstChar and did not
        // match a Standard 14 font"), e o teste morreria ao ler o arquivo, nao
        // ao medir o writer. /Type1 e o que o corpus realmente tem.
        bodies.Add((5, "<< /Type /Font /Subtype /Type1 /BaseFont /ABCDEE+ArialMT " +
                       "/Encoding /WinAnsiEncoding /FirstChar 32 /LastChar 126 >>"));

        if (withXObject)
        {
            var xObjectResources = xObjectOwnResources
                ? " /Resources << /Font << /FX 5 0 R >> >>"
                : string.Empty;

            bodies.Add((6, $"<< /Type /XObject /Subtype /Form /BBox [0 0 300 150] /Matrix [1 0 0 1 0 0]" +
                           $"{xObjectResources} /Length {SyntheticXObjectContent.Length} >>\n" +
                           $"stream\n{SyntheticXObjectContent}\nendstream"));
        }

        if (indirectResources)
        {
            bodies.Add((7, resources));
        }

        var count = bodies.Max(b => b.num) + 1;

        using var ms = new MemoryStream();
        ms.Write(Latin1.GetBytes("%PDF-1.7\n"));
        var offsets = new List<(int num, long off)>();
        foreach (var (num, body) in bodies.OrderBy(b => b.num))
        {
            offsets.Add((num, ms.Position));
            ms.Write(Latin1.GetBytes($"{num} 0 obj\n{body}\nendobj\n"));
        }

        var xrefOffset = ms.Position;
        var xref = new StringBuilder();
        xref.Append("xref\n0 ").Append(count).Append('\n');
        xref.Append("0000000000 65535 f \n");

        for (var i = 1; i < count; i++)
        {
            var match = offsets.FirstOrDefault(o => o.num == i);
            xref.Append(match.num == 0 ? "0000000000 65535 f \n" : $"{match.off:D10} 00000 n \n");
        }

        xref.Append("trailer\n<< /Size ").Append(count).Append(" /Root 1 0 R >>\nstartxref\n")
            .Append(xrefOffset).Append("\n%%EOF\n");
        ms.Write(Latin1.GetBytes(xref.ToString()));
        return ms.ToArray();
    }

    /// <summary>sfnt minimo com a tabela <c>OS/2</c> e o <c>fsType</c> pedido.</summary>
    private static byte[] BuildSfntWithFsType(ushort fsType)
    {
        const int headerLength = 12;
        const int recordLength = 16;
        const int tableOffset = headerLength + recordLength;

        var bytes = new byte[tableOffset + 16];
        bytes[5] = 1; // numTables
        "OS/2"u8.CopyTo(bytes.AsSpan(headerLength, 4));
        bytes[headerLength + 11] = (byte)tableOffset;
        bytes[tableOffset + 8] = (byte)((fsType >> 8) & 0xFF);
        bytes[tableOffset + 9] = (byte)(fsType & 0xFF);
        return bytes;
    }

    // ------------------------------------------------------------ pixel diff --

    private readonly record struct PixelRect(int X0, int Y0, int X1, int Y1)
    {
        public bool Contains(int x, int y) => x >= X0 && x < X1 && y >= Y0 && y < Y1;
    }

    private static double DiffRatio(SKBitmap a, SKBitmap b, PixelRect exclude)
    {
        var width = Math.Min(a.Width, b.Width);
        var height = Math.Min(a.Height, b.Height);

        var bytesA = CopyPixels(a);
        var bytesB = CopyPixels(b);

        long diff = 0;
        long total = 0;

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (exclude.Contains(x, y))
                {
                    continue;
                }

                total++;
                var ia = (y * a.RowBytes) + (x * 4);
                var ib = (y * b.RowBytes) + (x * 4);

                for (var k = 0; k < 3; k++)
                {
                    if (Math.Abs(bytesA[ia + k] - bytesB[ib + k]) > 8)
                    {
                        diff++;
                        break;
                    }
                }
            }
        }

        return total == 0 ? 0 : (double)diff / total;
    }

    private static byte[] CopyPixels(SKBitmap bitmap)
    {
        var ptr = bitmap.GetPixels(out var length);
        var buffer = new byte[(int)length];
        Marshal.Copy(ptr, buffer, 0, (int)length);
        return buffer;
    }

    /// <summary>Resolvedor fixo, para exercitar as recusas sem depender do host.</summary>
    private sealed class StubResolver(bool metricCompatible, bool embeddingAllowed) : IFontResolver
    {
        public FontSubstitution? Resolve(FontInfo? original, string neededText)
        {
            if (string.IsNullOrEmpty(neededText))
            {
                return null;
            }

            var metrics = new FontMetrics(500, 550, 500, 700, 900, -200);

            return new FontSubstitution(
                OriginalFamily: "Helvetica",
                UsedFamily: "Fonte Substituta",
                Source: FontSubstitutionSource.CompatibleFamily,
                Reason: "stub de teste",
                OriginalMetrics: metrics,
                UsedMetrics: metrics,
                MetricDistance: metricCompatible ? 0 : 0.2,
                IsMetricCompatible: metricCompatible,
                EmbeddingAllowed: embeddingAllowed,
                EmbeddingBlockReason: embeddingAllowed ? null : "fsType 0x0002 tem licenca restrita (bit 1)",
                FontFilePath: metricCompatible && embeddingAllowed ? ArialPath() : null);
        }
    }
}
