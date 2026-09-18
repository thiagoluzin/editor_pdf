using System.Globalization;
using System.Text;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Analysis;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// S11 — TextEngine nivel 1 (Native Edit).
/// </summary>
/// <remarks>
/// <para>
/// Os objetos de teste sao construidos com uma <b>largura de avanco
/// explicita</b> (<c>advancePt</c>), nao pedindo ao proprio
/// <see cref="TextEngine"/> para medir o texto original. Medir a caixa com a
/// mesma funcao que mede a string nova faria o erro se cancelar — e o teste
/// passaria com a geometria errada. Aqui a caixa vem de um numero literal e a
/// medida vem do SkiaSharp: se os dois divergirem, o teste pega.
/// </para>
/// <para>
/// O quadrilatero e montado como o retangulo do proprio texto (lados paralelos
/// e perpendiculares a direcao de leitura), igual ao
/// <c>PdfAnalyzer.MeasureText</c>. Por isso a projecao no eixo de leitura
/// devolve exatamente <c>advancePt</c> — inclusive com rotacao, caso em que a
/// largura do AABB e bem maior. Essa diferenca e o que prova que o motor mede
/// no eixo do texto e nao na caixa envolvente.
/// </para>
/// </remarks>
public sealed class TextEngineTests
{
    private readonly TextEngine _engine = new();

    // ------------------------------------------------------ casos do DoD --

    [Fact]
    public void DoD_01_Simples_TrocaTotalGeraPlanoNativo()
    {
        var obj = MakeObject("TOTAL: R$ 950,00", advancePt: 200);

        var plan = _engine.Edit(obj, "TOTAL: R$ 1.250,00");

        Assert.Equal(TextEditLevel.Native, plan.Level);
        Assert.True(plan.CanApply);
        Assert.Equal("TOTAL: R$ 1.250,00", plan.NewText);
        Assert.Equal(TextEncodingKind.Literal, plan.EncodingKind);
        Assert.Empty(plan.MissingGlyphs);
    }

    [Fact]
    public void DoD_02_FonteTamanhoPosicaoRotacaoEBaselinePreservados()
    {
        var obj = MakeObject(
            "TOTAL: R$ 950,00",
            advancePt: 200,
            family: "Arial",
            fontSize: 12,
            rotationDeg: 30,
            baselineX: 72,
            baselineY: 540,
            horizScale: 100,
            rise: 0);

        var plan = _engine.Edit(obj, "TOTAL: R$ 1.250,00");
        var s = plan.State;

        Assert.Equal("Arial", s.FontBaseFont);
        Assert.Equal(12, s.FontSize, 6);
        Assert.Equal(100, s.HorizScale, 6);
        Assert.Equal(30, s.RotationDegrees, 6);
        Assert.Equal(72, s.BaselineX, 6);
        Assert.Equal(540, s.BaselineY, 6);
        Assert.Equal(0, s.Rise, 6);
        Assert.Equal("p0/t7", s.ObjectId);
    }

    [Fact]
    public void DoD_03_AcentosECedilha_CodificadosEmWinAnsi()
    {
        var obj = MakeObject("RELATORIO", advancePt: 200);

        var plan = _engine.Edit(obj, "RELATÓRIO");

        Assert.True(plan.CanApply);
        // O (U+00D3) e 0xD3 no Windows-1252; sem escape, um byte por caractere.
        Assert.Contains((byte)0xD3, plan.EncodedBytes);
        Assert.Equal("RELATÓRIO", Encoding.Latin1.GetString(plan.EncodedBytes));
    }

    [Fact]
    public void DoD_03b_FaixaAltaDoWindows1252_NaoEhOCodigoUnicode()
    {
        // A faixa 0x80-0x9F e onde o WinAnsi diverge do Unicode: o euro
        // (U+20AC) e o byte 0x80, e o apice curvo (U+2019) e 0x92. Escrever
        // o codepoint direto produziria lixo justamente nos sinais que mais
        // aparecem em texto comercial.
        var obj = MakeObject("Preco", advancePt: 200);

        var plan = _engine.Edit(obj, "Preço: € 10,00");

        Assert.True(plan.CanApply);
        Assert.Contains((byte)0x80, plan.EncodedBytes);   // euro
        Assert.Contains((byte)0xE7, plan.EncodedBytes);   // cedilha
    }

    [Fact]
    public void DoD_04_ParentesesRecebemEscape()
    {
        var obj = MakeObject("Total", advancePt: 200);

        var plan = _engine.Edit(obj, "Total (bruto)");

        Assert.True(plan.CanApply);
        var text = Encoding.Latin1.GetString(plan.EncodedBytes);
        Assert.Equal(@"Total \(bruto\)", text);
    }

    [Fact]
    public void DoD_05_Negrito_MedemaisLargoQueRegular()
    {
        var regular = _engine.Edit(MakeObject("TOTAL", advancePt: 300, fontWeight: 400), "TOTAL GERAL");
        var bold = _engine.Edit(MakeObject("TOTAL", advancePt: 300, fontWeight: 700), "TOTAL GERAL");

        // Guarda de vacuidade: se as duas medidas forem iguais, o peso nao
        // esta entrando na conta e o teste nao prova nada.
        Assert.True(bold.MeasuredWidthPt > regular.MeasuredWidthPt,
            "negrito tem de medir mais largo que o regular");
        Assert.True(regular.CanApply);
        Assert.True(bold.CanApply);
        Assert.Equal(400, regular.State.FontWeight);
        Assert.Equal(700, bold.State.FontWeight);
    }

    [Fact]
    public void DoD_06_Rotacionado_MedeNoEixoDoTextoNaoNoAabb()
    {
        const double advance = 120;
        var obj = MakeObject("Texto girado", advancePt: advance, rotationDeg: 30, fontSize: 12);

        var plan = _engine.Edit(obj, "Texto girado!");

        // A largura do AABB de um texto girado e w*cos(t) + h*sen(t). Em texto
        // longo e fino (h << w) isso e MENOR que o avanco — aqui 109,92 contra
        // 120, ou seja, o AABB subestima em 8,4 pt. (O efeito de 4,29x medido
        // na S09 era de AREA, nao de largura: a area do AABB explode porque o
        // outro lado vira w*sen(t) + h*cos(t).)
        Assert.Equal(advance, plan.AvailableWidthPt, 6);
        Assert.True(Math.Abs(obj.BoundingBox.Width - advance) > 5,
            $"o AABB ({obj.BoundingBox.Width:0.##}) tem de divergir do avanco ({advance}) " +
            "para o teste ter o que provar");
        Assert.True(obj.BoundingBox.Width * obj.BoundingBox.Height > obj.Quad.Area * 2,
            "a area do AABB tem de ser várias vezes a do quadrilatero em texto girado");
        Assert.Equal(30, plan.State.RotationDegrees, 6);
    }

    [Fact]
    public void Rotacionado_CaixaQueOAabbSubestimaria_AindaAssimCabe()
    {
        // Prova de que medir no eixo do texto nao e detalhe: ha strings que
        // cabem no avanco mas NAO caberiam na largura do AABB. Se o motor
        // usasse o AABB, mandaria para Reflow um texto que na verdade cabe.
        const double rotation = 30;
        const double fontSize = 12;

        // Calibra a largura da string numa caixa generosa.
        var calibracao = _engine.Edit(
            MakeObject("TOTAL", advancePt: 10_000, rotationDeg: rotation, fontSize: fontSize),
            "TOTAL GERAL");
        var medida = calibracao.MeasuredWidthPt;
        Assert.True(medida > 60, $"a string de teste tem de ser larga o suficiente ({medida:0.##})");

        // Caixa cujo avanco e exatamente a medida da string.
        var obj = MakeObject("TOTAL", advancePt: medida, rotationDeg: rotation, fontSize: fontSize);
        var plan = _engine.Edit(obj, "TOTAL GERAL");

        Assert.True(plan.CanApply, $"nivel={plan.Level} aviso={plan.Warning}");
        Assert.Equal(medida, plan.AvailableWidthPt, 6);

        // O AABB dessa mesma caixa e menor que a medida — um motor que medisse
        // pela caixa envolvente reprovaria a mesma edicao.
        var aabb = obj.BoundingBox.Width;
        Assert.True(aabb < medida,
            $"o AABB ({aabb:0.##}) tem de ficar abaixo da medida ({medida:0.##})");
        var excessoPeloAabb = (medida - aabb) / aabb;
        Assert.True(excessoPeloAabb > TextEngine.FitTolerance,
            "pelo AABB o excesso passaria da tolerancia e viraria Reflow");
    }

    [Fact]
    public void DoD_07_Escalado_TzEntraNaMedidaUmaUnicaVez()
    {
        // O TextObject.HorizScale (Tz) ja esta dentro da matriz — o
        // ContentStreamWalker monta [Tfs*Th/100 0 0 Tfs 0 Ts] x Tm x CTM.
        // Aplicar Tz de novo multiplicaria a escala duas vezes.
        var normal = _engine.Edit(MakeObject("TOTAL", advancePt: 300, horizScale: 100), "TOTAL GERAL");
        var half = _engine.Edit(MakeObject("TOTAL", advancePt: 300, horizScale: 50), "TOTAL GERAL");

        var ratio = half.MeasuredWidthPt / normal.MeasuredWidthPt;
        Assert.Equal(0.5, ratio, 2);
        Assert.Equal(50, half.State.HorizScale, 6);
    }

    [Fact]
    public void DoD_08_Sobrescrito_TsPreservadoENaoBloqueia()
    {
        var obj = MakeObject("x2", advancePt: 200, rise: 4);

        var plan = _engine.Edit(obj, "x3");

        Assert.True(plan.CanApply);
        Assert.Equal(4, plan.State.Rise, 6);
    }

    [Fact]
    public void DoD_09_CorPreservadaNoPlano()
    {
        var red = ModelColor.FromRgb(0.8, 0.1, 0.1);
        var obj = MakeObject("TOTAL", advancePt: 200, fillColor: red);

        var plan = _engine.Edit(obj, "TOTAL FINAL");

        Assert.True(plan.CanApply);
        Assert.Equal(red, plan.State.FillColor);
    }

    [Fact]
    public void DoD_10_TJComKerning_DescartaOsAjustesDoOriginal()
    {
        // [(T)-250(O)-120(TAL)] TJ: os numeros valem para o texto antigo.
        // Reaproveita-los deslocaria os glifos novos.
        var obj = MakeObject(
            "TOTAL",
            advancePt: 200,
            operandBytes: "[(T)-250(O)-120(TAL)]"u8.ToArray());

        var plan = _engine.Edit(obj, "TOTAIS");

        Assert.True(plan.CanApply);
        Assert.True(plan.DropKerning);
        Assert.NotNull(plan.Warning);
        Assert.Contains("kerning", plan.Warning, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DoD_11_GlifoFaltando_CanApplyFalseELevelFontReconstruction()
    {
        var obj = MakeObject("TOTAL", advancePt: 200);

        // CJK nao existe no Windows-1252: nao ha byte para escrever.
        var plan = _engine.Edit(obj, "价格");

        Assert.False(plan.CanApply);
        Assert.Equal(TextEditLevel.FontReconstruction, plan.Level);
        Assert.NotEmpty(plan.MissingGlyphs);
        Assert.Contains("U+4EF7", plan.Warning);
    }

    // ---------------------------------------------------------- encoding --

    [Fact]
    public void IdentityH_GeraHexStringDeDoisBytesBigEndian()
    {
        var obj = MakeObject("TOTAL", advancePt: 200, encoding: "Identity-H", hasToUnicode: true);

        var plan = _engine.Edit(obj, "AB");

        Assert.True(plan.CanApply);
        Assert.Equal(TextEncodingKind.HexString, plan.EncodingKind);
        // 'A' = U+0041 -> 00 41 ; 'B' = U+0042 -> 00 42
        Assert.Equal(new byte[] { 0x00, 0x41, 0x00, 0x42 }, plan.EncodedBytes);
    }

    [Fact]
    public void IdentityH_SemToUnicode_RecusaComMotivo()
    {
        // Armadilha 6: sem /ToUnicode nao ha como saber se o codepoint que o
        // usuario digitou existe no CMap. Gravar bytes seria chute.
        var obj = MakeObject("TOTAL", advancePt: 200, encoding: "Identity-H", hasToUnicode: false);

        var plan = _engine.Edit(obj, "TOTAL FINAL");

        Assert.False(plan.CanApply);
        Assert.Equal(TextEditLevel.FontReconstruction, plan.Level);
        Assert.Contains("/ToUnicode", plan.Warning);
    }

    [Fact]
    public void EncodingNaoVerificavel_RecusaeNaoEscreveByte()
    {
        // MacRoman e /Differences tem mapa proprio: o byte que escreveriamos
        // pode renderizar outro glyph.
        var obj = MakeObject("TOTAL", advancePt: 200, encoding: "MacRomanEncoding");

        var plan = _engine.Edit(obj, "TOTAL FINAL");

        Assert.False(plan.CanApply);
        Assert.Equal(TextEditLevel.FontReconstruction, plan.Level);
        Assert.Equal(TextEncodingKind.Unsupported, plan.EncodingKind);
        Assert.Empty(plan.EncodedBytes);
    }

    // ----------------------------------------------------------- recusas --

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void TrMaiorOuIgualATres_RecusaPorqueMudaAPaginaInteira(int mode)
    {
        // Tr 3 e 7 sao invisiveis (camada de OCR); 4, 5 e 6 alem de desenhar
        // alimentam o caminho de recorte. Nos cinco, trocar o texto mexe no
        // que a pagina inteira mostra.
        var obj = MakeObject("TOTAL", advancePt: 200, renderMode: (TextRenderMode)mode);

        var plan = _engine.Edit(obj, "TOTAL FINAL");

        Assert.False(plan.CanApply);
        Assert.Equal(TextEditLevel.Reconstruction, plan.Level);
        Assert.Contains($"Tr {mode}", plan.Warning);
    }

    [Fact]
    public void EscritaVertical_Recusa()
    {
        var obj = MakeObject("TOTAL", advancePt: 200, writingMode: WritingMode.Vertical);

        var plan = _engine.Edit(obj, "TOTAL FINAL");

        Assert.False(plan.CanApply);
        Assert.Equal(TextEditLevel.Reconstruction, plan.Level);
        Assert.Contains("Vertical", plan.Warning);
    }

    [Fact]
    public void ConfiancaBaixa_Recusa()
    {
        var obj = MakeObject("TOTAL", advancePt: 200, confidence: 0.0, confidenceReason: "fonte-type3");

        var plan = _engine.Edit(obj, "TOTAL FINAL");

        Assert.False(plan.CanApply);
        Assert.Contains("fonte-type3", plan.Warning);
    }

    [Fact]
    public void ObjetoNaoEditavel_UsaARegraUnicaDoAvaliador()
    {
        var obj = MakeObject("TOTAL", advancePt: 200, capability: EditCapability.Vector);

        var plan = _engine.Edit(obj, "TOTAL FINAL");

        Assert.False(plan.CanApply);
        Assert.Equal(TextEditLevel.Reconstruction, plan.Level);
    }

    [Fact]
    public void NaoCabe_CaiParaReflowComOCustoMedido()
    {
        var obj = MakeObject("TOTAL", advancePt: 20);

        var plan = _engine.Edit(obj, "TOTAL GERAL DO EXERCICIO");

        Assert.False(plan.CanApply);
        Assert.Equal(TextEditLevel.Reflow, plan.Level);
        Assert.True(plan.MeasuredWidthPt > plan.AvailableWidthPt);
        Assert.Contains("reflow", plan.Warning, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExcessoDentroDaTolerancia_AindaENativoMasAvisa()
    {
        // 5% de folga: sem ela um PDF legitimo cairia em Reflow por
        // arredondamento de metrica entre a fonte instalada e a do PDF.
        var baseObj = MakeObject("TOTAL", advancePt: 400, fontSize: 12);
        var reference = _engine.Edit(baseObj, "TOTAL GERAL");
        // Caixa 2% mais estreita que a medida: excede, mas dentro dos 5%.
        var available = reference.MeasuredWidthPt / 1.02;

        var plan = _engine.Edit(MakeObject("TOTAL", advancePt: available, fontSize: 12), "TOTAL GERAL");

        Assert.True(plan.CanApply);
        Assert.Equal(TextEditLevel.Native, plan.Level);
        Assert.NotNull(plan.Warning);
        Assert.Contains("apertada", plan.Warning, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------ espacamento --

    [Fact]
    public void EspacamentoEntreCaracteres_AumentaOMedido()
    {
        var semTc = _engine.Edit(MakeObject("TOTAL", advancePt: 400, charSpacing: 0), "TOTAL GERAL");
        var comTc = _engine.Edit(MakeObject("TOTAL", advancePt: 400, charSpacing: 0.5), "TOTAL GERAL");

        Assert.True(comTc.MeasuredWidthPt > semTc.MeasuredWidthPt);
        // "TOTAL GERAL" tem 11 caracteres -> 10 intervalos de 0.5 pt. O Tc nao
        // e escalado pela fonte (verificado em hard-06: "2 Tc" a "12 Tf"
        // contribui 2 pt por intervalo, nao 24).
        Assert.Equal(10 * 0.5, comTc.MeasuredWidthPt - semTc.MeasuredWidthPt, 4);
    }

    [Fact]
    public void EspacamentoEntrePalavras_ContaOsEspacos()
    {
        var semTw = _engine.Edit(MakeObject("TOTAL", advancePt: 400, wordSpacing: 0), "TOTAL GERAL");
        var comTw = _engine.Edit(MakeObject("TOTAL", advancePt: 400, wordSpacing: 1), "TOTAL GERAL");

        // Um unico espaco na string -> um unico Tw, tambem sem escala de fonte.
        Assert.Equal(1.0, comTw.MeasuredWidthPt - semTw.MeasuredWidthPt, 4);
    }

    [Fact]
    public void Hard06_TcETw_ContribuemExatamenteComoOContentStreamDiz()
    {
        // O content stream de hard-06 diz "2 Tc 4 Tw" a "12 Tf" para
        // "Subtotal com Tc e Tw" (20 caracteres, 3 espacos): 2*19 + 4*3 = 50.
        var model = AnalysisTestSupport.Analyze("hard-06-tabela-tj-kerning.pdf");
        var alvo = model.Pages
            .SelectMany(p => p.TextObjects)
            .FirstOrDefault(t => t.OriginalText.Contains("Subtotal", StringComparison.Ordinal));

        Assert.NotNull(alvo);
        Assert.Equal(2.0, alvo.LetterSpacing, 6);
        Assert.Equal(4.0, alvo.WordSpacing, 6);

        // A formula, isolada: MESMA string, so mudando Tc/Tw. "Subtotal com Tc
        // e Tw" tem 20 caracteres e 4 espacos -> 19 intervalos de Tc + 4 Tw =
        // 38 + 16 = 54 pt. Comparar strings diferentes misturaria o avanco dos
        // proprios glifos na conta.
        const string texto = "Subtotal com Tc e Tw";
        Assert.Equal(20, texto.Length);
        Assert.Equal(4, texto.Count(c => c == ' '));

        var semEspacamento = _engine.Edit(
            MakeObject(texto, advancePt: 10_000, charSpacing: 0, wordSpacing: 0), texto);
        var comEspacamento = _engine.Edit(
            MakeObject(texto, advancePt: 10_000, charSpacing: 2, wordSpacing: 4), texto);

        Assert.Equal(54.0, comEspacamento.MeasuredWidthPt - semEspacamento.MeasuredWidthPt, 2);
    }

    [Fact]
    public void PaginaRotacionada_MatrizEstaNoEspacoDaPaginaEQuadNoExibido()
    {
        // sample-03 tem /Rotate 90: a matriz de texto diz 0° e o quadrilatero
        // diz -90°. Usar o eixo da matriz para medir a caixa devolvia a ALTURA
        // do texto em vez da largura (24,46 contra 271). Este teste fixa a
        // relacao para a S12 nao repetir o erro.
        var model = AnalysisTestSupport.Analyze("sample-03-rotacionado-90.pdf");
        var alvo = model.Pages.SelectMany(p => p.TextObjects)
            .First(t => t.OriginalText.Contains("Amostra 03", StringComparison.Ordinal));

        var m = alvo.TransformMatrix;
        var anguloMatriz = Math.Atan2(m.B, m.A) * (180.0 / Math.PI);
        var anguloQuad = Math.Atan2(
            alvo.Quad.P1.Y - alvo.Quad.P0.Y,
            alvo.Quad.P1.X - alvo.Quad.P0.X) * (180.0 / Math.PI);

        Assert.Equal(0, anguloMatriz, 3);
        Assert.Equal(-90, anguloQuad, 3);

        // E o disponivel tem de ser o lado longo do texto, nao o curto.
        var plan = _engine.Edit(alvo, alvo.OriginalText);
        Assert.True(plan.AvailableWidthPt > 200,
            $"disponivel={plan.AvailableWidthPt:0.##} (altura do AABB={alvo.BoundingBox.Width:0.##})");
    }

    // ----------------------------------------------------- idempotencia --

    [Fact]
    public void DuasEdicoesNoMesmoObjeto_PartemDoMesmoOperador()
    {
        // Armadilha 9: a segunda edicao tem de referir o operador original,
        // nao o texto ja salvo — senao a S12 perde a referencia no stream.
        var obj = MakeObject("TOTAL", advancePt: 200, id: "p0/t7");

        var first = _engine.Edit(obj, "TOTAL GERAL");
        var second = _engine.Edit(obj, "TOTAL FINAL");

        Assert.Equal(first.State.ObjectId, second.State.ObjectId);
        Assert.Equal(first.State.OperatorRange, second.State.OperatorRange);
        Assert.Equal(first.State.BaselineX, second.State.BaselineX, 9);
        Assert.Equal(first.State.BaselineY, second.State.BaselineY, 9);
        Assert.Equal(first.State.FontSize, second.State.FontSize, 9);
    }

    // ------------------------------------------------------ integracao --

    [Fact]
    public void Undo_RestauraOTextoOriginal()
    {
        var obj = MakeObject("TOTAL: R$ 950,00", advancePt: 200);
        var plan = _engine.Edit(obj, "TOTAL: R$ 1.250,00");
        Assert.True(plan.CanApply);

        var stack = new CommandStack();
        stack.Push(new EditTextCommand(obj, plan.NewText));
        Assert.Equal("TOTAL: R$ 1.250,00", obj.CurrentText);

        stack.Undo();
        Assert.Equal("TOTAL: R$ 950,00", obj.CurrentText);
        Assert.False(obj.IsModified);
    }

    [Fact]
    public void PatchWriter_DaS11_LancaExplicitamenteApontandoS12()
    {
        var obj = MakeObject("TOTAL", advancePt: 200);
        var plan = _engine.Edit(obj, "TOTAL FINAL");
        IPatchWriter writer = new NotImplementedPatchWriter();

        var ex = Assert.Throws<NotImplementedException>(() => writer.Apply("src.pdf", "out.pdf", new[] { plan }));

        Assert.Contains("S12", ex.Message);
        Assert.Contains(plan.State.ObjectId, ex.Message);
    }

    [Fact]
    public void TextoVazio_ApagaSemRecusar()
    {
        var obj = MakeObject("TOTAL", advancePt: 200);

        var plan = _engine.Edit(obj, string.Empty);

        Assert.True(plan.CanApply);
        Assert.Equal(0, plan.MeasuredWidthPt, 6);
        Assert.Empty(plan.EncodedBytes);
    }

    // ------------------------------------------------- documento real ----

    [Fact]
    public void Real_Word_ProduzPlanoNativoParaAlgumObjeto()
    {
        var model = AnalysisTestSupport.Analyze("real-02-word.pdf");
        var candidates = model.Pages
            .SelectMany(p => p.TextObjects)
            .Where(t => t.IsReliable && t.EditCapability == EditCapability.Native)
            .ToList();

        // Guarda de vacuidade: se o corpus deixar de ter texto confiavel, o
        // teste tem de falhar em vez de aprovar um plano que nao existe.
        Assert.NotEmpty(candidates);

        var plans = candidates.Select(t => _engine.Edit(t, t.OriginalText)).ToList();
        Assert.Contains(plans, p => p.CanApply && p.Level == TextEditLevel.Native);
    }

    [Fact]
    public void Real_TrocarValorMonetario_GeraPlanoNativo()
    {
        var model = AnalysisTestSupport.Analyze("real-02-word.pdf");
        var target = model.Pages
            .SelectMany(p => p.TextObjects)
            .FirstOrDefault(t => t.IsReliable && t.EditCapability == EditCapability.Native);

        Assert.NotNull(target);

        // Mesma string: tem de caber por construcao. Se nao couber, a medida
        // ou a caixa disponivel estao em espacos diferentes.
        var plan = _engine.Edit(target, target.OriginalText);

        Assert.True(plan.CanApply, $"nivel={plan.Level} aviso={plan.Warning}");
        Assert.Equal(TextEditLevel.Native, plan.Level);
        Assert.Equal(target.OriginalText, plan.NewText);
    }

    [Fact]
    public void Corpus_MesmoTexto_SempreCabe()
    {
        // Invariante forte: reescrever o proprio texto nunca pode estourar a
        // caixa, porque a caixa foi medida a partir dele. Vale para TODO o
        // corpus — inclusive os PDFs girados, onde a caixa tem de ser lida no
        // eixo do texto e nao na largura do AABB.
        //
        // O filtro usa FATOS DO DOCUMENTO, nao decisoes do motor: Tr, sentido
        // de escrita e encoding sao propriedades do PDF. Filtrar por "o motor
        // devolveu Native" tornaria o teste tautologico.
        var problemas = new List<string>();

        foreach (var arquivo in AnalysisTestSupport.CorpusFiles)
        {
            var nome = Path.GetFileName(arquivo);
            var model = new PDFStudio.Analysis.PdfAnalyzer().Analyze(arquivo);

            foreach (var texto in model.Pages.SelectMany(p => p.TextObjects))
            {
                if (!texto.IsReliable
                    || texto.EditCapability != EditCapability.Native
                    || !EscritaSuportada(texto))
                {
                    continue;
                }

                var plan = _engine.Edit(texto, texto.OriginalText);
                if (plan.Level != TextEditLevel.Native || !plan.CanApply)
                {
                    problemas.Add($"{nome} {texto.Id} \"{texto.OriginalText}\": " +
                                  $"{plan.Level} — {plan.Warning}");
                }
            }
        }

        EscreverLista("mesmo-texto.txt", "objetos onde reescrever o proprio texto NAO cabe", problemas);
        Assert.Empty(problemas);
    }

    /// <summary>
    /// Pre-condicoes de reescrita que sao propriedades do documento.
    /// </summary>
    private static bool EscritaSuportada(TextObject t)
    {
        if ((int)t.TextRenderMode >= 3)
        {
            return false; // invisivel ou caminho de recorte
        }

        if (t.WritingMode != WritingMode.Horizontal)
        {
            return false;
        }

        var encoding = t.Encoding;
        if (encoding.StartsWith("Identity-", StringComparison.OrdinalIgnoreCase))
        {
            return t.Font?.HasToUnicode == true;
        }

        return encoding.Equals("WinAnsiEncoding", StringComparison.OrdinalIgnoreCase)
            || encoding.Equals("StandardEncoding", StringComparison.OrdinalIgnoreCase);
    }

    private static void EscreverLista(string nome, string titulo, IReadOnlyList<string> itens)
    {
        var dir = Path.Combine(AnalysisTestSupport.ArtifactsDirectory, "textedit");
        Directory.CreateDirectory(dir);

        var sb = new StringBuilder();
        sb.AppendLine(titulo);
        sb.AppendLine($"{itens.Count.ToString(CultureInfo.InvariantCulture)} item(ns)");
        sb.AppendLine();
        foreach (var item in itens)
        {
            sb.AppendLine(item);
        }

        File.WriteAllText(Path.Combine(dir, nome), sb.ToString());
    }

    [Fact]
    public void Corpus_EngineNaoLancaEmNenhumObjeto()
    {
        var relatorio = new StringBuilder();
        var porNivel = new SortedDictionary<TextEditLevel, int>();

        foreach (var arquivo in AnalysisTestSupport.CorpusFiles)
        {
            var nome = Path.GetFileName(arquivo);
            var model = new PDFStudio.Analysis.PdfAnalyzer().Analyze(arquivo);
            var motivos = new SortedDictionary<string, int>(StringComparer.Ordinal);

            foreach (var texto in model.Pages.SelectMany(p => p.TextObjects))
            {
                var plan = _engine.Edit(texto, texto.OriginalText + "X");
                porNivel[plan.Level] = porNivel.GetValueOrDefault(plan.Level) + 1;

                if (!plan.CanApply)
                {
                    // Agrupa o motivo para o relatorio nao virar parede de texto.
                    var motivo = NormalizarMotivo(plan.Warning);
                    motivos[motivo] = motivos.GetValueOrDefault(motivo) + 1;
                }
            }

            relatorio.AppendLine(nome);
            foreach (var (motivo, n) in motivos)
            {
                relatorio.AppendLine($"    {n,4}  {motivo}");
            }
        }

        EscreverEvidencia("textedit-levels.txt", relatorio, porNivel);

        // Guarda de vacuidade: o corpus tem de exercitar mais de um nivel,
        // senao o teste nao cobre as recusas.
        Assert.True(porNivel.Count >= 2,
            "o corpus tem de produzir mais de um nivel de edicao; " +
            string.Join(", ", porNivel.Select(kv =>
                $"{kv.Key}={kv.Value.ToString(CultureInfo.InvariantCulture)}")));
    }

    private static string NormalizarMotivo(string? aviso)
    {
        if (string.IsNullOrEmpty(aviso))
        {
            return "(sem motivo)";
        }

        // Corta a parte numerica para agrupar: "excede a caixa em 12,3 pt"
        // e "excede a caixa em 40,1 pt" sao o mesmo motivo.
        var texto = aviso;
        var cortar = texto.IndexOf(':');
        if (cortar > 0)
        {
            texto = texto[..cortar];
        }
        else if (texto.Length > 60)
        {
            texto = texto[..60];
        }

        return texto.Replace("\r", " ").Replace("\n", " ");
    }

    private static void EscreverEvidencia(
        string nome,
        StringBuilder relatorio,
        SortedDictionary<TextEditLevel, int> porNivel)
    {
        var dir = Path.Combine(AnalysisTestSupport.ArtifactsDirectory, "textedit");
        Directory.CreateDirectory(dir);

        var sb = new StringBuilder();
        sb.AppendLine("S11 — niveis de edicao por objeto de texto (texto original + 'X')");
        sb.AppendLine();
        foreach (var (nivel, n) in porNivel)
        {
            sb.AppendLine($"TOTAL {nivel} = {n.ToString(CultureInfo.InvariantCulture)}");
        }

        sb.AppendLine();
        sb.Append(relatorio);

        File.WriteAllText(Path.Combine(dir, nome), sb.ToString());
    }

    // ------------------------------------------- caixa de edicao no lugar --

    /// <summary>
    /// Cantos em pixels de dispositivo, na ordem de contorno do
    /// <see cref="ModelQuad"/>, para um retangulo do tamanho pedido.
    /// </summary>
    private static PdfPoint[] Retangulo(double esquerda, double topo, double largura, double altura) =>
    [
        new(esquerda, topo),
        new(esquerda + largura, topo),
        new(esquerda + largura, topo + altura),
        new(esquerda, topo + altura),
    ];

    [Fact]
    public void CaixaDeEdicao_CobreOQuadrilateroComMargem()
    {
        var obj = MakeObject("TOTAL: R$ 950,00", advancePt: 200, fontSize: 12);

        var box = InlineEditLayout.Build(obj, Retangulo(10, 20, 100, 14), scale: 1.0, _engine);

        Assert.Equal(7, box.X, 6);                                  // 10 - 3 de margem
        Assert.Equal(17, box.Y, 6);                                 // 20 - 3 de margem
        Assert.Equal(106, box.Width, 6);                            // 100 + 2*3
        Assert.Equal(20, box.Height, 6);                            // 14 + 2*3
        Assert.Equal("TOTAL: R$ 950,00", box.Text);
        Assert.Equal(TextEditLevel.Native, box.Level);
    }

    [Fact]
    public void CaixaDeEdicao_FonteVemDoObjeto_EscalaVemDoZoom()
    {
        var obj = MakeObject("TOTAL", advancePt: 200, fontSize: 12, fontWeight: 700);

        // scale 2.0 = zoom 200%: o corpo da fonte dobra, a caixa nao.
        var box = InlineEditLayout.Build(obj, Retangulo(0, 0, 80, 12), scale: 2.0, _engine);

        Assert.Equal(24, box.FontSizePx, 6);
        Assert.True(box.IsBold);
        Assert.False(box.IsItalic);
        Assert.Equal("Arial", box.FontFamily);
    }

    [Fact]
    public void CaixaDeEdicao_CorDoTextoVaiParaACaixa()
    {
        var vermelho = ModelColor.FromRgb(0.8, 0.1, 0.1);
        var obj = MakeObject("TOTAL", advancePt: 200, fillColor: vermelho);

        var box = InlineEditLayout.Build(obj, Retangulo(0, 0, 80, 12), scale: 1.0, _engine);

        Assert.Equal(vermelho, box.FillColor);
    }

    [Fact]
    public void CaixaDeEdicao_GlifoUnico_RecebeLarguraMinima()
    {
        // Um glifo so daria uma caixa de poucos pixels: sem piso, nao ha nem
        // onde clicar.
        var obj = MakeObject("l", advancePt: 200, fontSize: 12);

        var box = InlineEditLayout.Build(obj, Retangulo(50, 50, 2, 12), scale: 1.0, _engine);

        Assert.Equal(InlineEditLayout.MinimumWidthPx, box.Width, 6);
    }

    [Fact]
    public void CaixaDeEdicao_ObjetoNaoEditavel_TrazVereditoEMotivoDoMotor()
    {
        // A UI nao tem regra propria de editabilidade (armadilha nº 8 da S09):
        // quem diz se a caixa abre e o motor, e o motivo vem pronto para a
        // barra de status.
        var obj = MakeObject("Texto invisivel", advancePt: 200, renderMode: TextRenderMode.Invisible);

        var box = InlineEditLayout.Build(obj, Retangulo(0, 0, 80, 12), scale: 1.0, _engine);

        Assert.False(box.CanApply);
        Assert.NotNull(box.Warning);
        Assert.Contains("Tr 3", box.Warning);
    }

    [Fact]
    public void CaixaDeEdicao_RotacaoVemDoQuadrilateroNaoDaMatriz()
    {
        // Em pagina com /Rotate a matriz e o quadrilatero discordam; a caixa
        // tem de seguir o quadrilatero, que e o que o usuario ve.
        var obj = MakeObject("Texto girado", advancePt: 120, rotationDeg: 30);

        var box = InlineEditLayout.Build(obj, Retangulo(0, 0, 100, 14), scale: 1.0, _engine);

        Assert.Equal(30, box.RotationDegrees, 3);
    }

    [Fact]
    public void CaixaDeEdicao_SemCantos_FalhaEmVezDeDesenharNoCantoErrado()
    {
        var obj = MakeObject("TOTAL", advancePt: 200);

        Assert.Throws<ArgumentException>(
            () => InlineEditLayout.Build(obj, Array.Empty<PdfPoint>(), scale: 1.0, _engine));
    }

    // ------------------------------------------------------------ apoio --

    /// <summary>
    /// Monta um <see cref="TextObject"/> coerente: matriz, quadrilatero e caixa
    /// derivados do mesmo avanco, na convencao vetor-linha do PDF
    /// (<c>x' = A*x + C*y + E</c>, <c>y' = B*x + D*y + F</c>).
    /// </summary>
    /// <param name="advancePt">
    /// Largura do texto ao longo da direcao de leitura, em pontos. E um numero
    /// literal do teste — nao vem da medida do motor, para o teste nao se
    /// auto-confirmar.
    /// </param>
    private static TextObject MakeObject(
        string text,
        double advancePt,
        string family = "Arial",
        double fontSize = 12,
        double rotationDeg = 0,
        double horizScale = 100,
        double rise = 0,
        double baselineX = 72,
        double baselineY = 540,
        string encoding = "WinAnsiEncoding",
        TextRenderMode renderMode = TextRenderMode.Fill,
        WritingMode writingMode = WritingMode.Horizontal,
        double confidence = 1.0,
        string? confidenceReason = null,
        EditCapability capability = EditCapability.Native,
        double charSpacing = 0,
        double wordSpacing = 0,
        ModelColor? fillColor = null,
        byte[]? operandBytes = null,
        bool hasToUnicode = false,
        int fontWeight = 400,
        FontStyle fontStyle = FontStyle.Normal,
        string id = "p0/t7")
    {
        var rad = rotationDeg * (Math.PI / 180.0);
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);

        // [Tfs*Th/100 0 0 Tfs 0 Ts] x Tm(rotacao) — a mesma ordem do
        // ContentStreamWalker.Emit. Primeira coluna (A,B) = direcao de avanco
        // escalada; segunda coluna (C,D) = eixo vertical escalado.
        var hScale = fontSize * (horizScale / 100.0);
        var matrix = new ModelMatrix(
            A: hScale * cos,
            B: hScale * sin,
            C: -fontSize * sin,
            D: fontSize * cos,
            E: baselineX,
            F: baselineY);

        // Retangulo do proprio texto: lados paralelos e perpendiculares ao
        // avanco. u = direcao de leitura, v = perpendicular (para cima).
        var (ux, uy) = (cos, sin);
        var (vx, vy) = (-sin, cos);
        var height = fontSize;

        static ModelPoint P(double x, double y) => new(x, y);
        var o = (X: baselineX, Y: baselineY);
        var quad = new ModelQuad(
            P(o.X, o.Y),
            P(o.X + (advancePt * ux), o.Y + (advancePt * uy)),
            P(o.X + (advancePt * ux) + (height * vx), o.Y + (advancePt * uy) + (height * vy)),
            P(o.X + (height * vx), o.Y + (height * vy)));

        return new TextObject
        {
            Id = id,
            PageIndex = 0,
            BoundingBox = quad.Bounds,
            Quad = quad,
            TransformMatrix = matrix,
            OriginalText = text,
            CurrentText = text,
            Font = new FontInfo
            {
                ResourceName = "F1",
                BaseFont = family,
                Subtype = "TrueType",
                Encoding = encoding,
                HasToUnicode = hasToUnicode,
                Weight = fontWeight,
            },
            FontSize = fontSize,
            FontWeight = fontWeight,
            FontStyle = fontStyle,
            FillColor = fillColor ?? ModelColor.Black,
            LetterSpacing = charSpacing,
            WordSpacing = wordSpacing,
            SourceStreamId = "p0/c0",
            OperatorRange = new OperatorRange(100, 140),
            ResourceName = "F1",
            Encoding = encoding,
            TextRenderMode = renderMode,
            HorizScale = horizScale,
            Rise = rise,
            WritingMode = writingMode,
            Confidence = confidence,
            ConfidenceReason = confidenceReason,
            EditCapability = capability,
            SourceOperandBytes = operandBytes ?? Encoding.Latin1.GetBytes($"({text})"),
            LetterCount = text.Length,
        };
    }
}
