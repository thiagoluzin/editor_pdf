using PDFStudio.Batch;
using PDFStudio.Security;
using PDFStudio.UI.Batch;

namespace PDFStudio.App.Services;

/// <summary>
/// Liga cada operação do lote ao motor que a executa (S26).
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que isto mora no aplicativo e não na tela.</b> A tela sabe escolher a
/// operação e juntar os arquivos; proteger exige <c>qpdf</c> e o
/// <see cref="PdfProtector"/>, que a <c>PDFStudio.UI</c> não referencia. Aqui o
/// pedido já chega <b>validado</b> pelo <see cref="BatchValidator"/> — não há
/// caminho pela tela que chegue a uma operação indisponível.
/// </para>
/// <para>
/// <b>A senha não passa pelo lote.</b> Ela é capturada na clausura deste
/// método e vai direto para o <see cref="ProtectionOptions"/>. É o que garante
/// que ela não entra em nenhum <see cref="BatchItem"/>, em nenhum
/// <see cref="BatchReport"/> e, portanto, em nenhum texto que o usuário copie.
/// </para>
/// </remarks>
public sealed class BatchOperationFactory : IBatchOperationFactory
{
    /// <summary>
    /// Permissões aplicadas pelo lote: lê e imprime, não edita nem preenche.
    /// </summary>
    /// <remarks>
    /// <b>É uma escolha declarada, não um descuido.</b> A tela pede só a senha —
    /// as quatro permissões continuam sem interface (S25). Aplicar
    /// <see cref="PdfPermissions.SomenteLeitura"/> e <i>dizer isso</i> na
    /// descrição da operação é melhor que deixar tudo liberado em silêncio: um
    /// arquivo "protegido" que qualquer um reescreve é proteção que só parece
    /// proteção.
    /// </remarks>
    private static readonly PdfPermissions PermissoesDoLote = PdfPermissions.SomenteLeitura;

    private readonly IPdfProtector _protetor;

    public BatchOperationFactory(IPdfProtector protetor)
    {
        ArgumentNullException.ThrowIfNull(protetor);

        _protetor = protetor;
    }

    /// <inheritdoc />
    public Func<BatchItem, string, CancellationToken, Task> Criar(BatchRequest pedido)
    {
        ArgumentNullException.ThrowIfNull(pedido);

        return pedido.Operacao switch
        {
            BatchOperation.Comprimir => BatchOperations.Comprimir(pedido.Perfil, compact: true),
            BatchOperation.Otimizar => BatchOperations.Otimizar(pedido.Otimizacao),
            BatchOperation.TarjarTexto => BatchOperations.TarjarTexto(pedido.TextoParaTarjar!),
            BatchOperation.Converter => BatchOperations.Converter(pedido.FormatoOffice),
            BatchOperation.Mesclar => (item, temporary, token) =>
                BatchOperations.Mesclar(item, temporary, token, pedido.PaginasPorArquivo),
            BatchOperation.Ocr => BatchOcr.Create(pedido.IdiomaOcr ?? PDFStudio.OCR.OcrRecognitionProfile.Default),

            BatchOperation.Proteger => ExigindoQpdf(
                () => BatchOperations.Proteger(
                    (origem, destino, ct) => Proteger(pedido.Senha ?? string.Empty, origem, destino, ct))),

            // Inalcancavel pela tela: o BatchValidator recusa antes de o lote
            // comecar, e a tela desabilita a opcao no seletor. Estoura em vez de
            // devolver um delegado que nao faz nada — um lote que "roda" e nao
            // produz arquivo nenhum e o pior desfecho possivel.
            _ => throw new InvalidOperationException(
                $"A operação {pedido.Operacao} não está ligada ao lote."),
        };
    }

    /// <summary>
    /// Protege um arquivo, traduzindo o resultado do motor para o do lote.
    /// </summary>
    /// <remarks>
    /// A tradução é o ponto todo: o <see cref="SecurityOperationResult"/> sabe
    /// <b>por que</b> recusou (senha vazia, arquivo já protegido, destino igual
    /// à origem), e o <see cref="BatchOutcome.Recusa"/> leva esse motivo para o
    /// relatório final. Sem ela, o usuário veria cem linhas de "a operação não
    /// produziu arquivo de saída".
    /// </remarks>
    private BatchOutcome Proteger(
        string senha, string origem, string destino, CancellationToken ct)
    {
        var resultado = _protetor.Protect(
            origem,
            destino,
            new ProtectionOptions(
                SenhaAbertura: senha,
                Bits: 256,
                Permissoes: PermissoesDoLote),
            ct);

        return resultado.Sucesso
            ? BatchOutcome.Ok
            : BatchOutcome.Recusa(resultado.Mensagem);
    }

    /// <summary>
    /// Recusa o lote inteiro quando o qpdf não está instalado.
    /// </summary>
    /// <remarks>
    /// <b>Falhar uma vez, e não cem.</b> Sem esta guarda, um <c>qpdf</c> ausente
    /// produziria um relatório com cem linhas idênticas — e o usuário só
    /// entenderia o problema no fim da fila. O <c>throw</c> aqui acontece antes
    /// de o runner começar, então nenhum arquivo é tocado.
    /// </remarks>
    private Func<BatchItem, string, CancellationToken, Task> ExigindoQpdf(
        Func<Func<BatchItem, string, CancellationToken, Task>> construir)
    {
        if (!_protetor.IsAvailable)
        {
            throw new InvalidOperationException(
                "O qpdf não foi encontrado: sem ele não há como proteger os " +
                "arquivos. Instale o qpdf ou aponte a variável PDFSTUDIO_QPDF.");
        }

        return construir();
    }
}
