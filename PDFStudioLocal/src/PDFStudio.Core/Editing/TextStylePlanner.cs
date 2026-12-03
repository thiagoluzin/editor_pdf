using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing;

/// <summary>
/// Resposta do motor a um pedido de estilo — o que o painel mostra <b>antes</b>
/// de o usuario aplicar (S11c).
/// </summary>
/// <remarks>
/// <para>
/// <b>Existe para a UI nao ter regra de negocio.</b> A armadilha nº 8 da S09 e
/// exatamente uma segunda regra de editabilidade escrita na interface: quando a
/// UI decide sozinha o que pode e o que nao pode, a decisao deixa de ter teste,
/// porque o projeto de teste de unidade nao referencia WPF. Aqui a decisao
/// continua no motor e a UI so transporta o resultado.
/// </para>
/// <para>
/// <b>Recusa nao e excecao.</b> <see cref="ChangeTextStyleCommand"/> lanca no
/// construtor quando o motor recusa — correto para quem constroi comando, mas
/// inutil para uma previa que precisa mostrar o motivo enquanto o usuario digita
/// no campo. Por isso o painel consulta <see cref="TextStylePlanner"/>, que
/// devolve <see cref="CanApply"/> = <c>false</c> com o motivo em texto.
/// </para>
/// </remarks>
/// <param name="IsNoOp">
/// O pedido nao muda nada em relacao ao estilo <b>efetivo</b> do objeto. Nao e
/// recusa: e "o botao Aplicar nao tem o que fazer".
/// </param>
/// <param name="CanApply">O motor consegue aplicar.</param>
/// <param name="Warning">Aviso nao bloqueante do motor (fonte embutida, reflow, corpo reduzido).</param>
/// <param name="Reason">Motivo legivel da recusa, ou <c>null</c> quando aplica.</param>
/// <param name="Level">Nivel que o motor calculou, ou <c>null</c> quando nao consultou.</param>
/// <param name="Request">
/// O que <b>de fato</b> vai mudar — so os campos diferentes do estilo corrente.
/// Ver <see cref="TextStylePlanner.DeltaRequest"/>.
/// </param>
/// <param name="Description">Descricao curta do pedido, para o rotulo do botao/undo.</param>
/// <param name="ColorUnresolved">
/// A cor atual do objeto nao e expressavel em RGB (pattern). O painel mostra
/// "cor nao resolvida" e <b>qualquer</b> cor escolhida conta como mudanca.
/// </param>
public sealed record TextStylePreview(
    bool IsNoOp,
    bool CanApply,
    string? Warning,
    string? Reason,
    TextEditLevel? Level,
    TextStyleRequest Request,
    string Description,
    bool ColorUnresolved)
{
    /// <summary>Ha aviso nao bloqueante para mostrar.</summary>
    public bool HasWarning => !string.IsNullOrEmpty(Warning);

    /// <summary>O motor recusou (e nao e o caso de "nada a mudar").</summary>
    public bool IsRefused => !CanApply && !IsNoOp;

    /// <summary>O que o painel exibe como consequencia: motivo da recusa, ou aviso, ou nada.</summary>
    public string? Message => Reason ?? Warning;

    /// <summary>Estado inicial, antes de qualquer consulta.</summary>
    public static TextStylePreview Empty { get; } = new(
        IsNoOp: true,
        CanApply: false,
        Warning: null,
        Reason: null,
        Level: null,
        Request: new TextStyleRequest(),
        Description: "Estilo",
        ColorUnresolved: false);
}

/// <summary>
/// Decide o que um pedido de estilo <b>muda</b> e se o motor o aceita (S11c).
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que a diferenca e calculada aqui, e nao na UI.</b> O painel tem tres
/// controles (familia, corpo, cor) e o usuario mexe em um. Se a UI montasse o
/// pedido com os <b>tres</b> campos sempre preenchidos, trocar a cor de um texto
/// tambem trocaria a fonte — porque <c>FontFamily</c> preenchido e, para o
/// motor, um pedido explicito de reescrita com outra fonte. O estrago e caro: a
/// S14 mediu <b>570 KB</b> de fonte embutida por troca, e a cor mudaria junto com
/// a metrica da fonte.
/// </para>
/// <para>
/// Entao o pedido e um <b>delta</b>: so os campos que diferem do estilo
/// <i>efetivo</i> do objeto entram. Se nada difere, o pedido sai vazio — e pedido
/// vazio e "nada a mudar", nao um comando que empilha uma entrada de undo sem
/// efeito.
/// </para>
/// <para>
/// <b>Efetivo, nao cru.</b> O estilo corrente do modelo e anulavel
/// (<c>CurrentFontSize</c> = <c>null</c> significa "igual ao original"), entao a
/// comparacao e sempre contra o valor resolvido: <c>CurrentFontSize ?? FontSize</c>,
/// <c>CurrentFillColor ?? FillColor</c>, <c>CurrentFontFamily ?? familia do /Font</c>.
/// Comparar contra o campo cru faria um objeto intocado parecer diferente de si
/// mesmo e o painel ofereceria "aplicar" para nao mudar nada.
/// </para>
/// </remarks>
public static class TextStylePlanner
{
    /// <summary>
    /// Diferenca de corpo abaixo da qual duas medidas sao o mesmo corpo, em pontos.
    /// </summary>
    /// <remarks>
    /// O campo da UI carrega um <c>double</c> e o modelo guarda um <c>double</c>
    /// vindo da matriz do PDF (<c>19,994999…</c>). Sem tolerancia, abrir o painel
    /// num texto de 19,995 pt e nao mexer em nada ja marcaria "mudou o corpo".
    /// 0,01 pt e 1/2700 de uma polegada — abaixo de qualquer diferenca visivel.
    /// </remarks>
    public const double SizeTolerancePt = 0.01;

    /// <summary>
    /// Familia efetiva do objeto: a escolhida pelo usuario, ou a do arquivo.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>O prefixo de subset sai, e o <c>+</c> tambem.</b> O <c>/BaseFont</c> de
    /// um subset e <c>ABCDEE+ArialMT</c>; o nome que o usuario ve na lista de
    /// fontes e <c>ArialMT</c>. <see cref="FontInfo.SubsetPrefix"/> guarda so
    /// <c>ABCDEE</c> (contrato conferido em arquivo real por
    /// <c>FontEmbeddingStateTests</c> e <c>PdfAnalyzerTrapTests</c>), entao cortar
    /// o prefixo e parar ali devolveria <c>+ArialMT</c> — com o separador colado
    /// no nome. O estrago nao e cosmetico: o painel encheria o campo com
    /// <c>+ArialMT</c>, compararia com o <c>ArialMT</c> da lista, concluiria
    /// "mudou a fonte" e o motor <b>recusaria a troca de cor</b> por falta de
    /// arquivo. Medido no <c>hard-09</c> antes da correcao.
    /// </para>
    /// </remarks>
    public static string? EffectiveFamily(TextObject target)
    {
        ArgumentNullException.ThrowIfNull(target);

        if (!string.IsNullOrEmpty(target.CurrentFontFamily))
        {
            return target.CurrentFontFamily;
        }

        var font = target.Font;
        if (font is null)
        {
            return null;
        }

        var baseFont = font.BaseFont;
        var prefix = font.SubsetPrefix;
        if (string.IsNullOrEmpty(prefix) || !baseFont.StartsWith(prefix, StringComparison.Ordinal))
        {
            return baseFont;
        }

        var inicio = prefix.Length;
        if (inicio < baseFont.Length && baseFont[inicio] == '+')
        {
            inicio++;
        }

        return baseFont[inicio..];
    }

    /// <summary>Corpo efetivo, em pontos.</summary>
    public static double EffectiveFontSize(TextObject target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target.CurrentFontSize ?? target.FontSize;
    }

    /// <summary>
    /// Cor efetiva.
    /// </summary>
    /// <remarks>
    /// Quando <see cref="TextObject.FillColorUnresolved"/> e verdadeiro o
    /// <c>FillColor</c> do modelo carrega so um preenchimento de seguranca para a
    /// UI nao ficar sem nada (armadilha nº 10 da S09) — <b>nao</b> e a cor do
    /// texto. Devolver esse valor como se fosse a cor faria o painel dizer
    /// "preto" para um texto em pattern.
    /// </remarks>
    public static ModelColor EffectiveFillColor(TextObject target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target.CurrentFillColor ?? target.FillColor;
    }

    /// <summary>
    /// Monta o pedido com <b>so</b> os campos que diferem do estilo corrente.
    /// </summary>
    /// <param name="target">Objeto de texto.</param>
    /// <param name="family">Familia escolhida no painel, ou <c>null</c> para nao mexer.</param>
    /// <param name="filePath">Arquivo da fonte escolhida (vai junto com a familia).</param>
    /// <param name="sizePt">Corpo em pontos, ou <c>null</c> para nao mexer.</param>
    /// <param name="fillColor">Cor escolhida, ou <c>null</c> para nao mexer.</param>
    /// <returns>Pedido possivelmente vazio (ver <see cref="TextStyleRequest.IsEmpty"/>).</returns>
    public static TextStyleRequest DeltaRequest(
        TextObject target,
        string? family = null,
        string? filePath = null,
        double? sizePt = null,
        ModelColor? fillColor = null)
    {
        ArgumentNullException.ThrowIfNull(target);

        var pedidoFamilia = FamilyChanged(target, family) ? family : null;
        var pedidoArquivo = pedidoFamilia is null ? null : filePath;
        var pedidoCorpo = SizeChanged(target, sizePt) ? sizePt : null;
        var pedidoCor = ColorChanged(target, fillColor) ? fillColor : null;

        return new TextStyleRequest(pedidoFamilia, pedidoArquivo, pedidoCorpo, pedidoCor);
    }

    /// <summary>Verdadeiro quando a familia pedida difere da efetiva.</summary>
    public static bool FamilyChanged(TextObject target, string? family)
    {
        if (string.IsNullOrEmpty(family))
        {
            return false;
        }

        var atual = EffectiveFamily(target);
        return !string.Equals(atual, family, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Verdadeiro quando o corpo pedido difere do efetivo (com tolerancia).</summary>
    public static bool SizeChanged(TextObject target, double? sizePt)
    {
        if (sizePt is not { } pedido || pedido <= 0)
        {
            return false;
        }

        return Math.Abs(pedido - EffectiveFontSize(target)) > SizeTolerancePt;
    }

    /// <summary>
    /// Verdadeiro quando a cor pedida difere da efetiva.
    /// </summary>
    /// <remarks>
    /// <b>Cor nao resolvida conta sempre como mudanca.</b> Se o texto esta
    /// pintado com pattern, o modelo nao sabe a cor; comparar contra o
    /// preenchimento de seguranca diria "igual" e o painel se recusaria a aplicar
    /// a cor que o usuario acabou de escolher.
    /// </remarks>
    public static bool ColorChanged(TextObject target, ModelColor? fillColor)
    {
        if (fillColor is not { } pedido)
        {
            return false;
        }

        if (target.FillColorUnresolved && !target.CurrentFillColor.HasValue)
        {
            return true;
        }

        return pedido != EffectiveFillColor(target);
    }

    /// <summary>
    /// Consulta o motor e devolve o que mostrar no painel. <b>Nao toca no modelo.</b>
    /// </summary>
    /// <remarks>
    /// <para>
    /// Usa a <b>mesma</b> chamada que <see cref="ChangeTextStyleCommand"/> usa no
    /// construtor (<c>engine.EditWithStyle</c> com o <c>CurrentText</c> atual), e
    /// pelo mesmo motivo: a previa tem de prever exatamente o que vai acontecer.
    /// Prever com uma formula propria — "cabe se o corpo novo for menor" — seria a
    /// segunda regra de negocio que a S09 proibiu, e ela divergiria do motor no
    /// primeiro caso de reflow.
    /// </para>
    /// <para>
    /// Pedido vazio <b>nao</b> consulta o motor: devolve <see cref="TextStylePreview.IsNoOp"/>.
    /// </para>
    /// </remarks>
    /// <param name="target">Objeto de texto.</param>
    /// <param name="request">Pedido ja reduzido a diferenca (ver <see cref="DeltaRequest"/>).</param>
    /// <param name="engine">Motor que decide.</param>
    /// <param name="obstacles">Caixas dos vizinhos, para o motor recusar invasao.</param>
    public static TextStylePreview Preview(
        TextObject target,
        TextStyleRequest request,
        ITextEngine engine,
        IReadOnlyList<ModelBounds>? obstacles = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(engine);

        var corNaoResolvida = target.FillColorUnresolved && !target.CurrentFillColor.HasValue;

        if (request.IsEmpty)
        {
            return new TextStylePreview(
                IsNoOp: true,
                CanApply: false,
                Warning: null,
                Reason: null,
                Level: null,
                Request: request,
                Description: "Estilo (sem alteracao)",
                ColorUnresolved: corNaoResolvida);
        }

        var plan = engine.EditWithStyle(target, target.CurrentText, request, obstacles);
        var descricao = Describe(request);

        return plan.CanApply
            ? new TextStylePreview(
                IsNoOp: false,
                CanApply: true,
                Warning: plan.Warning,
                Reason: null,
                Level: plan.Level,
                Request: request,
                Description: descricao,
                ColorUnresolved: corNaoResolvida)
            : new TextStylePreview(
                IsNoOp: false,
                CanApply: false,
                Warning: null,
                Reason: plan.Warning ?? "O motor recusou a troca de estilo sem informar o motivo.",
                Level: plan.Level,
                Request: request,
                Description: descricao,
                ColorUnresolved: corNaoResolvida);
    }

    /// <summary>
    /// Conveniencia: monta a diferenca a partir do estado do painel e consulta o motor.
    /// </summary>
    public static TextStylePreview Preview(
        TextObject target,
        string? family,
        string? filePath,
        double? sizePt,
        ModelColor? fillColor,
        ITextEngine engine,
        IReadOnlyList<ModelBounds>? obstacles = null) =>
        Preview(target, DeltaRequest(target, family, filePath, sizePt, fillColor), engine, obstacles);

    /// <summary>
    /// Descricao curta do pedido, em pt-BR, para o rotulo do undo.
    /// </summary>
    /// <remarks>
    /// <b>Numeros em cultura invariante.</b> O undo da S11b ja formata assim; se
    /// aqui saisse com a virgula do pt-BR, a mesma acao apareceria como
    /// "corpo 14,5 pt" na UI e "corpo 14.5 pt" no journal, e um teste que
    /// comparasse os dois acusaria diferenca de estilo onde so ha cultura.
    /// </remarks>
    public static string Describe(TextStyleRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var partes = new List<string>(3);
        if (!string.IsNullOrEmpty(request.FontFamily))
        {
            partes.Add(string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"fonte {request.FontFamily}"));
        }

        if (request.FontSizePt is { } size)
        {
            partes.Add(string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"corpo {size:0.##} pt"));
        }

        if (request.FillColor is { } color)
        {
            partes.Add(string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"cor {color}"));
        }

        return partes.Count == 0 ? "Estilo" : "Estilo: " + string.Join(", ", partes);
    }
}
