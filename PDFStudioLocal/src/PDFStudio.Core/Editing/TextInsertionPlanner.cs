using System.Globalization;
using System.Text.Json.Serialization;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing;

/// <summary>
/// O que o usuario quer escrever num bloco novo, antes de o motor opinar.
/// </summary>
/// <remarks>
/// <b>Espelha o <see cref="TextStyleRequest"/> da S11c, com uma diferenca que
/// importa:</b> ali o pedido era um <i>delta</i> sobre um objeto que ja existia
/// (campo nulo = "igual ao original"); aqui <b>nao ha objeto de origem</b>, e
/// por isso todo campo e obrigatorio. Um nulo aqui nao significa "manter", e
/// significa "o usuario ainda nao escolheu" — e quem responde a isso e o motor,
/// com o motivo legivel dele.
/// </remarks>
/// <param name="Text">Texto digitado, com <c>\n</c> separando paragrafos.</param>
/// <param name="Family">Familia a embutir. Sem arquivo instalado o motor recusa.</param>
/// <param name="FontSizePt">Corpo em <b>pontos</b>.</param>
/// <param name="FillColor">Cor de preenchimento.</param>
/// <param name="Alignment">Alinhamento dentro da caixa.</param>
/// <param name="LineSpacingPt">Entrelinha em pontos; zero usa 1,2 em.</param>
public sealed record TextInsertionDraft(
    string? Text,
    string? Family,
    [property: JsonNumberHandling(JsonNumberHandling.AllowNamedFloatingPointLiterals)]
    double FontSizePt,
    ModelColor FillColor,
    TextAlignment Alignment = TextAlignment.Left,
    [property: JsonNumberHandling(JsonNumberHandling.AllowNamedFloatingPointLiterals)]
    double LineSpacingPt = 0)
{
    /// <summary>
    /// Nada digitado ainda.
    /// </summary>
    /// <remarks>
    /// <b>"Nada a inserir" nao e recusa.</b> Sao estados diferentes e o usuario
    /// precisa distinguir: recusa tem motivo e o painel pinta de vermelho;
    /// "nada a inserir" e so um botao desabilitado, porque o usuario ainda nao
    /// escreveu nada. E a mesma distincao que o <see cref="TextStylePreview"/>
    /// faz entre <c>IsNoOp</c> e <c>IsRefused</c>.
    /// </remarks>
    public bool IsEmpty => string.IsNullOrWhiteSpace(Text);
}

/// <summary>
/// Resposta do planejador sobre um bloco novo: aplicavel, recusado ou vazio.
/// </summary>
/// <param name="CanApply">O motor aceita e ha o que inserir.</param>
/// <param name="IsNoOp">Nada digitado: nao ha pedido, entao nao ha recusa.</param>
/// <param name="Reason">Motivo legivel da recusa; nulo quando aplicavel.</param>
/// <param name="Warning">Aviso nao bloqueante do motor (fonte embutida, justificacao que recuou).</param>
/// <param name="Description">Descricao curta do pedido, para o painel mostrar.</param>
/// <param name="LineCount">Linhas que o <see cref="InsertionLayout"/> produziu.</param>
/// <param name="LineStepPt">Distancia entre baselines, em pontos.</param>
/// <param name="JustificationFellBack">O usuario pediu justificado e alguma linha saiu a esquerda.</param>
/// <param name="Block">Bloco que seria inserido. Serve para a previa; o Aplicar monta outro.</param>
public sealed record TextInsertionPreview(
    bool CanApply,
    bool IsNoOp,
    string? Reason,
    string? Warning,
    string Description,
    int LineCount,
    double LineStepPt,
    bool JustificationFellBack,
    TextObject? Block)
{
    /// <summary>Estado inicial: nenhum bloco em construcao.</summary>
    public static TextInsertionPreview Empty { get; } =
        new(false, true, null, null, string.Empty, 0, 0, false, null);

    /// <summary>O motor recusou o bloco pedido.</summary>
    public bool IsRefused => !CanApply && !IsNoOp;

    /// <summary>O motor aceita, mas com ressalva.</summary>
    public bool HasWarning => !string.IsNullOrEmpty(Warning);

    /// <summary>Texto a mostrar na caixa de aviso ou de recusa.</summary>
    public string? Message => Reason ?? Warning;
}

/// <summary>
/// Decide o que a interface faz com o bloco de texto <b>novo</b> que o usuario
/// desenhou e digitou (S11d).
/// </summary>
/// <remarks>
/// <para>
/// <b>Aqui nao ha WPF, e isso e proposital.</b> O projeto de teste de unidade
/// nao referencia <c>PDFStudio.UI</c>, entao qualquer decisao escrita la nasce
/// sem teste — e a armadilha nº 8 da S09 nasceu exatamente assim. Este arquivo e
/// a unica autoridade sobre: qual e o retangulo de verdade (arrasto invertido),
/// se a caixa serve, qual o id do bloco novo, e o que o motor respondeu.
/// </para>
/// <para>
/// <b>Ele nao decide se o bloco e gravavel.</b> Quem decide e
/// <see cref="ITextEngine.PlanInsertion"/>, com o motivo legivel dele: familia
/// sem arquivo, licenca que proibe embutir, glifo ausente, palavra que nao cabe
/// na caixa. A tentacao de reimplementar "essa fonte nao pode" aqui e o defeito
/// que a S09 fechou, com outro nome.
/// </para>
/// <para>
/// <b>A linha de base nao e calculada aqui.</b> Ela sai do topo da caixa, e
/// quem sabe disso e <see cref="EditPlanBuilder.InsertionRequestOf"/>. Dois
/// numeros para a mesma coisa divergem.
/// </para>
/// </remarks>
public static class TextInsertionPlanner
{
    /// <summary>
    /// Largura minima da caixa, em pontos.
    /// </summary>
    /// <remarks>
    /// <b>O limite separa "arrasto" de "clique".</b> Sem ele, um clique solto no
    /// modo de insercao criaria um bloco de largura zero, o
    /// <see cref="InsertionLayout"/> recusaria por "caixa sem largura" e o
    /// usuario leria um motivo que nao descreve o que ele fez. 24 pt e cerca de
    /// tres caracteres num corpo de 8 pt: pequeno para quem arrasta de verdade,
    /// grande demais para um clique.
    /// </remarks>
    public const double MinimumBoxWidthPt = 24;

    /// <summary>Altura minima da caixa, em pontos (mesmo motivo da largura).</summary>
    public const double MinimumBoxHeightPt = 8;

    /// <summary>
    /// Corpo inicial de um bloco novo, em pontos.
    /// </summary>
    /// <remarks>
    /// <b>12 pt e o padrao de editor de texto, e nao uma medida do PDF.</b> O
    /// campo nasce preenchido para o usuario poder so digitar e aplicar; se
    /// nascesse em zero, o primeiro "Aplicar" seria uma recusa por corpo zero.
    /// </remarks>
    public const double DefaultFontSizePt = 12;

    /// <summary>
    /// Normaliza dois cantos arrastados em um retangulo com area positiva.
    /// </summary>
    /// <remarks>
    /// <b>O arrasto invertido e o caso comum, nao a excecao.</b> Arrastar da
    /// direita para a esquerda ou de baixo para cima e natural quando o usuario
    /// quer encaixar a caixa contra algo. Sem ordenar os cantos, a largura sai
    /// negativa e o motor recusa por um motivo que nao descreve o que aconteceu.
    /// A ordenacao e do modelo (<see cref="ModelBounds.FromEdges"/>), para nao
    /// existir uma segunda versao dela na interface.
    /// </remarks>
    public static ModelBounds NormalizeBox(double x0, double y0, double x1, double y1) =>
        ModelBounds.FromEdges(x0, y0, x1, y1);

    /// <summary>
    /// Converte os dois cantos de um arrasto — em <b>pixels de dispositivo</b> —
    /// na caixa da pagina, em <b>pontos</b>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Este e o unico ponto de conversao do gesto.</b> Quem le o mouse tem
    /// pixels de dispositivo; quem grava o bloco precisa de pontos da pagina.
    /// Fazer essa conta na interface — <c>zoom x dpi</c>, <c>altura - y</c> — e
    /// a armadilha nº 1 da S09, e o defeito nao aparece em pagina sem rotacao,
    /// onde metade das contas erradas da o resultado certo por acaso.
    /// </para>
    /// <para>
    /// <b>A ordem de converter e ordenar nao importa, e isso e uma propriedade,
    /// nao um descuido.</b> Cada componente de <see cref="PageGeometry.ToPoints"/>
    /// e uma funcao afim <i>monotona de uma unica</i> coordenada de dispositivo,
    /// nas quatro rotacoes. Entao o minimo e o maximo comutam com a conversao e
    /// <c>FromEdges(converte(p0), converte(p1))</c> e igual a
    /// <c>converte(FromEdges(p0, p1))</c>. Quem "consertar" esta ordem achando
    /// que ela causa um defeito nao vai mudar resultado nenhum — o que a
    /// conversao entrega aqui e a <b>rotacao</b> e o <b>espelho do Y</b>, e esses
    /// nao vem de ordenar os cantos.
    /// </para>
    /// <para>
    /// <b>A geometria tem de ser a do modelo</b> — a mesma que
    /// <c>TextObjectHitTester.DisplayGeometry</c> monta para desenhar o texto:
    /// rotacao <b>zero</b> sobre o tamanho exibido da pagina
    /// (<see cref="PageModel.WidthPt"/>). Usar a geometria do <c>/MediaBox</c>
    /// com a rotacao declarada poria a caixa num espaco diferente do texto que a
    /// pagina ja tem, e o bloco novo nasceria deslocado. Em pagina sem rotacao
    /// os dois espacos coincidem, entao o defeito so apareceria em arquivo
    /// girado — e por isso o teste com <c>/Rotate 90</c> existe.
    /// </para>
    /// </remarks>
    /// <param name="geometry">Geometria da pagina (a mesma que desenha o texto).</param>
    /// <param name="x0Px">X do primeiro canto, em pixels de dispositivo.</param>
    /// <param name="y0Px">Y do primeiro canto, em pixels de dispositivo.</param>
    /// <param name="x1Px">X do segundo canto, em pixels de dispositivo.</param>
    /// <param name="y1Px">Y do segundo canto, em pixels de dispositivo.</param>
    public static ModelBounds BoxFromDrag(
        PageGeometry geometry, double x0Px, double y0Px, double x1Px, double y1Px)
    {
        var a = geometry.ToPoints(x0Px, y0Px);
        var b = geometry.ToPoints(x1Px, y1Px);
        return ModelBounds.FromEdges(a.X, a.Y, b.X, b.Y);
    }

    /// <summary>
    /// Alinhamentos que um bloco <b>novo</b> pode pedir.
    /// </summary>
    /// <remarks>
    /// <b><see cref="TextAlignment.Unknown"/> fica de fora.</b> Ele existe para
    /// descrever um texto <i>lido</i> cujo alinhamento nao foi determinado; num
    /// bloco que o usuario esta criando nao ha o que desconhecer, e oferecer a
    /// opcao faria o pedido chegar ao <see cref="InsertionLayout"/> sem
    /// significado.
    /// </remarks>
    public static IReadOnlyList<TextAlignment> Alignments { get; } =
    [
        TextAlignment.Left,
        TextAlignment.Center,
        TextAlignment.Right,
        TextAlignment.Justified,
    ];

    /// <summary>Rotulo do alinhamento, para o controle do painel.</summary>
    public static string AlignmentLabel(TextAlignment alignment) => alignment switch
    {
        TextAlignment.Left => "Esquerda",
        TextAlignment.Center => "Centro",
        TextAlignment.Right => "Direita",
        TextAlignment.Justified => "Justificado",
        _ => "Esquerda",
    };

    /// <summary>
    /// Custo medido, em bytes, de embutir uma familia nova (S14).
    /// </summary>
    /// <remarks>
    /// <b>E medida, nao estimativa.</b> A politica da S14 e embutir a fonte
    /// <i>inteira</i> (nao ha subsetter em runtime, e o <c>fsType</c> pode
    /// proibir subsetting), e a Arial custou exatamente isto. O numero existe
    /// como constante para o aviso ao usuario nao poder suaviza-lo sem que um
    /// teste reclame.
    /// </remarks>
    public const int FullFontBytesMeasured = 570_448;

    /// <summary>
    /// O que o usuario <b>precisa</b> saber antes de aplicar, sempre.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Duas coisas, e as duas sao sobre <i>o que ele nao vai ver</i>:
    /// </para>
    /// <list type="number">
    ///   <item><description>
    ///     a fonte vai <b>inteira</b> para o arquivo — medido em
    ///     <see cref="FullFontBytesMeasured"/>. Sem dizer isso, inserir tres
    ///     blocos com tres familias custa ~1,7 MB e o usuario so descobre pelo
    ///     tamanho do arquivo;
    ///   </description></item>
    ///   <item><description>
    ///     o bitmap da pagina continua o do arquivo ate Salvar. A S11c mediu o
    ///     custo de nao dizer isso: o usuario conclui que a edicao nao aconteceu.
    ///   </description></item>
    /// </list>
    /// <para>
    /// <b>E aviso, nao recusa.</b> Nenhuma das duas impede a gravacao — por
    /// isso vive fora do <see cref="TextInsertionPreview"/>: ele descreve a
    /// resposta do motor, e isto vale mesmo quando o motor aceita.
    /// </para>
    /// <para>
    /// <b>Tem de ser um unico literal interpolado.</b> O overload
    /// <c>string.Create(IFormatProvider, ...)</c> so existe para o handler de
    /// interpolacao; concatenar com <c>+</c> produz um <c>string</c> ja pronto e
    /// o compilador recusa (CS1620). E o mesmo tropeco do
    /// <c>FormattableString.Invariant</c> com string pronta.
    /// </para>
    /// </remarks>
    public static string Notice { get; } = string.Create(
        CultureInfo.InvariantCulture,
        $"A fonte escolhida vai inteira para o arquivo ({FullFontBytesMeasured:N0} bytes por familia nova, medido na S14). O desenho da pagina so muda depois de Salvar.");

    /// <summary>
    /// O que ha de errado com a caixa, ou <c>null</c> quando ela serve.
    /// </summary>
    public static string? BoxProblem(ModelBounds box)
    {
        if (box.Width < MinimumBoxWidthPt)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"A caixa tem {box.Width:0.#} pt de largura: arraste pelo menos {MinimumBoxWidthPt:0} pt.");
        }

        if (box.Height < MinimumBoxHeightPt)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"A caixa tem {box.Height:0.#} pt de altura: arraste pelo menos {MinimumBoxHeightPt:0} pt.");
        }

        return null;
    }

    /// <summary>
    /// Proximo numero de sequencia da pagina — <c>maior existente + 1</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Isto e decisao, nao formatacao.</b> O id do bloco novo
    /// (<c>p0/new1</c>) e a identidade dele no overlay, na selecao e no journal.
    /// Ate a S11d nenhum chamador de <see cref="InsertTextCommand.NewBlock"/>
    /// calculava a sequencia: os testes passavam <c>1</c> na mao. Duas insercoes
    /// na mesma pagina com <c>sequence: 1</c> produzem <b>dois objetos com o
    /// mesmo id</b>, e a partir dali selecionar um seleciona os dois e o journal
    /// fica ambiguo.
    /// </para>
    /// <para>
    /// <b>Varre as duas listas.</b> Os blocos novos vivem em
    /// <see cref="PageModel.InsertedTextObjects"/>, mas o id tambem tem de ser
    /// unico contra o texto analisado — uma pagina cujo texto viesse com id
    /// <c>p0/new3</c> (arquivo estranho, ou um golden futuro) nao pode colidir
    /// com uma insercao nova.
    /// </para>
    /// </remarks>
    public static int NextSequence(PageModel page)
    {
        ArgumentNullException.ThrowIfNull(page);

        var maior = 0;

        foreach (var id in IdsDaPagina(page))
        {
            var n = SequenceOf(id, page.PageIndex);
            if (n > maior)
            {
                maior = n;
            }
        }

        return maior + 1;
    }

    /// <summary>Id que o proximo bloco novo vai receber.</summary>
    public static string NextId(PageModel page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return $"p{page.PageIndex}/new{NextSequence(page)}";
    }

    /// <summary>
    /// Familia inicial para o bloco novo, ou <c>null</c> quando nenhuma serve.
    /// </summary>
    /// <remarks>
    /// <b>Prefere uma familia embutivel e Regular.</b> A fonte vai <b>inteira</b>
    /// para o arquivo (570.448 bytes medidos na S14), e uma familia sem arquivo
    /// localizavel so produz recusa. Escolher "a primeira da lista" faria o
    /// primeiro "Aplicar" do usuario ser uma recusa por um motivo que ele nao
    /// escolheu. Negrito/italico ficam por ultimo pelo mesmo motivo que a S14
    /// registrou: trocar a variante muda o desenho inteiro.
    /// </remarks>
    public static string? DefaultFamily(IReadOnlyList<FontChoice> choices)
    {
        ArgumentNullException.ThrowIfNull(choices);

        foreach (var escolha in choices)
        {
            if (escolha.CanEmbed && !escolha.IsBold && !escolha.IsItalic)
            {
                return escolha.Family;
            }
        }

        foreach (var escolha in choices)
        {
            if (escolha.CanEmbed)
            {
                return escolha.Family;
            }
        }

        return null;
    }

    /// <summary>
    /// Monta o <see cref="TextObject"/> do bloco novo, com o id livre da pagina.
    /// </summary>
    /// <remarks>
    /// <b>Nao valida nada.</b> Quem valida e
    /// <see cref="InsertTextCommand"/> no construtor, e a previa chama o motor
    /// antes. Este metodo existe para os dois usarem a <b>mesma</b> construcao —
    /// duas versoes do bloco divergiriam, e a previa mostraria algo diferente do
    /// que o Aplicar grava.
    /// </remarks>
    public static TextObject BuildBlock(PageModel page, ModelBounds box, TextInsertionDraft draft)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(draft);

        return InsertTextCommand.NewBlock(
            page.PageIndex,
            box,
            draft.Text ?? string.Empty,
            draft.Family ?? string.Empty,
            draft.FontSizePt,
            draft.FillColor,
            draft.Alignment,
            draft.LineSpacingPt,
            NextSequence(page));
    }

    /// <summary>
    /// Consulta o motor e devolve o que o painel deve mostrar.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Nao toca no modelo.</b> O bloco montado aqui e descartado: nada entra
    /// em <see cref="PageModel.InsertedTextObjects"/> antes do Aplicar. E por
    /// isso que a previa pode rodar a cada mudanca de campo.
    /// </para>
    /// <para>
    /// <b>A ordem das checagens e a ordem da conversa com o usuario.</b> A caixa
    /// vem <b>primeiro</b>, mesmo sem nada digitado: ela descreve o <i>gesto</i>,
    /// e um clique solto no modo de insercao tem de responder "arraste pelo menos
    /// 24 pt" — e nao "nada a inserir", que mandaria o usuario digitar um texto
    /// para so entao receber uma recusa que ja valia antes de digitar. Depois
    /// vem "nada digitado", que nao e erro; e o motor por ultimo, porque e ele
    /// quem sabe de fonte, licenca e glifo.
    /// </para>
    /// </remarks>
    public static TextInsertionPreview Preview(
        PageModel page,
        ModelBounds box,
        TextInsertionDraft draft,
        ITextEngine engine)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(engine);

        if (BoxProblem(box) is { } problema)
        {
            return Recusa(problema, draft, box);
        }

        if (draft.IsEmpty)
        {
            return TextInsertionPreview.Empty;
        }

        var block = BuildBlock(page, box, draft);
        var plan = engine.PlanInsertion(EditPlanBuilder.InsertionRequestOf(block));

        if (!plan.CanApply || plan.Insertion is not { } insercao)
        {
            return Recusa(
                plan.Warning ?? "O motor recusou o bloco novo sem informar o motivo.",
                draft,
                box);
        }

        return new TextInsertionPreview(
            CanApply: true,
            IsNoOp: false,
            Reason: null,
            Warning: plan.Warning,
            Description: Describe(draft, box, insercao.Lines.Count),
            LineCount: insercao.Lines.Count,
            LineStepPt: insercao.LineStepPt,
            JustificationFellBack: insercao.JustificationFellBack,
            Block: block);
    }

    /// <summary>
    /// Descricao curta do que vai ser inserido, para o painel.
    /// </summary>
    /// <remarks>
    /// <b>Mostra o texto e o corpo, nao um resumo do resumo.</b> O painel ja tem
    /// os campos; esta linha existe para o usuario conferir <i>o que</i> vai
    /// para o arquivo depois de ter mexido em varios controles — e para a
    /// captura de evidencia ter um texto legivel de conferir por pixel.
    /// </remarks>
    public static string Describe(TextInsertionDraft draft, ModelBounds box, int lineCount)
    {
        ArgumentNullException.ThrowIfNull(draft);

        var texto = draft.Text ?? string.Empty;
        var mostrado = texto.Length <= 24 ? texto : string.Concat(texto.AsSpan(0, 24), "\u2026");
        mostrado = mostrado.Replace("\r", " ").Replace("\n", " ");

        var linhas = lineCount == 1 ? "1 linha" : $"{lineCount} linhas";

        return string.Create(
            CultureInfo.InvariantCulture,
            $"Inserir '{mostrado}' — {linhas}, {draft.Family} {draft.FontSizePt:0.##} pt em {box.Width:0.#}x{box.Height:0.#} pt, #{draft.FillColor.R:X2}{draft.FillColor.G:X2}{draft.FillColor.B:X2}");
    }

    private static TextInsertionPreview Recusa(string motivo, TextInsertionDraft draft, ModelBounds box) =>
        new(
            CanApply: false,
            IsNoOp: false,
            Reason: motivo,
            Warning: null,
            Description: Describe(draft, box, 0),
            LineCount: 0,
            LineStepPt: 0,
            JustificationFellBack: false,
            Block: null);

    private static IEnumerable<string?> IdsDaPagina(PageModel page)
    {
        foreach (var texto in page.TextObjects)
        {
            yield return texto.Id;
        }

        foreach (var inserido in page.InsertedTextObjects)
        {
            yield return inserido.Id;
        }
    }

    /// <summary>
    /// Numero de sequencia de um id <c>p{page}/new{n}</c>, ou zero.
    /// </summary>
    /// <remarks>
    /// <b>Formato estrito, cultura invariante.</b> Aceitar qualquer sufixo
    /// numerico faria <c>p0/t12</c> (texto analisado) contar como sequencia 12 e
    /// pular numeros sem motivo; e usar a cultura da maquina faria
    /// <c>new1.000</c> virar 1000 numa maquina e recusar noutra.
    /// </remarks>
    private static int SequenceOf(string? id, int pageIndex)
    {
        if (string.IsNullOrEmpty(id))
        {
            return 0;
        }

        var prefixo = $"p{pageIndex}/new";
        if (!id.StartsWith(prefixo, StringComparison.Ordinal))
        {
            return 0;
        }

        var sufixo = id.AsSpan(prefixo.Length);
        return int.TryParse(sufixo, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0
            ? n
            : 0;
    }
}
