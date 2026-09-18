namespace PDFStudio.Imaging;

/// <summary>
/// Opções do pipeline de pré-processamento. Cada etapa é independente e pode ser
/// ligada/desligada; o perfil apenas preenche defaults sensatos.
/// </summary>
public record PreprocessOptions
{
    /// <summary>Perfil de origem (apenas informativo; os campos abaixo governam de fato).</summary>
    public PreprocessProfile Profile { get; init; } = PreprocessProfile.Original;

    /// <summary>Detectar a orientação e girar para a vertical antes de tudo.</summary>
    public bool DetectAndCorrectOrientation { get; init; }

    /// <summary>Converter para tons de cinza.</summary>
    public bool Grayscale { get; init; }

    /// <summary>Corrigir perspectiva (contorno da folha) quando detectável.</summary>
    public bool CorrectPerspective { get; init; }

    /// <summary>Normalizar contraste localmente (CLAHE).</summary>
    public bool NormalizeContrast { get; init; }

    /// <summary>Estimar e corrigir inclinação (deskew).</summary>
    public bool Deskew { get; init; }

    /// <summary>Reduzir ruído (fastNlMeans, leve).</summary>
    public bool Denoise { get; init; }

    /// <summary>Método de binarização (None = não binarizar).</summary>
    public BinarizeMethod Binarize { get; init; } = BinarizeMethod.None;

    /// <summary>Desvio máximo de inclinação considerado, em graus (|ângulo| ≤ este).</summary>
    public double MaxSkewAngle { get; init; } = 15.0;

    /// <summary>
    /// Preenche os defaults de um perfil. O usuário pode sobrescrever qualquer
    /// campo depois de chamar isto.
    /// </summary>
    public static PreprocessOptions FromProfile(PreprocessProfile profile) => profile switch
    {
        PreprocessProfile.Original => new PreprocessOptions
        {
            Profile = PreprocessProfile.Original,
        },
        PreprocessProfile.Scanner => new PreprocessOptions
        {
            Profile = PreprocessProfile.Scanner,
            DetectAndCorrectOrientation = true,
            Grayscale = true,
            Deskew = true,
            Denoise = true,
            Binarize = BinarizeMethod.Otsu,
        },
        PreprocessProfile.PhonePhoto => new PreprocessOptions
        {
            Profile = PreprocessProfile.PhonePhoto,
            DetectAndCorrectOrientation = true,
            Grayscale = true,
            CorrectPerspective = true,
            NormalizeContrast = true,
            Denoise = true,
            Binarize = BinarizeMethod.Adaptive,
        },
        _ => new PreprocessOptions(),
    };
}
