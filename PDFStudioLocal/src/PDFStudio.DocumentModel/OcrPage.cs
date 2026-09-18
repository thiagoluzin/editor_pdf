namespace PDFStudio.DocumentModel;

/// <summary>
/// Resultado do OCR de <b>uma</b> pagina (S19).
/// </summary>
/// <remarks>
/// <para>
/// <b>Pagina sem texto nao e falha.</b> Um PDF escaneado pode ter paginas em
/// branco, de anexo de imagem ou de assinatura: <see cref="Objects"/> vem vazio
/// e <see cref="MeanConfidence"/> vem zero. Tratar isso como erro faria o
/// processamento em lote abortar na primeira pagina em branco, entao o
/// veredito fica explicito em <see cref="HasText"/>.
/// </para>
/// <para>
/// <b>A escala nao mora aqui.</b> Os objetos estao em pixels do bitmap de
/// entrada; <see cref="BitmapWidth"/>/<see cref="BitmapHeight"/> existem para
/// que quem converter para pontos saiba de qual imagem se trata.
/// </para>
/// </remarks>
public sealed class OcrPage
{
    /// <summary>Indice da pagina (base zero).</summary>
    public required int PageIndex { get; init; }

    /// <summary>Largura do bitmap reconhecido, em pixels.</summary>
    public required int BitmapWidth { get; init; }

    /// <summary>Altura do bitmap reconhecido, em pixels.</summary>
    public required int BitmapHeight { get; init; }

    /// <summary>Linhas reconhecidas, na ordem de leitura (de cima para baixo).</summary>
    public IReadOnlyList<OCRObject> Objects { get; init; } = [];

    /// <summary>
    /// Media das confiancas das linhas; zero quando nao ha linha nenhuma.
    /// </summary>
    /// <remarks>
    ///<b>Media das linhas, nao dos caracteres.</b> Ponderar por caractere faria
    /// uma pagina com um unico caractere duvidoso pesar o mesmo que uma pagina
    /// inteira — e o DoD pede "confianca media &gt; 90%" por pagina.
    /// </remarks>
    public double MeanConfidence { get; init; }

    /// <summary>Quanto tempo levou o reconhecimento desta pagina.</summary>
    public TimeSpan Elapsed { get; init; }

    /// <summary>Aviso nao bloqueante (ex.: pagina muito pequena, escala aplicada).</summary>
    public string? Warning { get; init; }

    /// <summary>Verdadeiro quando pelo menos uma linha produziu texto.</summary>
    public bool HasText => Objects.Count > 0;

    /// <summary>Todo o texto da pagina, com as linhas separadas por quebra de linha.</summary>
    public string Text => string.Join('\n', Objects.Select(o => o.Text));
}
