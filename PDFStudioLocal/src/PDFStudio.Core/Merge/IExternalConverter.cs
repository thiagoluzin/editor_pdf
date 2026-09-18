namespace PDFStudio.Core.Merge;

/// <summary>
/// Resultado de uma conversao feita por ferramenta <b>externa</b> (Office → PDF).
/// </summary>
/// <param name="OutputPath">PDF gerado. <c>null</c> quando falhou.</param>
/// <param name="FailureReason">Motivo legivel. <c>null</c> quando deu certo.</param>
/// <param name="StandardOutput">Saida da ferramenta, para diagnostico.</param>
/// <param name="StandardError">Erros/avisos da ferramenta, para diagnostico.</param>
/// <remarks>
/// <b>Nao e uma excecao.</b> "Este arquivo nao converteu" e um resultado
/// esperado de um item do merge, nao um defeito do programa: a armadilha 22 da
/// S16 exige que a falha fique no item, com motivo, e que o lote siga. Excecao
/// fica reservada para o que <i>impede</i> a conversao de existir — ver
/// <see cref="ExternalConverterUnavailableException"/> e o timeout.
/// </remarks>
public sealed record ExternalConversionResult(
    string? OutputPath,
    string? FailureReason,
    string StandardOutput = "",
    string StandardError = "")
{
    public bool Success => FailureReason is null && OutputPath is not null;

    public static ExternalConversionResult Ok(string outputPath, string stdout = "", string stderr = "") =>
        new(outputPath, null, stdout, stderr);

    public static ExternalConversionResult Fail(string reason, string stdout = "", string stderr = "") =>
        new(null, reason, stdout, stderr);
}

/// <summary>
/// Converte um arquivo Office (DOCX/XLSX/PPTX) em PDF usando um programa
/// externo.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que uma porta, e por que no Core (S16a).</b> A especificacao da S16a
/// mandava a interface morar em <c>PDFStudio.Office</c> — mas quem consome e o
/// <see cref="MergePipeline"/>, que vive aqui. O Core referencia
/// <b>somente</b> o <c>DocumentModel</c>, de proposito: e o que impede o
/// <c>DocumentFormat.OpenXml</c> e o PDFium de vazarem para dentro dele. Entao
/// a interface fica aqui e a <b>implementacao</b> fica no
/// <c>PDFStudio.Office</c> — exatamente o desenho do <c>IQpdfTool</c>, que e o
/// padrao da casa para "ferramenta externa atras de uma porta".
/// </para>
/// <para>
/// <b>A ausencia do conversor e um estado legitimo, nao um erro.</b> Numa
/// maquina sem LibreOffice, <see cref="IsAvailable"/> e falso e o merge marca os
/// itens Office como "nao convertido" <b>sem</b> derrubar os demais. Quem chama
/// deve perguntar antes de tentar; chamar <see cref="ConvertToPdf"/> com
/// <see cref="IsAvailable"/> falso lanca
/// <see cref="ExternalConverterUnavailableException"/>.
/// </para>
/// <para>
/// <b>Isso e uma ferramenta externa, nao uma biblioteca.</b> O LibreOffice e
/// MPL-2.0 e roda <b>fora</b> do processo, como o qpdf: nao ha linkagem, nao ha
/// chamada de rede e nada e embutido no instalador (ver <c>DEPENDENCIAS.md</c>).
/// </para>
/// </remarks>
public interface IExternalConverter
{
    /// <summary>
    /// O executavel foi encontrado. <b>Nao abre processo</b> para responder —
    /// verificar disponibilidade nao pode custar uma execucao.
    /// </summary>
    bool IsAvailable { get; }

    /// <summary>Caminho do executavel, ou <c>null</c> quando nao encontrado.</summary>
    string? ExecutablePath { get; }

    /// <summary>
    /// Versao do produto (ex.: <c>"26.8.0.3"</c>), ou <c>null</c> quando nao
    /// foi possivel ler. <b>Pre-guardada</b>: a primeira leitura pode abrir
    /// processo.
    /// </summary>
    string? Version { get; }

    /// <summary>
    /// Extensoes que esta implementacao <b>validou</b>. Fora daqui a conversao
    /// e recusada com motivo, em vez de tentada às cegas.
    /// </summary>
    IReadOnlySet<string> SupportedExtensions { get; }

    /// <summary>
    /// Converte <paramref name="sourcePath"/> e grava o PDF exatamente em
    /// <paramref name="outputPath"/>.
    /// </summary>
    /// <remarks>
    /// <b>O destino e escolhido por quem chama, nao pela ferramenta.</b> O
    /// LibreOffice nomeia a saida a partir do nome da entrada
    /// (<c>nota.docx</c> → <c>nota.pdf</c>), entao dois arquivos de mesmo nome
    /// base no mesmo lote colidiriam — e <c>nota.docx</c> com <c>nota.xlsx</c>
    /// ao lado e o caso comum, nao a excecao. Receber o destino pronto tambem e
    /// o que <c>ImageToPdfNormalizer.Normalize</c> ja faz, e o que permite ao
    /// <see cref="MergePipeline"/> nomear o intermediario por indice.
    /// </remarks>
    /// <returns>
    /// O resultado, com o caminho do PDF gravado ou o motivo da falha. Nunca
    /// devolve "sucesso" sem arquivo.
    /// </returns>
    /// <exception cref="ExternalConverterUnavailableException">
    /// O executavel nao existe.
    /// </exception>
    /// <exception cref="TimeoutException">
    /// A conversao passou do teto e o processo foi <b>encerrado</b>.
    /// </exception>
    ExternalConversionResult ConvertToPdf(
        string sourcePath,
        string outputPath,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// O conversor externo nao esta instalado nesta maquina.
/// </summary>
/// <remarks>
/// <b>Tipada de proposito.</b> Quem chama precisa distinguir "o conversor nao
/// existe" (estado da maquina — o item nao entra e o lote segue) de "a
/// conversao falhou" (o arquivo tem problema). Um <c>InvalidOperationException</c>
/// generico obrigaria a comparar mensagem, que e como um erro de digitacao vira
/// regra de negocio.
/// </remarks>
public sealed class ExternalConverterUnavailableException : Exception
{
    public ExternalConverterUnavailableException(string message)
        : base(message)
    {
    }
}
