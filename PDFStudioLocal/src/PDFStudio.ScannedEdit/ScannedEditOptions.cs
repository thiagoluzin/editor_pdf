using PDFStudio.DocumentModel;
using PDFStudio.Imaging;

namespace PDFStudio.ScannedEdit;

/// <summary>
/// Ajustes da edição de uma região escaneada (S20).
/// </summary>
/// <remarks>
/// <b>Os ajustes são opcionais e o padrão é "usar o que foi estimado".</b> A
/// interface mostra o painel com os valores estimados já preenchidos e o usuário
/// só mexe no que quiser — por isso tudo aqui é anulável. Um valor fixo como
/// padrão faria a edição "funcionar" com a fonte errada sem ninguém notar.
/// </remarks>
public sealed record ScannedEditOptions
{
    /// <summary>Como a máscara dos caracteres antigos é construída.</summary>
    public TextMaskOptions Mask { get; init; } = TextMaskOptions.Default;

    /// <summary>Como o fundo é reconstruído.</summary>
    public BackgroundOptions Background { get; init; } = BackgroundOptions.Default;

    /// <summary>Fonte escolhida à mão; <c>null</c> usa a estimada.</summary>
    public string? FontFamily { get; init; }

    /// <summary>Corpo em pixels escolhido à mão; <c>null</c> usa o estimado.</summary>
    public double? FontSize { get; init; }

    /// <summary>Cor escolhida à mão; <c>null</c> usa a estimada.</summary>
    public ModelColor? Color { get; init; }

    /// <summary>Deslocamento horizontal do texto novo, em pixels.</summary>
    public double OffsetX { get; init; }

    /// <summary>Deslocamento vertical do texto novo, em pixels.</summary>
    public double OffsetY { get; init; }

    /// <summary>
    /// Quanto o texto novo pode ser <b>comprimido</b> para caber na região.
    /// </summary>
    /// <remarks>
    /// Trocar <c>R$ 500,00</c> por <c>R$ 750,00</c> mantém o comprimento, mas
    /// trocar <c>Janeiro</c> por <c>Fevereiro</c> não. Comprimir é melhor que
    /// transbordar (transbordar cai fora da região reconstruída e encosta no
    /// texto original, que continua lá) e melhor que recusar a edição.
    /// </remarks>
    public double MinHorizontalScale { get; init; } = 0.60;

    /// <summary>Quanto o texto novo pode ser <b>esticado</b> para caber.</summary>
    public double MaxHorizontalScale { get; init; } = 1.40;

    /// <summary>Escreve também a camada pesquisável, no mesmo patch (padrão).</summary>
    public bool UpdateSearchableText { get; init; } = true;

    public static ScannedEditOptions Default { get; } = new();
}
