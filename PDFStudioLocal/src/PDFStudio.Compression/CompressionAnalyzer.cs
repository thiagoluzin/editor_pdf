using PDFStudio.DocumentModel;

namespace PDFStudio.Compression;

/// <summary>
/// Decide o que comprimir. Não abre arquivo, não grava PDF, não conhece qpdf:
/// trabalha sobre o modelo já analisado, o que torna a regra testável sem
/// depender de um PDF de 45 MB (lacuna de corpus desta sessão).
/// </summary>
public interface ICompressionAnalyzer
{
    /// <summary>
    /// Produz o plano de compressão para as páginas dadas.
    /// </summary>
    CompressionPlan Analyze(IReadOnlyList<PageModel> pages, CompressionProfile profile);
}

/// <inheritdoc cref="ICompressionAnalyzer"/>
public sealed class CompressionAnalyzer : ICompressionAnalyzer
{
    /// <summary>
    /// Só reamostra quando o dpi passa do alvo por esta folga. Sem ela, uma imagem
    /// a 201 dpi num perfil de 200 seria reamostrada para ganhar 0,5% — custo de
    /// codificação e de qualidade por nada.
    /// </summary>
    private const double ResampleTolerance = 1.05;

    /// <inheritdoc />
    public CompressionPlan Analyze(IReadOnlyList<PageModel> pages, CompressionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(pages);

        var decisions = new List<ImageCompressionDecision>();
        var warnings = new List<string>();

        foreach (var page in pages)
        {
            foreach (var image in page.ImageObjects)
            {
                if (image.IsDeleted)
                    continue;

                decisions.Add(Decide(image, profile, warnings));
            }
        }

        if (profile.ExigeAviso())
        {
            // O aviso NAO nomeia o perfil. O nome do enum e codigo
            // ("Extreme"), e a tela mostra o rotulo em pt-BR ("Extremo") logo
            // acima — dizer "O perfil Extreme" ao lado de um combo que diz
            // "Extremo" faz o usuario procurar um terceiro perfil que nao
            // existe. Quem exibe sabe o nome; o motor sabe o efeito.
            warnings.Add(
                "Este perfil reduz a qualidade das imagens de forma visível em " +
                "zoom alto. Use-o quando o tamanho importar mais que a fidelidade.");
        }

        return new CompressionPlan(
            profile,
            decisions,
            FindDuplicateGroups(decisions),
            warnings);
    }

    /// <summary>
    /// A decisão para uma imagem. A ordem das checagens é a ordem da conversa com
    /// o usuário: primeiro "dá para mexer?", depois "vale a pena?".
    /// </summary>
    private static ImageCompressionDecision Decide(
        ImageObject image,
        CompressionProfile profile,
        List<string> warnings)
    {
        var filters = image.Filters;
        var currentCodec = CurrentCodec(filters);
        var target = profile.TargetDpi();

        // Imagem inline não tem XObject para redefinir: reamostrar exigiria
        // reescrever o content stream da página, que esta sessão não faz.
        if (image.IsInline)
        {
            return Build(image, filters, currentCodec, resample: false, null, null,
                "imagem inline: não há XObject para redefinir, só o content stream");
        }

        // Perfil sem perda nunca toca em pixel — é o critério de ouro da sessão.
        if (target is not { } targetDpi)
        {
            return Build(image, filters, currentCodec, resample: false, null, null,
                "perfil sem perda: nenhuma imagem é reamostrada");
        }

        if (image.EffectiveDpi <= targetDpi)
        {
            return Build(image, filters, currentCodec, resample: false, null, null,
                $"dpi efetivo {image.EffectiveDpi:0.#} já está em ou abaixo do alvo " +
                $"{targetDpi:0.#}: reamostrar só ampliaria a imagem");
        }

        if (image.EffectiveDpi <= targetDpi * ResampleTolerance)
        {
            return Build(image, filters, currentCodec, resample: false, null, null,
                $"dpi efetivo {image.EffectiveDpi:0.#} está dentro da folga de 5% do alvo " +
                $"{targetDpi:0.#}: o ganho não paga a reamostragem");
        }

        var scale = targetDpi / image.EffectiveDpi;
        var width = Math.Max(1, (int)Math.Round(image.WidthInSamples * scale, MidpointRounding.AwayFromZero));
        var height = Math.Max(1, (int)Math.Round(image.HeightInSamples * scale, MidpointRounding.AwayFromZero));

        var codec = ChooseCodec(image);

        if (image.InsideFormXObject)
        {
            warnings.Add(
                $"A imagem {image.Id} está dentro de um Form XObject: reamostrá-la afeta " +
                "todas as páginas que desenham esse formulário.");
        }

        return Build(image, filters, codec, resample: true, targetDpi, (width, height),
            $"reamostrar de {image.EffectiveDpi:0.#} para {targetDpi:0.#} dpi " +
            $"({image.WidthInSamples}x{image.HeightInSamples} -> {width}x{height}), " +
            $"codec {codec}");
    }

    private static ImageCompressionDecision Build(
        ImageObject image,
        IReadOnlyList<string> filters,
        ImageCodecKind codec,
        bool resample,
        double? targetDpi,
        (int W, int H)? target,
        string reason)
    {
        // Reamostrar para o codec que a imagem já tem não é ganho: é recodificar
        // para perder qualidade e continuar do mesmo tamanho.
        var effectiveCodec = resample && codec == CurrentCodec(filters)
            ? ImageCodecKind.Keep
            : codec;

        return new ImageCompressionDecision(
            image.Id,
            image.PageIndex,
            image.WidthInSamples,
            image.HeightInSamples,
            image.EffectiveDpi,
            image.BitsPerComponent,
            image.ColorSpace,
            filters,
            image.IsImageMask,
            StreamBytes: null,
            NeedsResample: resample,
            TargetDpi: resample ? targetDpi : null,
            TargetWidth: resample ? target?.W : null,
            TargetHeight: resample ? target?.H : null,
            Codec: resample ? effectiveCodec : ImageCodecKind.Keep,
            Reason: reason);
    }

    /// <summary>
    /// Escolhe o codec por conteúdo — nunca por nome de arquivo ou extensão.
    /// Preto e branco vai para CCITT; foto vai para JPEG; desenho vai para Flate.
    /// </summary>
    private static ImageCodecKind ChooseCodec(ImageObject image)
    {
        if (image.IsImageMask || image.BitsPerComponent == 1)
            return ImageCodecKind.Ccitt;

        var cs = image.ColorSpace ?? string.Empty;
        var fotografico =
            image.BitsPerComponent >= 8 &&
            (cs.Contains("RGB", StringComparison.OrdinalIgnoreCase) ||
             cs.Contains("CMYK", StringComparison.OrdinalIgnoreCase) ||
             cs.Contains("ICC", StringComparison.OrdinalIgnoreCase) ||
             cs.Contains("Gray", StringComparison.OrdinalIgnoreCase));

        return fotografico ? ImageCodecKind.Jpeg : ImageCodecKind.Flate;
    }

    /// <summary>
    /// Que codec a imagem já usa, pelos filtros declarados.
    /// </summary>
    /// <remarks>
    /// Público porque o pipeline precisa dele: <see cref="ImageCodecKind.Keep"/>
    /// quer dizer <b>"não troque de formato"</b>, não "não faça nada". Reamostrar
    /// sempre recodifica — os pixels mudam —, então o pipeline recodifica no
    /// codec que a imagem já tem. Tratar <c>Keep</c> como "pular" deixava toda
    /// foto JPEG de fora, que é o caso mais comum.
    /// </remarks>
    public static ImageCodecKind CurrentCodec(IReadOnlyList<string> filters)
    {
        foreach (var f in filters)
        {
            if (f.Contains("DCTDecode", StringComparison.OrdinalIgnoreCase) ||
                f.Contains("JPXDecode", StringComparison.OrdinalIgnoreCase))
                return ImageCodecKind.Jpeg;

            if (f.Contains("CCITTFax", StringComparison.OrdinalIgnoreCase) ||
                f.Contains("JBIG2", StringComparison.OrdinalIgnoreCase))
                return ImageCodecKind.Ccitt;

            if (f.Contains("FlateDecode", StringComparison.OrdinalIgnoreCase) ||
                f.Contains("LZWDecode", StringComparison.OrdinalIgnoreCase))
                return ImageCodecKind.Flate;
        }

        return ImageCodecKind.Keep;
    }

    /// <summary>
    /// Candidatos a duplicação: mesmas dimensões, bits e espaço de cor. A
    /// confirmação é por bytes e fica na execução — aqui só se evita prometer
    /// deduplicação de imagens que nem têm o mesmo tamanho.
    /// </summary>
    private static List<DuplicateImageGroup> FindDuplicateGroups(
        IReadOnlyList<ImageCompressionDecision> decisions)
    {
        return decisions
            .GroupBy(d => (d.WidthInSamples, d.HeightInSamples, d.BitsPerComponent, d.ColorSpace))
            .Where(g => g.Count() > 1)
            .Select(g => new DuplicateImageGroup(
                g.Key.WidthInSamples,
                g.Key.HeightInSamples,
                g.Key.BitsPerComponent,
                g.Key.ColorSpace,
                g.Select(d => d.Id).ToList()))
            .ToList();
    }
}
