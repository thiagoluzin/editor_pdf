namespace PDFStudio.Imaging;

/// <summary>
/// Perfis de pré-processamento prontos, pensados para os três casos de origem
/// mais comuns. Cada perfil vira um <see cref="PreprocessOptions"/> via
/// <see cref="PreprocessOptions.FromProfile"/>; o usuário pode depois ajustar.
/// </summary>
public enum PreprocessProfile
{
    /// <summary>Sem alteração — entrega a imagem como está.</summary>
    Original = 0,

    /// <summary>Scan plano e limpo: cinza → deskew → denoise → binarizar (Otsu).</summary>
    Scanner = 1,

    /// <summary>Foto de celular: cinza → perspectiva → CLAHE → denoise → binarizar (adaptativo).</summary>
    PhonePhoto = 2,
    PaperBackground,
    IsolatedSpecks,
    PrintedHalftone,
    EdgeShadows,
    TextHalos,
    CameraWhiteboard,
    CameraBusinessCard,
    CameraForm,
}
