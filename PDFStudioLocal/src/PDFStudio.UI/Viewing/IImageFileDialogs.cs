namespace PDFStudio.UI.Viewing;

/// <summary>
/// Caixas de diálogo de <b>arquivo de imagem</b> usadas pela edição de imagem
/// (S14d).
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que existe uma interface aqui, e não no <c>PDFStudio.App</c>.</b> Quem
/// opera a imagem é o <see cref="PdfViewerViewModel"/>, que vive em
/// <c>PDFStudio.UI</c> — e este projeto <b>não</b> pode referenciar o App (é o
/// App que referencia a UI). A interface mora do lado de quem chama; quem
/// conhece <c>Microsoft.Win32</c> é a implementação, no App.
/// </para>
/// <para>
/// <b>Mesmo desenho de <c>IFileDialogService</c>, e não um paralelo.</b> A
/// divisão é a mesma: o ViewModel não conhece o diálogo, conhece o contrato — e
/// um teste poderia devolver um caminho fixo.
/// </para>
/// <para>
/// <b>Separada de <c>IFileDialogService</c> de propósito.</b> Abrir PDF e
/// escolher imagem não têm nada em comum além de serem diálogos: juntar as duas
/// faria o App registrar uma interface de seis métodos para servir duas telas
/// que nunca se falam.
/// </para>
/// </remarks>
public interface IImageFileDialogs
{
    /// <summary>
    /// Mostra "Abrir imagem". Devolve <c>null</c> se o usuário cancelar.
    /// </summary>
    /// <remarks>
    /// O filtro é uma <b>sugestão</b>: quem decide se o arquivo serve é o
    /// <c>ImageStreamBuilder</c>, no Core, pelo <b>conteúdo</b> — nunca pelo
    /// nome. Um JPEG chamado <c>.png</c> entra como JPEG, e um arquivo que o
    /// motor não sabe converter é recusado com motivo legível depois.
    /// </remarks>
    string? OpenImage();

    /// <summary>
    /// Mostra "Salvar imagem como", com o nome sugerido já preenchido. Devolve
    /// <c>null</c> se o usuário cancelar.
    /// </summary>
    /// <param name="suggestedFileName">
    /// Nome sugerido <b>com a extensão do formato real</b> (por exemplo
    /// <c>p0-i0.png</c>). Quem o monta é o plano de extração, não a interface: a
    /// extração não converte formato, então a extensão tem de ser a dos bytes
    /// que vão ser gravados.
    /// </param>
    string? SaveImageAs(string suggestedFileName);
}
