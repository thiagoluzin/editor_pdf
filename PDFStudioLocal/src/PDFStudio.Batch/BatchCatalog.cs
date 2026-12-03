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
public static class BatchCatalog
{
    private static readonly IReadOnlyList<BatchOperationInfo> Lista =
    [
        new BatchOperationInfo(
            BatchOperation.Comprimir,
            "Comprimir",
            "Reduz o tamanho dos PDFs. O original fica intacto.",
            "-comprimido",
            Disponivel: true),
        new BatchOperationInfo(
            BatchOperation.Otimizar,
            "Otimizar PDFs",
            "Aplica as opções de otimização a cada PDF e salva uma cópia por arquivo.",
            "-otimizado",
            Disponivel: true),
        new BatchOperationInfo(
            BatchOperation.Proteger,
            "Proteger com senha",
            "Grava uma cópia que pede senha para abrir e não permite edição.",
            "-protegido",
            Disponivel: true),
        new BatchOperationInfo(
            BatchOperation.TarjarTexto,
            "Tarjar texto em vários PDFs",
            "Localiza o texto nas páginas pesquisáveis e grava cópias com as tarjas incorporadas às imagens.",
            "-com-tarjas",
            Disponivel: true),
        new BatchOperationInfo(
            BatchOperation.Ocr,
            "Reconhecer texto (OCR)",
            "Torna pesquisável o PDF que veio de digitalização.",
            "-ocr",
            Disponivel: true),
        new BatchOperationInfo(
            BatchOperation.Converter,
            "Converter para Office",
            "Gera .docx, .xlsx ou .pptx a partir do PDF.",
            "-convertido",
            Disponivel: true),
        new BatchOperationInfo(
            BatchOperation.Mesclar,
            "Mesclar em um só PDF",
            "Junta os arquivos da lista em um único documento.",
            "-mesclado",
            Disponivel: true),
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
