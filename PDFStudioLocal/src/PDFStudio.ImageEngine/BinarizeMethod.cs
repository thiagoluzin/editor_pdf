namespace PDFStudio.Imaging;

/// <summary>
/// Método de binarização selecionável pelo usuário.
/// </summary>
public enum BinarizeMethod
{
    /// <summary>Não binarizar (manter tons de cinza).</summary>
    None = 0,

    /// <summary>Limiar global de Otsu — bom para scans limpos e uniformes.</summary>
    Otsu = 1,

    /// <summary>Limiar adaptativo (Gaussiano) — bom para fotos com sombra/iluminação irregular.</summary>
    Adaptive = 2,
}
