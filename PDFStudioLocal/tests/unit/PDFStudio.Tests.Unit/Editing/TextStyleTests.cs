using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;
using SkiaSharp;
using Xunit;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// S11b tarefa 1 — <b>troca de estilo</b> (fonte, corpo e cor) de um bloco
/// existente: o plano do motor e o comando que muda o modelo.
/// </summary>
/// <remarks>
/// <para>
/// <b>O que estes testes medem.</b> O plano do motor diz <i>o que</i> sera
/// reemitido (o <c>Tf</c> novo, o operador de cor e as <b>restauracoes</b>) e o
/// comando diz <i>o que</i> muda no modelo. Sao duas metades da mesma promessa,
/// e cada uma pode quebrar sozinha: um plano correto com um comando que nao
/// escreve o campo nao grava nada, e um comando correto com um plano sem
/// restauracao pinta o resto da pagina.
/// </para>
/// <para>
/// <b>Sem Skia aqui dentro, com uma excecao.</b> Quase todos os casos usam
/// objetos sinteticos com medida conhecida. A excecao e o caso de "so cabe
/// reduzindo": ele precisa da largura real de uma palavra de Arial para montar
/// uma caixa <i>quase</i> larga o bastante — e por isso tem guarda de vacuidade
/// (sem a fonte instalada o teste falha em vez de passar sem medir).
/// </para>
/// <para>
/// <b>A cor nao se prova aqui.</b> Que o preenchimento mudou de verdade so se
/// demonstra em <b>pixel renderizado</b>; isso e o
/// <see cref="TextStylePixelTests"/>. Este arquivo prova a <i>instrucao</i>.
/// </para>
/// </remarks>
public sealed class TextStyleTests
{
    private static readonly ModelColor Red = new(255, 255, 0, 0);

    // ------------------------------------------------------------ apoio ----

    /// <summary>
    /// Bloco sintetico com a medida declarada pelo proprio teste.
    /// </summary>
    /// <remarks>
    /// <paramref name="advancePt"/> e a largura do quadrilatero — a mesma coisa
    /// que <c>TextEngine.AvailableWidthAlongAdvance</c> le. Declarar a medida em
    /// vez de deriva-la da fonte e o que impede o teste de concordar consigo
    /// mesmo: a assercao compara com um numero escrito a mao, nao com a medida
    /// que o proprio codigo acabou de fazer.
    /// </remarks>
    private static TextObject MakeObject(
        string text,
        double advancePt,
        string family = "Arial",
        double fontSize = 12,
        double? rawFontSize = null,
        ModelColor? fillColor = null,
        string? fillColorOperator = null,
        bool fillColorUnresolved = false,
        TextRenderMode renderMode = TextRenderMode.Fill,
        WritingMode writingMode = WritingMode.Horizontal,
        string id = "p0/t0")
    {
        var matrix = new ModelMatrix(fontSize, 0, 0, fontSize, 72, 540);
        var quad = new ModelQuad(
            new ModelPoint(72, 540),
            new ModelPoint(72 + advancePt, 540),
            new ModelPoint(72 + advancePt, 540 + fontSize),
            new ModelPoint(72, 540 + fontSize));

        return new TextObject
        {
            Id = id,
            PageIndex = 0,
            BoundingBox = quad.Bounds,
            Quad = quad,
            TransformMatrix = matrix,
            SourceStreamId = "p0/c0",
            OriginalText = text,
            CurrentText = text,
            Font = new FontInfo
            {
                ResourceName = "F1",
                BaseFont = family,
                Subtype = "TrueType",
                Encoding = "WinAnsiEncoding",
            },
            FontSize = fontSize,
            RawFontSize = rawFontSize ?? fontSize,
            ResourceName = "F1",
            Encoding = "WinAnsiEncoding",
            FillColor = fillColor ?? ModelColor.Black,
            FillColorOperator = fillColorOperator,
            FillColorUnresolved = fillColorUnresolved,
            TextRenderMode = renderMode,
            WritingMode = writingMode,
            Confidence = 1.0,
            EditCapability = EditCapability.Native,
        };
    }

    private static string LocateOrSkip(string family)
    {
        var path = new WindowsFontFileLocator().Locate(family);
        Assert.True(
            !string.IsNullOrEmpty(path),
            $"guarda de vacuidade: '{family}' nao esta instalada neste host");
        return path!;
    }

    // ============================================ A. o plano do motor ----

    [Fact]
    public void SemEstilo_DelegaParaAEdicaoComum()
    {
        // Pedido vazio nao e um caso especial do motor de estilo: e a edicao de
        // texto da S11. Um segundo caminho para a mesma coisa divergiria.
        var obj = MakeObject("Total", advancePt: 40);
        var engine = new TextEngine();

        var comEstilo = engine.EditWithStyle(obj, "Total 2", style: null, obstacles: null);
        var comum = engine.Edit(obj, "Total 2");

        Assert.Equal(comum.CanApply, comEstilo.CanApply);
        Assert.Equal(comum.Level, comEstilo.Level);
        Assert.Null(comEstilo.Style);
        Assert.Null(comEstilo.Insertion);
    }

    [Fact]
    public void SoCor_PlanejaOperadorEDevolucaoDoOriginal()
    {
        var obj = MakeObject("Total", advancePt: 40);
        var plan = new TextEngine().EditWithStyle(
            obj, "Total", new TextStyleRequest(FillColor: Red), obstacles: null);

        Assert.True(plan.CanApply, plan.Warning);
        Assert.NotNull(plan.Style);

        // A cor pedida e a instrucao que entra...
        Assert.Equal("1 0 0 rg", plan.Style.FillColorOperator);

        // ...e o preto do original e a que volta depois do trecho. Sem isto o
        // texto seguinte do mesmo BT/ET ficaria vermelho.
        Assert.Equal("0 g", plan.Style.RestoreFillColorOperator);
    }

    [Fact]
    public void SoCor_NaoMexeNoTfNemEmbutiFonte()
    {
        var obj = MakeObject("Total", advancePt: 40);
        var plan = new TextEngine().EditWithStyle(
            obj, "Total", new TextStyleRequest(FillColor: Red), obstacles: null);

        Assert.True(plan.CanApply, plan.Warning);
        Assert.Null(plan.Style!.RawFontSize);
        Assert.Null(plan.Style.FontResourceName);
        Assert.Null(plan.Style.RestoreFontResourceName);
        Assert.Null(plan.EmbeddedFont);
        Assert.Equal(TextEditLevel.Native, plan.Level);
    }

    [Fact]
    public void CorCinza_UsaOperadorG()
    {
        // 128/255 = 0,50196 -> "0.502". O operador cinza e o mesmo desenho do
        // "0.502 0.502 0.502 rg" com um terco dos operandos.
        var obj = MakeObject("Total", advancePt: 40);
        var plan = new TextEngine().EditWithStyle(
            obj, "Total", new TextStyleRequest(FillColor: new ModelColor(255, 128, 128, 128)),
            obstacles: null);

        Assert.True(plan.CanApply, plan.Warning);
        Assert.Equal("0.502 g", plan.Style!.FillColorOperator);
    }

    [Fact]
    public void RestauracaoDaCor_SegueOOperadorQueEstavaNoArquivo()
    {
        // Quando o objeto guarda o operador de cor do arquivo, e ELE que volta —
        // nao um equivalente reconstruido a partir do RGB.
        //
        // ARMADILHA MEDIDA (S11ba): este teste escolhia RGB 51/102/153, que dao
        // EXATAMENTE 0.2/0.4/0.6 — o mesmo texto do operador do arquivo. Os
        // dois caminhos (devolver `obj.FillColorOperator` e reconstruir do RGB)
        // produziam a mesma string, e a mutacao que troca um pelo outro
        // SOBREVIVEU: o teste nao media a decisao que o seu proprio nome
        // anuncia. O RGB abaixo nao e representavel em 4 casas (50/255 =
        // 0.196078...), entao "reconstruir" da texto diferente — e a assercao
        // de controle no fim impediria o teste de voltar a ser vacuo.
        var obj = MakeObject(
            "Total", advancePt: 40,
            fillColor: new ModelColor(255, 50, 100, 150),
            fillColorOperator: "0.2 0.4 0.6 rg");

        var plan = new TextEngine().EditWithStyle(
            obj, "Total", new TextStyleRequest(FillColor: Red), obstacles: null);

        Assert.True(plan.CanApply, plan.Warning);
        Assert.Equal("0.2 0.4 0.6 rg", plan.Style!.RestoreFillColorOperator);

        // Controle: o que o RGB reconstruiria e OUTRO texto. Se os dois fossem
        // iguais, a assercao acima passaria pelos dois caminhos e nao provaria
        // qual deles o motor tomou.
        Assert.NotEqual("0.1961 0.3922 0.5882 rg", plan.Style!.RestoreFillColorOperator);
    }

    [Fact]
    public void SoTamanho_EscalaOTfCruEDevolveORecursoOriginal()
    {
        var obj = MakeObject("Total", advancePt: 40, fontSize: 12, rawFontSize: 12);
        var plan = new TextEngine().EditWithStyle(
            obj, "Total", new TextStyleRequest(FontSizePt: 24), obstacles: null);

        Assert.True(plan.CanApply, plan.Warning);

        // O operando cru de Tf e o dobro — nao o corpo efetivo (24), que ja
        // carrega a escala da matriz. Reemitir o efetivo aplicaria Tm duas vezes.
        Assert.Equal(24, plan.Style!.RawFontSize!.Value, 6);

        // A familia nao muda, entao o RECURSO continua o mesmo — e reemitido com
        // o operando novo. O Tf tem de voltar ao operando antigo no fim do
        // trecho, senao o texto seguinte do mesmo BT/ET sairia com o corpo novo.
        Assert.Equal("F1", plan.Style.FontResourceName);
        Assert.Equal("F1", plan.Style.RestoreFontResourceName);
        Assert.Null(plan.EmbeddedFont);
        Assert.Equal(TextEditLevel.Native, plan.Level);
    }

    [Fact]
    public void AumentarOCorpo_NaoForcaReflow()
    {
        // O texto nao mudou: aumentar o corpo faz a caixa crescer junto com o
        // texto. Forcar reflow aqui quebraria a linha sozinho, e o usuario
        // pediu outra coisa.
        var obj = MakeObject("Total", advancePt: 40, fontSize: 12);
        var plan = new TextEngine().EditWithStyle(
            obj, "Total", new TextStyleRequest(FontSizePt: 24), obstacles: null);

        Assert.True(plan.CanApply, plan.Warning);
        Assert.Null(plan.Reflow);
    }

    [Fact]
    public void FamiliaDiferente_EmbutiFonteNovaEMantemORecursoDeOrigem()
    {
        var path = LocateOrSkip("Times New Roman");

        var obj = MakeObject("Total", advancePt: 40);
        var plan = new TextEngine().EditWithStyle(
            obj, "Total",
            new TextStyleRequest("Times New Roman", path, null, null),
            obstacles: null);

        Assert.True(plan.CanApply, plan.Warning);
        Assert.NotNull(plan.EmbeddedFont);
        Assert.Equal("Times New Roman", plan.EmbeddedFont!.Family);

        // O recurso de ORIGEM viaja no plano: e ele que faz o Tf voltar depois
        // do trecho, para o texto seguinte nao herdar a fonte nova.
        Assert.Equal("F1", plan.EmbeddedFont.OriginalResourceName);
        Assert.Equal(TextEditLevel.FontReconstruction, plan.Level);

        // O recurso NOVO e escolhido pelo writer (nao cabe ao motor inventar um
        // nome que pode colidir com o que ja existe na pagina).
        Assert.Null(plan.Style!.FontResourceName);
    }

    [Fact]
    public void FamiliaDiferente_SemArquivoLocalizado_Recusa()
    {
        // Sem o arquivo nao ha /FontFile2: o PDF abriria com a fonte
        // substituida em outro computador. Recusa, nao aviso.
        var obj = MakeObject("Total", advancePt: 40);
        var plan = new TextEngine().EditWithStyle(
            obj, "Total",
            new TextStyleRequest("FonteQueNaoExisteNesteHost", null, null, null),
            obstacles: null);

        Assert.False(plan.CanApply);
        Assert.Contains("arquivo", plan.Warning);
    }

    [Fact]
    public void FamiliaDiferente_SemGlifoNaFonteNova_Recusa()
    {
        var path = LocateOrSkip("Times New Roman");

        // A cedilha existe em Times New Roman; o que nao existe e o glifo para
        // um caractere fora do WinAnsi — o caminho de recusa por byte.
        var obj = MakeObject("Total", advancePt: 40);
        var plan = new TextEngine().EditWithStyle(
            obj, "Total \u0416\u0418",   // cirilico: fora do WinAnsi
            new TextStyleRequest("Times New Roman", path, null, null),
            obstacles: null);

        Assert.False(plan.CanApply);
        Assert.Contains("WinAnsiEncoding", plan.Warning);
    }

    [Fact]
    public void CorpoNaoPositivo_Recusa()
    {
        var obj = MakeObject("Total", advancePt: 40);
        var plan = new TextEngine().EditWithStyle(
            obj, "Total", new TextStyleRequest(FontSizePt: 0), obstacles: null);

        Assert.False(plan.CanApply);
        Assert.Contains("maior que zero", plan.Warning);
    }

    [Fact]
    public void ObjetoComPattern_NaoTrocaCor()
    {
        // Nao ha operador de cor para restaurar depois: o preenchimento original
        // e um padrao, nao um RGB. Trocar apagaria o padrao.
        var obj = MakeObject("Total", advancePt: 40, fillColorUnresolved: true);
        var plan = new TextEngine().EditWithStyle(
            obj, "Total", new TextStyleRequest(FillColor: Red), obstacles: null);

        Assert.False(plan.CanApply);
        Assert.Contains("padrao", plan.Warning);
    }

    [Fact]
    public void TextoInvisivel_NaoTrocaEstilo()
    {
        // Tr 3 e a camada de OCR: trocar a cor ou a fonte mexeria em algo que a
        // pagina inteira usa para outra coisa.
        var obj = MakeObject("Total", advancePt: 40, renderMode: TextRenderMode.Invisible);
        var plan = new TextEngine().EditWithStyle(
            obj, "Total", new TextStyleRequest(FillColor: Red), obstacles: null);

        Assert.False(plan.CanApply);
        Assert.Contains("invisivel", plan.Warning);
    }

    [Fact]
    public void EscritaVertical_Recusa()
    {
        var obj = MakeObject("Total", advancePt: 40, writingMode: WritingMode.Vertical);
        var plan = new TextEngine().EditWithStyle(
            obj, "Total", new TextStyleRequest(FillColor: Red), obstacles: null);

        Assert.False(plan.CanApply);
        Assert.Contains("horizontal", plan.Warning);
    }

    [Fact]
    public void TextoQueNaoCabe_RecusaEmVezDeTransbordar()
    {
        // Palavra unica, muito mais larga que a caixa: o reflow nao tem onde
        // quebrar. Gravar assim jogaria o texto por cima do que vem depois.
        var obj = MakeObject("Total", advancePt: 40, fontSize: 12);
        var plan = new TextEngine().EditWithStyle(
            obj, "Supercalifragilisticoespialidoso",
            new TextStyleRequest(FontSizePt: 36), obstacles: null);

        Assert.False(plan.CanApply);
        Assert.Contains("nao cabe", plan.Warning);
    }

    [Fact]
    public void ReduzirSeriaNecessario_RecusaEmVezDeReduzirSozinho()
    {
        // Caixa 13% menor que a palavra: nao cabe em 100%, cabe em 85%. A S13
        // reduziria para 85% em silencio; numa troca de corpo EXPLICITA isso
        // contradiz o pedido (o usuario escreveu 12 pt e receberia 10,2 pt).
        var typeface = SKTypeface.FromFamilyName("Arial");
        Assert.NotNull(typeface);

        var wordWidth = TextEngine.MeasureEmAdvance(typeface, "mm") * 12;
        Assert.True(wordWidth > 1, "medida de Arial suspeita — o caso nao seria exercido");

        var obj = MakeObject("ii", advancePt: wordWidth * 0.87);
        var plan = new TextEngine().EditWithStyle(
            obj, "mm", new TextStyleRequest(FontSizePt: 12, FillColor: Red), obstacles: null);

        Assert.False(plan.CanApply);
        Assert.Contains("reduzindo a fonte", plan.Warning);
        Assert.Contains("contradiria", plan.Warning);
    }

    [Fact]
    public void TextoMaiorQueQuebra_RefluiMantendoOCorpoPedido()
    {
        // Aqui o texto cabe quebrando em varias linhas, sem reduzir nada: o
        // reflow e a resposta certa e o corpo pedido tem de ser preservado.
        var obj = MakeObject("Total", advancePt: 60, fontSize: 12);
        var plan = new TextEngine().EditWithStyle(
            obj, "Total de vendas do trimestre encerrado",
            new TextStyleRequest(FillColor: Red), obstacles: null);

        Assert.True(plan.CanApply, plan.Warning);

        var reflow = plan.Reflow;
        Assert.NotNull(reflow);
        Assert.Equal(1.0, reflow!.FontScale, 6);
        Assert.True(reflow.Lines.Count > 1, "o caso nao quebrou em linhas");

        Assert.NotNull(plan.Style);
        Assert.Equal("1 0 0 rg", plan.Style!.FillColorOperator);
    }

    // ================================================= B. o comando ----

    [Fact]
    public void Comando_AplicarEDesfazer_VoltaAoEstiloDeAntes()
    {
        var path = LocateOrSkip("Times New Roman");
        var obj = MakeObject("Total", advancePt: 40);
        var engine = new TextEngine();

        var cmd = new ChangeTextStyleCommand(
            obj, new TextStyleRequest("Times New Roman", path, 20, Red), engine);

        Assert.False(obj.IsModified, "construir o comando nao pode mudar o modelo");

        cmd.Execute();
        Assert.Equal("Times New Roman", obj.CurrentFontFamily);
        Assert.Equal(path, obj.CurrentFontFilePath);
        Assert.Equal(20, obj.CurrentFontSize);
        Assert.Equal(Red, obj.CurrentFillColor);
        Assert.True(obj.IsModified);
        Assert.True(obj.IsStyleModified);

        cmd.Undo();

        // O memento guarda null, nao o valor resolvido: "igual ao original" tem
        // de voltar como null, senao o objeto fica marcado como modificado.
        Assert.Null(obj.CurrentFontFamily);
        Assert.Null(obj.CurrentFontFilePath);
        Assert.Null(obj.CurrentFontSize);
        Assert.Null(obj.CurrentFillColor);
        Assert.False(obj.IsModified);
    }

    [Fact]
    public void Comando_EstiloVazio_NaoEhComando()
    {
        var obj = MakeObject("Total", advancePt: 40);

        var error = Assert.Throws<InvalidOperationException>(
            () => new ChangeTextStyleCommand(obj, new TextStyleRequest(), new TextEngine()));

        Assert.Contains("vazio", error.Message);
    }

    [Fact]
    public void Comando_RecusadoPeloMotor_NaoTocaNoModelo()
    {
        var obj = MakeObject("Total", advancePt: 40);

        var error = Assert.Throws<InvalidOperationException>(
            () => new ChangeTextStyleCommand(
                obj,
                new TextStyleRequest("FonteQueNaoExisteNesteHost", null, null, null),
                new TextEngine()));

        Assert.Contains("arquivo", error.Message);
        Assert.Null(obj.CurrentFontFamily);
        Assert.Null(obj.CurrentFontSize);
        Assert.Null(obj.CurrentFillColor);
        Assert.False(obj.IsModified);
    }

    [Fact]
    public void Comando_DescreveEDescreveNoJournal()
    {
        var obj = MakeObject("Total", advancePt: 40);
        var cmd = new ChangeTextStyleCommand(
            obj, new TextStyleRequest(FontSizePt: 18, FillColor: Red), new TextEngine());

        Assert.Contains("corpo 18", cmd.Description);
        Assert.Contains("cor", cmd.Description);

        var record = cmd.Serialize();
        Assert.Equal(obj.Id, record.ObjectHash);
        Assert.Contains("ChangeTextStyleCommand", record.Type);
        Assert.False(string.IsNullOrWhiteSpace(record.Payload));
    }

    [Fact]
    public void Comando_NaoCoalesce()
    {
        // Juntar duas trocas de estilo numa entrada de undo faria o usuario
        // desfazer duas coisas de uma vez.
        var obj = MakeObject("Total", advancePt: 40);
        var engine = new TextEngine();
        var primeira = new ChangeTextStyleCommand(obj, new TextStyleRequest(FillColor: Red), engine);
        var segunda = new ChangeTextStyleCommand(obj, new TextStyleRequest(FontSizePt: 14), engine);

        Assert.False(segunda.TryCoalesce(primeira));
    }

    [Fact]
    public void Comando_NaoMudaOTexto()
    {
        // O estilo e o texto sao comandos diferentes de proposito: quem desfaz
        // a cor nao pode perder o que foi digitado.
        var obj = MakeObject("Total", advancePt: 40);
        obj.CurrentText = "Totais";

        var cmd = new ChangeTextStyleCommand(
            obj, new TextStyleRequest(FillColor: Red), new TextEngine());
        cmd.Execute();

        Assert.Equal("Totais", obj.CurrentText);
        Assert.Equal("Total", obj.OriginalText);
    }
}
