using PDFStudio.Analysis;
using PDFStudio.Compression;
using PDFStudio.DocumentModel;

namespace PDFStudio.Batch;

/// <summary>
/// O que uma operação do lote devolveu.
/// </summary>
/// <param name="Sucesso">Se o resultado foi gravado no temporário.</param>
/// <param name="Motivo">
/// Por que não foi, quando não foi. A operação sabe dizer — o runner, não.
/// </param>
/// <remarks>
/// Existe para a operação poder <b>recusar</b> em vez de estourar uma exceção
/// qualquer: "recusar" é uma decisão de negócio (senha vazia, arquivo já
/// protegido, destino igual à origem) e tem uma explicação que o usuário
/// precisa ler no relatório final.
/// </remarks>
public sealed record BatchOutcome(bool Sucesso, string? Motivo)
{
    /// <summary>Deu certo.</summary>
    public static BatchOutcome Ok { get; } = new(true, null);

    /// <summary>Não deu, e este é o motivo que o relatório mostra.</summary>
    public static BatchOutcome Recusa(string motivo) => new(false, motivo);
}

/// <summary>
/// As operações que o lote sabe aplicar, no formato que o
/// <see cref="BatchRunner"/> consome.
/// </summary>
/// <remarks>
/// <b>Por que existe:</b> o <see cref="BatchRunner"/> recebe "o que fazer" de
/// fora, o que o mantém testável sem nenhum PDF de verdade. Esta classe é a
/// ponte com as operações que já existem — hoje, a compressão da S24.
/// <para>
/// <b>Cada item é analisado de novo, e é por um motivo.</b>
/// <see cref="CompressionWriter"/> decide sobre o <see cref="PageModel"/>, e o
/// modelo de um arquivo não serve para outro. Reaproveitar o modelo entre
/// arquivos comprimiria o PDF errado com a decisão certa.
/// </para>
/// </remarks>
public static class BatchOperations
{
    /// <summary>
    /// Comprime cada PDF, gravando no temporário que o runner entrega.
    /// </summary>
    /// <param name="profile">Perfil de qualidade.</param>
    /// <param name="compact">
    /// Reescrever descartando os órfãos. <b>Padrão verdadeiro, e o padrão
    /// importa:</b> sem compactação a compressão aumenta o arquivo (achado da
    /// S24). Num lote de 100 isso significaria cem arquivos maiores.
    /// </param>
    public static Func<BatchItem, string, CancellationToken, Task> Comprimir(
        CompressionProfile profile = CompressionProfile.Balanced,
        bool compact = true)
    {
        return (item, temporario, ct) =>
        {
            ct.ThrowIfCancellationRequested();

            var modelo = new PdfAnalyzer().Analyze(item.SourcePath);
            new CompressionWriter().Write(
                item.SourcePath,
                temporario,
                modelo.Pages,
                profile,
                compact: compact,
                dedupe: true);

            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        };
    }

    /// <summary>
    /// Protege cada PDF, delegando a operação de verdade a quem chamou.
    /// </summary>
    /// <param name="proteger">
    /// Recebe (origem, temporário, token) e devolve se conseguiu.
    /// <b>A senha não passa por aqui:</b> quem chama a captura na clausura, e
    /// assim ela nunca entra num tipo do lote — nem no item, nem no relatório.
    /// </param>
    /// <remarks>
    /// <para>
    /// <b>Por que uma ponte, se o runner aceita qualquer lambda.</b> Porque a
    /// única coisa que pode dar errado aqui é silenciosa. Uma operação que
    /// <i>recusa</i> não escreve arquivo nenhum, e um lambda que ignorasse a
    /// recusa produziria o pior relatório possível: "100 de 100 concluídos",
    /// com zero arquivos protegidos e nenhuma pista de por quê. Aqui a recusa
    /// vira uma falha do item, com o motivo que a operação deu.
    /// </para>
    /// <para>
    /// <b>Por que não referenciar o <c>PDFStudio.Security</c> direto.</b> O lote
    /// é orquestração — fila, paralelismo, relatório — e não deve conhecer
    /// proteção, OCR nem compressão. Além disso, o teste desta ponte roda sem
    /// qpdf instalado e sem senha nenhuma, que é o que permite exercitar a
    /// recusa (o caminho que mais importa) sem depender de um binário externo.
    /// </para>
    /// </remarks>
    public static Func<BatchItem, string, CancellationToken, Task> Proteger(
        Func<string, string, CancellationToken, BatchOutcome> proteger)
    {
        ArgumentNullException.ThrowIfNull(proteger);

        return (item, temporario, ct) =>
        {
            ct.ThrowIfCancellationRequested();

            var resultado = proteger(item.SourcePath, temporario, ct);

            if (!resultado.Sucesso)
            {
                // Throw e nao "return": e o throw que faz o runner registrar a
                // falha E apagar o temporario. Retornar em silencio deixaria a
                // saida sem arquivo e o motivo sem lugar nenhum.
                throw new InvalidOperationException(
                    resultado.Motivo
                    ?? "a operação recusou o arquivo e não disse por quê.");
            }

            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        };
    }
}
