using PDFStudio.DocumentModel;

namespace PDFStudio.Compression;

/// <summary>
/// Formata tamanhos para o usuário.
/// </summary>
/// <remarks>
/// Fica no motor, e não na tela, por um motivo prático: o número aparece em três
/// lugares (o preview, o relatório medido e o log) e três formatações diferentes
/// do mesmo byte fariam o usuário duvidar dos três.
/// <para>
/// <b>Base 1024, como o Explorer do Windows.</b> Um arquivo que o Explorer
/// mostra como "45,0 MB" tem de aparecer como "45,0 MB" aqui; se este código
/// usasse base 1000, o mesmo arquivo viraria "47,2 MB" e a diferença seria
/// lida como um bug de compressão.
/// </para>
/// </remarks>
public static class CompressionSizes
{
    /// <summary>Um tamanho legível: <c>"45,0 MB"</c>, <c>"812,0 KB"</c>, <c>"900 B"</c>.</summary>
    public static string Formatar(long bytes) => bytes switch
    {
        < 1024L => $"{bytes} B",
        < 1024L * 1024 => $"{bytes / 1024.0:0.0} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.0} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.0} GB",
    };

    /// <summary>
    /// Uma porcentagem com sinal: <c>"−86 %"</c>.
    /// </summary>
    /// <remarks>
    /// O sinal de menos é o tipográfico (U+2212) e não o hífen: num texto onde
    /// o número é a informação principal, o hífen fica curto e some. Zero sai
    /// como "0 %" e não "−0 %".
    /// </remarks>
    public static string FormatarReducao(double fracao)
    {
        var pontos = Math.Round(fracao * 100, MidpointRounding.AwayFromZero);
        return pontos <= 0 ? "0 %" : $"\u2212{pontos:0} %";
    }
}

/// <summary>
/// O que o diálogo de compressão mostra para <b>um</b> perfil.
/// </summary>
/// <param name="Profile">O perfil.</param>
/// <param name="OriginalBytes">Tamanho do arquivo de origem.</param>
/// <param name="EstimatedBytes">
/// Estimativa do arquivo depois, ou nulo quando não há como estimar.
/// </param>
/// <param name="ImagesToResample">Quantas imagens o perfil vai reamostrar.</param>
/// <param name="Warnings">Os avisos do perfil, que a tela tem de mostrar.</param>
public sealed record ProfilePreview(
    CompressionProfile Profile,
    long OriginalBytes,
    long? EstimatedBytes,
    int ImagesToResample,
    IReadOnlyList<string> Warnings)
{
    /// <summary>Quanto se espera economizar, ou nulo quando não há estimativa.</summary>
    public long? SavedBytes => EstimatedBytes is { } depois ? OriginalBytes - depois : null;

    /// <summary>Fração economizada de 0 a 1, ou nula.</summary>
    public double? SavedFraction =>
        SavedBytes is { } salvo && OriginalBytes > 0
            ? salvo / (double)OriginalBytes
            : null;

    /// <summary>Se este perfil mexe em alguma imagem.</summary>
    public bool TemGanhoEmImagem => ImagesToResample > 0;

    /// <summary>
    /// A linha que o usuário lê: <c>"45,0 MB → 6,2 MB  (−86 %) · 4 imagens"</c>.
    /// </summary>
    public string ToDisplayText()
    {
        if (EstimatedBytes is not { } depois)
        {
            // Sem numero inventado. Um preview que chuta "45,0 MB" para um
            // arquivo que talvez caia para 20 MB e pior que nao mostrar nada:
            // o usuario decide com base nele.
            return $"{CompressionSizes.Formatar(OriginalBytes)} → ? " +
                "(não foi possível estimar sem gravar)";
        }

        if (!TemGanhoEmImagem)
        {
            // O perfil nao reamostra NADA: a estimativa empata com o original
            // porque o ganho dele vem da compactacao estrutural, que so se mede
            // ao gravar. Mostrar "45,0 MB → 45,0 MB" sem a explicacao faria o
            // usuario concluir que o perfil nao serve para nada.
            return $"{CompressionSizes.Formatar(OriginalBytes)} → " +
                $"{CompressionSizes.Formatar(depois)} · sem ganho em imagem: a " +
                "redução vem da compactação estrutural, que só se mede ao gravar";
        }

        var fracao = SavedFraction ?? 0.0;
        return $"{CompressionSizes.Formatar(OriginalBytes)} → " +
            $"{CompressionSizes.Formatar(depois)}  " +
            $"({CompressionSizes.FormatarReducao(fracao)}) · " +
            $"{ImagesToResample} imagem(ns) reamostrada(s)";
    }
}

/// <summary>
/// A estimativa de todos os perfis, para o usuário comparar antes de escolher.
/// </summary>
/// <param name="OriginalBytes">Tamanho do arquivo de origem.</param>
/// <param name="Profiles">Uma linha por perfil, na ordem crescente de agressividade.</param>
public sealed record CompressionPreview(
    long OriginalBytes,
    IReadOnlyList<ProfilePreview> Profiles)
{
    /// <summary>
    /// A ressalva que acompanha <b>todos</b> os números.
    /// </summary>
    /// <remarks>
    /// A estimativa sai da área dos pixels, não do codificador: ela não conta o
    /// ganho da compactação estrutural (object streams e remoção de objetos não
    /// usados) nem o custo real de cada codec. Por isso ela é um <b>teto</b>, e
    /// o número que vale é o que o <see cref="CompressionResult"/> mede depois
    /// de gravar. Esconder isso seria a mesma promessa vazia que a S24 inteira
    /// existe para não fazer.
    /// </remarks>
    public const string Ressalva =
        "A estimativa é um teto: ela não inclui o ganho da compactação " +
        "estrutural nem o custo real de cada codec. O número que vale é o " +
        "medido depois de gravar.";

    /// <summary>A linha de um perfil, ou nulo se ele não estiver na lista.</summary>
    public ProfilePreview? For(CompressionProfile profile) =>
        Profiles.FirstOrDefault(p => p.Profile == profile);

    /// <summary>A tabela como texto, para o relatório.</summary>
    public string ToDisplayText()
    {
        var linhas = new List<string>
        {
            $"Tamanho atual: {CompressionSizes.Formatar(OriginalBytes)}",
        };

        foreach (var perfil in Profiles)
        {
            linhas.Add($"{perfil.Profile}: {perfil.ToDisplayText()}");
        }

        linhas.Add(Ressalva);
        return string.Join(Environment.NewLine, linhas);
    }
}

/// <summary>
/// Monta a estimativa por perfil a partir do modelo das páginas.
/// </summary>
/// <remarks>
/// <b>Por que existe, se o <see cref="CompressionPlan"/> já estima.</b> O plano
/// estima os <i>streams de imagem</i>; o usuário pergunta pelo <i>arquivo</i>.
/// A diferença é o resto do documento (texto, fontes, estrutura), que não é
/// tocado e continua pesando. Num PDF de texto com uma foto, responder com a
/// estimativa dos streams diria "300 KB" para um arquivo de 45 MB.
/// <para>
/// A análise do PDF é feita <b>uma vez</b> e reaproveitada nos cinco perfis: o
/// que muda entre eles é só a decisão por imagem.
/// </para>
/// <para>
/// <b>Os tamanhos dos streams entram de fora</b> (<see cref="IImageStreamSizer"/>)
/// porque o analisador trabalha só sobre o modelo, e o modelo não guarda bytes
/// de stream. Sem eles, todos os cinco perfis saem sem estimativa — o que é
/// honesto, e inútil: é o motivo de <see cref="Build"/> pedir o mapa.
/// </para>
/// </remarks>
public static class CompressionPreviewer
{
    /// <summary>
    /// Estima os cinco perfis para um documento.
    /// </summary>
    /// <param name="pages">Modelo das páginas (de <c>PdfAnalyzer.Analyze</c>).</param>
    /// <param name="originalBytes">Tamanho do arquivo de origem.</param>
    /// <param name="streamBytes">
    /// Tamanho de cada stream de imagem, por id do modelo, de
    /// <see cref="IImageStreamSizer.Medir"/>. <b>Sem ele não há estimativa</b> —
    /// veja a nota da classe.
    /// </param>
    /// <param name="analyzer">Analisador; o padrão é o de produção.</param>
    public static CompressionPreview Build(
        IReadOnlyList<PageModel> pages,
        long originalBytes,
        IReadOnlyDictionary<string, long>? streamBytes = null,
        ICompressionAnalyzer? analyzer = null)
    {
        ArgumentNullException.ThrowIfNull(pages);

        var analisador = analyzer ?? new CompressionAnalyzer();
        var perfis = new List<ProfilePreview>();

        foreach (var perfil in Enum.GetValues<CompressionProfile>())
        {
            var plano = ComTamanhos(analisador.Analyze(pages, perfil), streamBytes);
            perfis.Add(new ProfilePreview(
                perfil,
                originalBytes,
                Estimar(originalBytes, plano),
                plano.ToResample.Count,
                plano.Warnings));
        }

        return new CompressionPreview(originalBytes, perfis);
    }

    /// <summary>
    /// Devolve o plano com o tamanho de cada stream preenchido.
    /// </summary>
    /// <remarks>
    /// <b>Não sobrescreve quem já sabe.</b> O analisador de produção nunca
    /// preenche <c>StreamBytes</c>, mas um analisador que saiba (ou uma versão
    /// futura que passe a medir por conta própria) tem o número <i>dele</i>
    /// respeitado: trocar uma medida direta por um mapa seria trocar o certo
    /// pelo aproximado.
    /// </remarks>
    private static CompressionPlan ComTamanhos(
        CompressionPlan plano,
        IReadOnlyDictionary<string, long>? tamanhos)
    {
        if (tamanhos is null || tamanhos.Count == 0)
        {
            return plano;
        }

        var decisoes = new List<ImageCompressionDecision>(plano.Decisions.Count);
        foreach (var decisao in plano.Decisions)
        {
            decisoes.Add(
                decisao.StreamBytes is null && tamanhos.TryGetValue(decisao.Id, out var bytes)
                    ? decisao with { StreamBytes = bytes }
                    : decisao);
        }

        return plano with { Decisions = decisoes };
    }

    /// <summary>
    /// O tamanho do arquivo depois: tira o que se conhece dos streams de imagem
    /// e devolve o que se espera deles.
    /// </summary>
    /// <remarks>
    /// <b>O que sobra é o resto do documento.</b> Texto, fontes e estrutura não
    /// são tocados pela compressão e continuam pesando; por isso a conta começa
    /// no tamanho do <i>arquivo</i> e mexe só na parte de imagem. Estimar pelo
    /// total dos streams responderia "300 KB" para um arquivo de 45 MB com uma
    /// foto.
    /// <para>
    /// <b>Mapa parcial dá estimativa conservadora, e de propósito.</b> Imagem
    /// sem tamanho conhecido continua contando como "resto do documento", então
    /// a economia sai <i>subestimada</i>. Errar para menos é o lado certo: o
    /// número que vale é o medido depois de gravar, e um preview otimista
    /// prometeria redução que não vem.
    /// </para>
    /// </remarks>
    private static long? Estimar(long originalBytes, CompressionPlan plano)
    {
        // Tamanho do arquivo desconhecido: qualquer numero aqui seria inventado.
        if (originalBytes <= 0)
        {
            return null;
        }

        if (plano.EstimatedBytesAfter is not { } depois)
        {
            return null;
        }

        // O piso em zero NAO e decoracao: `KnownBytesBefore` soma os streams de
        // imagem e pode passar do tamanho do arquivo quando o plano vem de um
        // mapa que nao casa com o documento. Sem o piso, a tela mostraria
        // "45,0 MB -> -490 B", que e pior do que nao estimar.
        return Math.Max(0L, originalBytes - plano.KnownBytesBefore + depois);
    }
}
