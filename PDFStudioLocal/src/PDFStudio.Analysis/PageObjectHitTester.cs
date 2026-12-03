using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;

namespace PDFStudio.Analysis;

/// <summary>
/// O objeto que esta sob um ponto, seja ele texto ou imagem.
/// </summary>
/// <remarks>
/// <b>No maximo um dos dois campos e preenchido.</b> Um unico campo "objeto"
/// seria mais curto, mas obrigaria quem consome a descobrir o tipo por
/// <c>is</c>/cast — e a S09 registrou que uma segunda nocao de "o que e este
/// objeto" na interface e o defeito que ela fechou.
/// </remarks>
public readonly record struct PageObjectHit(TextObject? Text, ImageObject? Image)
{
    /// <summary>Nada sob o ponto.</summary>
    public static PageObjectHit Empty => default;

    /// <summary>Verdadeiro quando o ponto caiu no vazio.</summary>
    public bool IsEmpty => Text is null && Image is null;

    /// <summary>Id do objeto acertado (<c>p0/t3</c>, <c>p0/i0</c>), ou <c>null</c>.</summary>
    public string? ObjectId => Text?.Id ?? Image?.Id;
}

/// <summary>
/// Decide <b>qual</b> objeto esta sob um ponto quando a pagina tem texto e
/// imagem, escolhendo pelo que esta <b>desenhado por cima</b>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que isto nao pode viver em nenhum dos dois hit-testers.</b>
/// <see cref="TextObjectHitTester"/> e <see cref="ImageObjectHitTester"/> olham
/// uma lista cada um. A pergunta "quem esta por cima" so tem resposta comparando
/// as duas, e o PDF responde por <b>ordem de desenho</b>: quem pinta depois fica
/// por cima.
/// </para>
/// <para>
/// <b>O caso que obriga a existir: <c>hard-15</c>.</b> Medido em 2026-09-15: a
/// imagem <c>p0/i0</c> tem o range <c>[23..31)</c> e os cinco blocos de texto
/// <c>p0/t1..t5</c> tem <c>[56..91)</c>, <c>[117..151)</c>, <c>[177..223)</c>,
/// <c>[249..286)</c> e <c>[312..344)</c>, todos na mesma stream <c>p0/c0</c> — e
/// <b>as cinco caixas de texto caem dentro da caixa da imagem</b>. A imagem e
/// desenhada primeiro e o texto por cima. Um seletor que olhasse so a imagem
/// pegaria a imagem nos cinco blocos de texto; um que olhasse so o texto nao
/// pegaria a imagem em lugar nenhum.
/// </para>
/// <para>
/// <b>A ordem sai de <c>Range.Start</c>, nao do indice da lista.</b>
/// <see cref="TextObject.OperatorRange"/> e <see cref="ImageObject.Range"/> sao
/// byte ranges no content stream <b>decodificado</b>, entao comparam-se
/// diretamente — <b>mas so quando as duas coisas vieram da mesma stream</b>.
/// Comparar offsets de streams diferentes seria comparar posicoes de arquivos
/// diferentes, e a decisao nesse caso esta declarada abaixo.
/// </para>
/// </remarks>
public static class PageObjectHitTester
{
    /// <summary>
    /// Objeto sob o ponto informado, em <b>pixels de dispositivo</b>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A regra, em tres passos.</b> (1) Pergunta o texto ao
    /// <see cref="TextObjectHitTester"/> e a imagem ao
    /// <see cref="ImageObjectHitTester"/>. (2) Se so um dos dois responde, e
    /// ele. (3) Se os dois respondem, vence o de <b>maior <c>Range.Start</c></b>
    /// — e isso so e decidivel quando os dois vieram da <b>mesma stream</b>.
    /// </para>
    /// <para>
    /// <b>Streams diferentes: vence o texto.</b> Um objeto dentro de um Form
    /// XObject e desenhado no ponto em que o XObject e <i>invocado</i>, e o
    /// offset do <c>Do</c> que o invoca nao esta no modelo — comparar os dois
    /// offsets seria comparar numeros sem relacao. A escolha e explicita e
    /// preserva o comportamento que existia antes desta sessao (a selecao da S09
    /// so olhava texto), de modo que acrescentar imagem <b>nao muda</b> o que ja
    /// funcionava em pagina com Form XObject. Nenhum arquivo do corpus tem
    /// imagem e Form XObject na mesma pagina; a lacuna esta em
    /// <c>PENDENCIAS.md</c>.
    /// </para>
    /// <para>
    /// <b>Sem range valido, vence o texto tambem.</b> Um objeto cuja posicao no
    /// stream nao se sabe nao pode ganhar de um cuja posicao se sabe — e o texto
    /// e o que a S09 ja sabia selecionar.
    /// </para>
    /// <para>
    /// <b>A excecao e o bloco novo de imagem (S14d).</b> Ele tambem nao tem
    /// range, mas ganha do texto: a gravacao o anexa ao <c>/Contents</c>, entao
    /// ele e pintado por ultimo. E a unica decisao aqui que nao sai de
    /// <see cref="TextObject.OperatorRange"/> — por isso esta escrita como
    /// excecao explicita, e nao escondida numa comparacao de offsets invalidos.
    /// </para>
    /// </remarks>
    public static PageObjectHit Pick(PageModel page, PageGeometry geometry, double xPx, double yPx,
        IReadOnlyDictionary<TextObject,ModelQuad[]>? written = null)
    {
        ArgumentNullException.ThrowIfNull(page);

        var texto = TextObjectHitTester.HitTest(page, geometry, xPx, yPx,written);
        var imagem = ImageObjectHitTester.HitTest(page, geometry, xPx, yPx);

        if (imagem is null)
        {
            return new PageObjectHit(texto, null);
        }

        if (texto is null)
        {
            return new PageObjectHit(null, imagem);
        }

        // Bloco novo (S14d): ele GANHA do texto, sem comparar offset.
        //
        // Nao ha offset para comparar: o bloco nao esta no arquivo, `Range` e
        // vazio e `SourceStreamId` tambem. E a regra geral ("sem range valido
        // vence o texto") daria a resposta errada aqui — o bloco novo e anexado
        // ao `/Contents` no Save, entao e pintado DEPOIS de tudo o que ja estava
        // na pagina, texto incluido. Deixa-lo perder para o texto faria o usuario
        // inserir uma imagem sobre um paragrafo e, ao clicar nela, selecionar o
        // paragrafo.
        if (imagem.IsInserted)
        {
            return new PageObjectHit(null, imagem);
        }

        return TextoEstaPorCima(texto, imagem)
            ? new PageObjectHit(texto, null)
            : new PageObjectHit(null, imagem);
    }

    /// <summary>
    /// O texto foi desenhado depois da imagem? <c>true</c> tambem quando nao ha
    /// como saber (streams diferentes ou range invalido) — ver os remarks de
    /// <see cref="Pick"/>.
    /// </summary>
    private static bool TextoEstaPorCima(TextObject texto, ImageObject imagem)
    {
        if (!texto.OperatorRange.IsValid || !imagem.Range.IsValid)
        {
            return true;
        }

        if (!string.Equals(texto.SourceStreamId, imagem.SourceStreamId, StringComparison.Ordinal))
        {
            return true;
        }

        return texto.OperatorRange.Start > imagem.Range.Start;
    }
}
