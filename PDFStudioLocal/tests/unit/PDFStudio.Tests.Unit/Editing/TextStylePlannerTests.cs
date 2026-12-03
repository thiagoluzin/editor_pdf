using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using Xunit;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// S11c — <see cref="TextStylePlanner"/>: o que o painel de estilo <b>pede</b> e
/// o que ele <b>mostra</b>, antes de qualquer coisa ser aplicada.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que a decisao saiu da UI.</b> O projeto de teste de unidade nao
/// referencia WPF, entao uma regra escrita no painel nasce sem teste — foi o que
/// a armadilha nº 8 da S09 fechou quando achou duas regras de editabilidade
/// vivendo na interface. Aqui mora tudo o que o painel decide: qual e a
/// diferenca pedida, quando ela e vazia, e o que mostrar quando o motor recusa.
/// O painel so transporta.
/// </para>
/// <para>
/// <b>O teste que sustenta a sessao e <see cref="Diferenca_SoComCor_NaoPedeTrocaDeFonte"/>.</b>
/// Se o pedido carregasse os tres campos do painel em vez da diferenca, trocar a
/// cor de um texto tambem pediria troca de fonte — e a S14 mediu <b>570.448
/// bytes</b> de fonte embutida por troca. O estrago nao aparece na cor: aparece
/// no tamanho do arquivo e na metrica da fonte.
/// </para>
/// <para>
/// <b>O que estes testes nao provam.</b> Que a cor mudou no PDF. Isso e pixel, e
/// mora no <c>TextStylePixelTests</c> e na evidencia de documento real da S11c.
/// </para>
/// </remarks>
public sealed class TextStylePlannerTests
{
    private static readonly ModelColor Red = new(255, 255, 0, 0);
    private static readonly ModelColor Blue = new(255, 0, 0, 255);

    // ------------------------------------------------------------ apoio ----

    /// <summary>Bloco sintetico com medida e estilo declarados pelo teste.</summary>
    /// <remarks>
    /// <b>O <c>/BaseFont</c> e montado como o analyzer monta.</b>
    /// <see cref="FontInfo.SubsetPrefix"/> vem <b>sem</b> o <c>+</c> (contrato de
    /// <see cref="FontInfo"/>, conferido em arquivo real por
    /// <c>FontEmbeddingStateTests</c> e <c>PdfAnalyzerTrapTests</c>) e o nome no
    /// PDF e <c>ABCDEE+Nome</c>. A primeira versao deste apoio concatenava
    /// <c>subsetPrefix + family</c> e recebia <c>"ABCDEE+"</c> do teste: o objeto
    /// saia com o nome certo por acidente e <b>nenhum PDF real produz um
    /// <c>/BaseFont</c> sem o <c>+</c></b>. Foi por esse buraco que o separador
    /// sobrando em <see cref="TextStylePlanner.EffectiveFamily"/> passou — o
    /// teste media um objeto que nao existe.
    /// </remarks>
    private static TextObject MakeObject(
        string text = "Total",
        double advancePt = 60,
        string family = "Arial",
        string subsetPrefix = "",
        double fontSize = 12,
        ModelColor? fillColor = null,
        bool fillColorUnresolved = false,
        TextRenderMode renderMode = TextRenderMode.Fill,
        WritingMode writingMode = WritingMode.Horizontal)
    {
        var matrix = new ModelMatrix(fontSize, 0, 0, fontSize, 72, 540);
        var quad = new ModelQuad(
            new ModelPoint(72, 540),
            new ModelPoint(72 + advancePt, 540),
            new ModelPoint(72 + advancePt, 540 + fontSize),
            new ModelPoint(72, 540 + fontSize));

        return new TextObject
        {
            Id = "p0/t0",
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
                BaseFont = subsetPrefix.Length > 0 ? subsetPrefix + "+" + family : family,
                SubsetPrefix = subsetPrefix,
                IsSubset = subsetPrefix.Length > 0,
                Subtype = "TrueType",
                Encoding = "WinAnsiEncoding",
            },
            FontSize = fontSize,
            RawFontSize = fontSize,
            ResourceName = "F1",
            Encoding = "WinAnsiEncoding",
            FillColor = fillColor ?? ModelColor.Black,
            FillColorUnresolved = fillColorUnresolved,
            TextRenderMode = renderMode,
            WritingMode = writingMode,
            Confidence = 1.0,
            EditCapability = EditCapability.Native,
        };
    }

    /// <summary>Motor que falha se for consultado — prova que a previa nao chamou.</summary>
    private sealed class MotorProibido : ITextEngine
    {
        public TextEditPlan Edit(TextObject obj, string newText) =>
            throw new InvalidOperationException(
                "o motor foi consultado num pedido que nao muda nada");

        /// <remarks>
        /// <b><c>EditWithStyle</c> e sobrescrito tambem.</b> O padrao da interface
        /// delega para <c>Edit</c>, entao hoje um override so do <c>Edit</c> ja
        /// bastaria — mas o teste passaria a depender da cadeia de delegacao da
        /// interface, e trocar aquele padrao desligaria a guarda em silencio. A
        /// mutacao T07 (a previa consultar o motor num pedido vazio) tem de ser
        /// pega por esta excecao, e nao por acidente.
        /// </remarks>
        public TextEditPlan EditWithStyle(
            TextObject obj,
            string newText,
            TextStyleRequest? style,
            IReadOnlyList<ModelBounds>? obstacles) =>
            throw new InvalidOperationException(
                "o motor foi consultado num pedido que nao muda nada");
    }

    // ========================================= A. a diferenca pedida ----

    [Fact]
    public void Diferenca_SoComCor_NaoPedeTrocaDeFonte()
    {
        // O painel manda sempre os tres controles; o que vira pedido e so o que
        // difere. Sem isso, "mudar a cor" trocaria a fonte — 570 KB por clique.
        var obj = MakeObject(family: "Arial", fillColor: ModelColor.Black);

        var pedido = TextStylePlanner.DeltaRequest(
            obj, family: "Arial", filePath: @"C:\Windows\Fonts\arial.ttf",
            sizePt: 12, fillColor: Red);

        Assert.Null(pedido.FontFamily);
        Assert.Null(pedido.FontFilePath);
        Assert.Null(pedido.FontSizePt);
        Assert.Equal(Red, pedido.FillColor);
    }

    [Fact]
    public void Diferenca_ComOFamiliaDoSubset_NaoPedeTrocaDeFonte()
    {
        // O /BaseFont de um subset e "ABCDEE+ArialMT"; o nome que o usuario ve na
        // lista e "ArialMT". Comparar com o prefixo faria o painel oferecer uma
        // troca de fonte que ninguem pediu.
        //
        // O apoio recebe o prefixo SEM o `+`, que e o que o analyzer guarda. O
        // separador e conferido aqui em separado porque foi ele que sobrou na
        // primeira versao: `EffectiveFamily` devolvia "+ArialMT", o painel via
        // diferenca de familia e o motor recusava a troca de COR por falta de
        // arquivo.
        var obj = MakeObject(family: "ArialMT", subsetPrefix: "ABCDEE");

        Assert.Equal("ABCDEE+ArialMT", obj.Font!.BaseFont);
        Assert.Equal("ArialMT", TextStylePlanner.EffectiveFamily(obj));

        var pedido = TextStylePlanner.DeltaRequest(obj, family: "ArialMT", fillColor: Red);

        Assert.Null(pedido.FontFamily);
        Assert.Equal(Red, pedido.FillColor);
    }

    [Fact]
    public void Diferenca_ComOCorpoAtual_NaoPedeCorpo()
    {
        var obj = MakeObject(fontSize: 12);

        var pedido = TextStylePlanner.DeltaRequest(obj, sizePt: 12, fillColor: Red);

        Assert.Null(pedido.FontSizePt);
        Assert.Equal(Red, pedido.FillColor);
    }

    [Fact]
    public void Diferenca_ComACorAtual_NaoPedeCor()
    {
        var obj = MakeObject(fillColor: ModelColor.Black);

        var pedido = TextStylePlanner.DeltaRequest(obj, fillColor: ModelColor.Black);

        Assert.Null(pedido.FillColor);
        Assert.True(pedido.IsEmpty);
    }

    [Fact]
    public void Diferenca_ComTudoIgual_SaiVazio()
    {
        // Pedido vazio e "nada a mudar", nao um comando que empilha uma entrada
        // de undo sem efeito.
        var obj = MakeObject(family: "Arial", fontSize: 12, fillColor: ModelColor.Black);

        var pedido = TextStylePlanner.DeltaRequest(
            obj, family: "Arial", filePath: "arial.ttf", sizePt: 12, fillColor: ModelColor.Black);

        Assert.True(pedido.IsEmpty);
    }

    [Fact]
    public void Diferenca_CorpoQuaseIgual_NaoConta()
    {
        // O modelo carrega 11,995 pt vindo da matriz do PDF. Abrir o painel e nao
        // mexer em nada nao pode marcar "mudou o corpo".
        var obj = MakeObject(fontSize: 11.995);

        var pedido = TextStylePlanner.DeltaRequest(obj, sizePt: 12);

        Assert.Null(pedido.FontSizePt);
        Assert.True(pedido.IsEmpty);
    }

    [Fact]
    public void Diferenca_CorpoDiferenteDeVerdade_Conta()
    {
        var obj = MakeObject(fontSize: 12);

        var pedido = TextStylePlanner.DeltaRequest(obj, sizePt: 18);

        Assert.Equal(18, pedido.FontSizePt);
    }

    [Fact]
    public void Diferenca_FamiliaDiferente_LevaOArquivo()
    {
        // Sem o arquivo nao ha /FontFile2 para gravar: a familia e o caminho sao
        // um pedido so.
        var obj = MakeObject(family: "Arial");

        var pedido = TextStylePlanner.DeltaRequest(
            obj, family: "Times New Roman", filePath: @"C:\Windows\Fonts\times.ttf");

        Assert.Equal("Times New Roman", pedido.FontFamily);
        Assert.Equal(@"C:\Windows\Fonts\times.ttf", pedido.FontFilePath);
        Assert.Null(pedido.FillColor);
    }

    [Fact]
    public void Diferenca_CorNaoResolvida_ContaSempreComoMudanca()
    {
        // Armadilha nº 10 da S09: com pattern, o FillColor do modelo e so um
        // preenchimento de seguranca. Comparar contra ele diria "igual" e o
        // painel se recusaria a aplicar a cor que o usuario acabou de escolher.
        var obj = MakeObject(fillColor: ModelColor.Black, fillColorUnresolved: true);

        var pedido = TextStylePlanner.DeltaRequest(obj, fillColor: ModelColor.Black);

        Assert.Equal(ModelColor.Black, pedido.FillColor);
    }

    // ========================================= B. o estilo efetivo ----

    [Fact]
    public void Efetivo_UsaOCorrenteQuandoExiste()
    {
        var obj = MakeObject(fontSize: 12, fillColor: ModelColor.Black);
        obj.CurrentFontSize = 20;
        obj.CurrentFillColor = Blue;

        Assert.Equal(20, TextStylePlanner.EffectiveFontSize(obj));
        Assert.Equal(Blue, TextStylePlanner.EffectiveFillColor(obj));
    }

    [Fact]
    public void Efetivo_UsaOOriginalQuandoNaoHaCorrente()
    {
        var obj = MakeObject(fontSize: 12, fillColor: Blue);

        Assert.Equal(12, TextStylePlanner.EffectiveFontSize(obj));
        Assert.Equal(Blue, TextStylePlanner.EffectiveFillColor(obj));
    }

    [Fact]
    public void Efetivo_FamiliaDoUsuarioGanhaDoArquivo()
    {
        var obj = MakeObject(family: "ArialMT", subsetPrefix: "ABCDEE");
        obj.CurrentFontFamily = "Times New Roman";

        Assert.Equal("Times New Roman", TextStylePlanner.EffectiveFamily(obj));
    }

    [Fact]
    public void Efetivo_FamiliaTiraOPrefixoDeSubset()
    {
        var obj = MakeObject(family: "ArialMT", subsetPrefix: "ABCDEE");

        Assert.Equal("ABCDEE+ArialMT", obj.Font!.BaseFont);
        Assert.Equal("ArialMT", TextStylePlanner.EffectiveFamily(obj));
    }

    // ========================================= C. a previa ----

    [Fact]
    public void Previa_PedidoVazio_NaoConsultaOMotor()
    {
        // Guarda de vacuidade embutida: o motor lanca se for chamado. Se a previa
        // consultasse o motor num pedido vazio, este teste falharia com a
        // excecao — nao com uma assercao fraca.
        var obj = MakeObject(family: "Arial", fontSize: 12, fillColor: ModelColor.Black);

        var previa = TextStylePlanner.Preview(
            obj, family: "Arial", filePath: "arial.ttf", sizePt: 12,
            fillColor: ModelColor.Black, engine: new MotorProibido());

        Assert.True(previa.IsNoOp);
        Assert.False(previa.CanApply);
        Assert.False(previa.IsRefused);
        Assert.Null(previa.Message);
    }

    [Fact]
    public void Previa_Recusa_TrazOMotivoLegivel()
    {
        // Tr 3 e a camada de OCR: trocar a cor mexeria em algo que a pagina
        // inteira usa para outra coisa. O motor recusa e o motivo tem de chegar
        // ao painel como TEXTO, nao como excecao — a UI mostra enquanto o usuario
        // digita, e uma excecao derrubaria a janela.
        var obj = MakeObject(renderMode: TextRenderMode.Invisible);

        var previa = TextStylePlanner.Preview(
            obj, family: null, filePath: null, sizePt: null, fillColor: Red,
            engine: new TextEngine());

        Assert.False(previa.CanApply);
        Assert.True(previa.IsRefused);
        Assert.NotNull(previa.Reason);
        Assert.Contains("invisivel", previa.Reason!);
        Assert.Equal(previa.Reason, previa.Message);
    }

    [Fact]
    public void Previa_EscritaVertical_TrazOMotivoLegivel()
    {
        var obj = MakeObject(writingMode: WritingMode.Vertical);

        var previa = TextStylePlanner.Preview(
            obj, family: null, filePath: null, sizePt: null, fillColor: Red,
            engine: new TextEngine());

        Assert.True(previa.IsRefused);
        Assert.Contains("WinAnsiEncoding", previa.Reason!);
        Assert.Contains("Identity-V", previa.Reason!);
    }

    [Fact]
    public void Previa_Aceita_TrazODescritivoDoPedido()
    {
        var obj = MakeObject(family: "Arial", fontSize: 12, fillColor: ModelColor.Black);

        var previa = TextStylePlanner.Preview(
            obj, family: "Arial", filePath: "arial.ttf", sizePt: 12, fillColor: Red,
            engine: new TextEngine());

        Assert.True(previa.CanApply);
        Assert.False(previa.IsNoOp);
        Assert.False(previa.IsRefused);
        Assert.Equal(TextEditLevel.Native, previa.Level);
        Assert.Contains("cor", previa.Description);
    }

    [Fact]
    public void Previa_ComReflow_AvisaSemRecusar()
    {
        // Aviso e recusa sao estados diferentes: um impede, o outro so informa o
        // custo. O painel pinta um de vermelho e o outro de ambar.
        //
        // <b>Por que o texto precisa ter sido editado antes.</b> Na troca de
        // estilo o motor usa StyleAvailableWidth = max(avanco do texto ORIGINAL
        // no estilo novo, aresta) — e isso e o que faz "aumentei o corpo" NAO
        // forcar reflow (a caixa cresce junto, decisao da S11b). Um pedido que so
        // muda o corpo nunca reflowa. Ele reflowa quando o texto corrente ja e
        // maior que a caixa, que e o caso real de "editei o texto e depois
        // aumentei a fonte".
        //
        // Guarda de vacuidade: se nao houver reflow, a assercao de aviso falha em
        // vez de passar sem medir.
        var obj = MakeObject(text: "TOTAL", advancePt: 200, fontSize: 12);
        obj.CurrentText = "TOTAL GERAL DO EXERCICIO";

        var previa = TextStylePlanner.Preview(
            obj, family: null, filePath: null, sizePt: 20, fillColor: null,
            engine: new TextEngine());

        Assert.True(previa.CanApply, $"o motor recusou: {previa.Reason}");
        Assert.Equal(TextEditLevel.Reflow, previa.Level);
        Assert.True(previa.HasWarning, "sem reflow nao ha aviso: o teste nao mediria nada");
        Assert.Contains("reflow", previa.Warning!);
        Assert.False(previa.IsRefused);
        Assert.Equal(previa.Warning, previa.Message);
    }

    [Fact]
    public void Previa_NaoTocaNoModelo()
    {
        // A previa roda a cada mudanca de controle. Se ela escrevesse no modelo,
        // digitar no campo de corpo ja teria alterado o documento — e o Ctrl+Z
        // nao teria o que desfazer, porque nao houve comando.
        var obj = MakeObject(family: "Arial", fontSize: 12, fillColor: ModelColor.Black);

        TextStylePlanner.Preview(
            obj, family: "Times New Roman", filePath: "times.ttf", sizePt: 30, fillColor: Red,
            engine: new TextEngine());

        Assert.Null(obj.CurrentFontFamily);
        Assert.Null(obj.CurrentFontFilePath);
        Assert.Null(obj.CurrentFontSize);
        Assert.Null(obj.CurrentFillColor);
        Assert.False(obj.IsStyleModified);
        Assert.Equal("Total", obj.CurrentText);
    }

    [Fact]
    public void Descricao_UsaCulturaInvariante()
    {
        // pt-BR renderizaria "corpo 14,5 pt" e o journal guarda o mesmo pedido;
        // um teste que comparasse os dois acusaria diferenca de estilo onde so ha
        // cultura.
        var pedido = new TextStyleRequest(FontSizePt: 14.5, FillColor: Red);

        var descricao = TextStylePlanner.Describe(pedido);

        Assert.Contains("corpo 14.5 pt", descricao);
        Assert.DoesNotContain("14,5", descricao);
    }
}
