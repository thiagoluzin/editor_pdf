namespace PDFStudio.Batch;

/// <summary>
/// O que a tela precisa saber sobre uma operação do lote.
/// </summary>
/// <param name="Operacao">A operação.</param>
/// <param name="Titulo">Nome curto, para o seletor da tela.</param>
/// <param name="Descricao">Uma linha dizendo o que sai do outro lado.</param>
/// <param name="Sufixo">
/// Sufixo da saída quando não há pasta de saída escolhida. Fica aqui, e não no
/// planejador, para a tela e o disco não poderem discordar: se cada um tivesse
/// a sua lista, a tela mostraria "-comprimido" e o arquivo nasceria com outro
/// nome, sem nada acusar o erro.
/// </param>
/// <param name="Disponivel">Se o lote sabe executar esta operação hoje.</param>
/// <param name="IndisponivelPorque">
/// O motivo, quando indisponível. Nunca nulo nesse caso: <b>um botão
/// desabilitado sem explicação é pior que um botão que falha</b>, porque o
/// usuário não tem como saber se falta configuração dele ou recurso do
/// programa.
/// </param>
public sealed record BatchOperationInfo(
    BatchOperation Operacao,
    string Titulo,
    string Descricao,
    string Sufixo,
    bool Disponivel,
    string? IndisponivelPorque = null);

/// <summary>
/// As operações que o lote oferece, com o que cada uma exige.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que a disponibilidade é dado, e não uma promessa da tela.</b> O
/// contrato desta sessão é "aplicar uma operação em muitos arquivos". Um menu
/// com cinco operações em que três falham em <i>todos</i> os arquivos transforma
/// o lote — que é justamente a ferramenta para não perder tempo — em uma fila de
/// erros, e o relatório final culpa os PDFs por uma falta que é do programa.
/// </para>
/// <para>
/// É a mesma regra que o <c>PdfProtector</c> da S25 aplica do outro lado: não
/// entregar proteção que só parece proteção. Aqui, não oferecer operação que só
/// parece operação.
/// </para>
/// <para>
/// <b>As três indisponíveis e por quê</b> (cada uma é trabalho de outra sessão,
/// não um esquecimento):
/// </para>
/// <list type="bullet">
/// <item><description>
/// <b>OCR:</b> o <c>OcrBatch</c> da S19 reconhece páginas, mas o lote não
/// escolhe motor nem conjunto de modelos — sem eles a operação falharia em
/// todos os arquivos, um por um.
/// </description></item>
/// <item><description>
/// <b>Converter:</b> o lote não tem onde guardar o formato de destino (docx,
/// xlsx ou pptx). Um <see cref="BatchItem"/> é "um arquivo entra, um arquivo
/// sai" e não carrega mais nada.
/// </description></item>
/// <item><description>
/// <b>Mesclar:</b> <b>não é operação de lote, por forma.</b> Mesclar junta
/// muitos arquivos em <i>um só</i>; o lote processa um por vez. Encaixá-lo aqui
/// exigiria mudar o modelo de item — e o lugar dele é a tela Criar PDF.
/// </description></item>
/// </list>
/// </remarks>
public static class BatchCatalog
{
    private const string SemMotorDeOcr =
        "O reconhecimento em lote ainda não escolhe o motor de OCR nem o " +
        "conjunto de modelos; sem eles a operação falharia em todos os arquivos.";

    private const string SemFormatoDeDestino =
        "O lote ainda não sabe escolher o formato de destino (docx, xlsx ou " +
        "pptx) — cada arquivo sairia num formato fixo, escolhido pelo programa.";

    private const string FormaNaoCabeNoLote =
        "Mesclar junta muitos arquivos em um só, e o lote trata um arquivo por " +
        "vez. Use Criar PDF.";

    /// <summary>
    /// A lista, na ordem em que a tela mostra. As disponíveis primeiro: a ordem
    /// é a primeira coisa que o usuário lê, e uma lista que abre com três
    /// opções apagadas ensina que o programa não faz quase nada.
    /// </summary>
    private static readonly IReadOnlyList<BatchOperationInfo> Lista =
    [
        new BatchOperationInfo(
            BatchOperation.Comprimir,
            "Comprimir",
            "Reduz o tamanho dos PDFs. O original fica intacto.",
            "-comprimido",
            Disponivel: true),
        new BatchOperationInfo(
            BatchOperation.Proteger,
            "Proteger com senha",
            "Grava uma cópia que pede senha para abrir e não permite edição.",
            "-protegido",
            Disponivel: true),
        new BatchOperationInfo(
            BatchOperation.Ocr,
            "Reconhecer texto (OCR)",
            "Torna pesquisável o PDF que veio de digitalização.",
            "-ocr",
            Disponivel: false,
            SemMotorDeOcr),
        new BatchOperationInfo(
            BatchOperation.Converter,
            "Converter para Office",
            "Gera .docx, .xlsx ou .pptx a partir do PDF.",
            "-convertido",
            Disponivel: false,
            SemFormatoDeDestino),
        new BatchOperationInfo(
            BatchOperation.Mesclar,
            "Mesclar em um só PDF",
            "Junta os arquivos da lista em um único documento.",
            "-mesclado",
            Disponivel: false,
            FormaNaoCabeNoLote),
    ];

    /// <summary>As operações, na ordem de exibição.</summary>
    public static IReadOnlyList<BatchOperationInfo> Todas => Lista;

    /// <summary>
    /// O que a tela mostra sobre uma operação, ou nulo se ela não existe.
    /// </summary>
    public static BatchOperationInfo? Obter(BatchOperation operacao) =>
        Lista.FirstOrDefault(i => i.Operacao == operacao);

    /// <summary>
    /// O sufixo da saída, ou <c>"-processado"</c> para um valor de enum que não
    /// corresponde a operação nenhuma.
    /// </summary>
    /// <remarks>
    /// O fallback existe porque <see cref="BatchOperation"/> é um enum e um
    /// <c>cast</c> de inteiro produz um valor que não está na lista. O pior
    /// resultado possível seria um sufixo vazio: a saída cairia exatamente
    /// sobre o original, que é o que a S26 inteira existe para impedir.
    /// </remarks>
    public static string SufixoDe(BatchOperation operacao) =>
        Obter(operacao)?.Sufixo ?? "-processado";

    /// <summary>
    /// Se a operação não produz nada sem uma senha escolhida pelo usuário.
    /// </summary>
    /// <remarks>
    /// Hoje só a proteção. É um método e não uma comparação espalhada pela tela
    /// e pelo validador porque as duas perguntas — "peça a senha" e "recuse sem
    /// senha" — têm de ter a mesma resposta, senão a tela pede a senha e o
    /// validador deixa passar sem ela.
    /// </remarks>
    public static bool ExigeSenha(BatchOperation operacao) =>
        operacao == BatchOperation.Proteger;
}
