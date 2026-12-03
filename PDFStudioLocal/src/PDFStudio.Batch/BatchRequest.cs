using PDFStudio.Compression;

namespace PDFStudio.Batch;

/// <summary>
/// O que o usuário pediu ao lote, antes de qualquer arquivo ser tocado.
/// </summary>
/// <param name="Operacao">Operação escolhida.</param>
/// <param name="Arquivos">Arquivos ou pastas escolhidos.</param>
/// <param name="PastaSaida">
/// Pasta de saída. Nula significa "ao lado do original, com sufixo".
/// </param>
/// <param name="Perfil">Perfil de compressão; só vale para comprimir.</param>
/// <param name="Senha">
/// Senha da proteção. Fica fora do <see cref="BatchItem"/> de propósito: o item
/// é o que circula pelo runner e pelo relatório, e o relatório é uma coisa que
/// o usuário lê e cola num e-mail.
/// </param>
/// <param name="AvisoDeDegradacaoAceito">
/// Se o usuário confirmou que aceita o perfil que degrada as imagens.
/// </param>
public sealed record BatchRequest(
    BatchOperation Operacao,
    IReadOnlyList<string> Arquivos,
    string? PastaSaida = null,
    CompressionProfile Perfil = CompressionProfile.Balanced,
    string? Senha = null,
    bool AvisoDeDegradacaoAceito = false,
    string? TextoParaTarjar = null,
    PDFStudio.Office.OfficeExportFormat FormatoOffice = PDFStudio.Office.OfficeExportFormat.Word,
    PDFStudio.OCR.OcrRecognitionProfile? IdiomaOcr = null,
    IReadOnlyDictionary<string, string>? PaginasPorArquivo = null)
{
    public PDFStudio.Core.Pdf.PdfOptimizationOptions Otimizacao { get; init; } = new(false, false, false);
    public bool IncluirSubpastas { get; init; }
}

/// <summary>
/// Confere o pedido antes de o lote começar.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que recusar antes, e não durante.</b> Sem esta etapa, uma senha
/// esquecida não gera um erro: gera <i>cem</i> erros, um por arquivo, depois de
/// o usuário esperar a fila inteira. E o relatório final — que existe para
/// dizer o que deu errado em cada PDF — viraria cem linhas dizendo a mesma
/// coisa sobre a configuração, escondendo as falhas de verdade que porventura
/// existam no meio.
/// </para>
/// <para>
/// <b>Os bloqueios são uma lista, não um booleano.</b> Com um booleano a tela
/// mostra o primeiro problema, o usuário corrige, descobre o segundo. Uma lista
/// deixa corrigir tudo de uma vez.
/// </para>
/// </remarks>
public static class BatchValidator
{
    /// <summary>
    /// O que impede o lote de começar. Lista vazia significa que pode.
    /// </summary>
    public static IReadOnlyList<string> Bloqueios(BatchRequest pedido)
    {
        ArgumentNullException.ThrowIfNull(pedido);

        var bloqueios = new List<string>();
        if (pedido.Operacao == BatchOperation.TarjarTexto && string.IsNullOrWhiteSpace(pedido.TextoParaTarjar))
            bloqueios.Add("Digite o texto que deve receber a tarja.");

        // A operação vem primeiro: se ela não existe, reclamar da senha ou do
        // perfil manda o usuário consertar coisas que não são o problema.
        var info = BatchCatalog.Obter(pedido.Operacao);
        if (info is null)
        {
            bloqueios.Add($"A operação {pedido.Operacao} não existe.");
        }
        else if (!info.Disponivel)
        {
            bloqueios.Add(info.IndisponivelPorque
                ?? $"A operação {info.Titulo} ainda não está disponível.");
        }

        if (pedido.Arquivos is null || pedido.Arquivos.Count == 0)
        {
            bloqueios.Add("Escolha ao menos um arquivo.");
        }

        // IsNullOrWhiteSpace e nao IsNullOrEmpty: uma senha de espacos passa no
        // teste de "vazio", e o qpdf a aceitaria — o arquivo sairia com a
        // aparencia de protegido e a senha que ninguem sabe digitar.
        if (BatchCatalog.ExigeSenha(pedido.Operacao)
            && string.IsNullOrWhiteSpace(pedido.Senha))
        {
            bloqueios.Add(
                "A proteção precisa de uma senha: sem ela o arquivo sairia " +
                "aberto, com a aparência de protegido.");
        }

        // O perfil que degrada exige aviso (S24). Aplicá-lo a cem arquivos sem
        // que ninguém tenha dito "eu sei que piora a imagem" é a forma mais
        // rápida de estragar um acervo inteiro de uma vez.
        if (pedido.Operacao == BatchOperation.Comprimir
            && pedido.Perfil.ExigeAviso()
            && !pedido.AvisoDeDegradacaoAceito)
        {
            bloqueios.Add(
                $"O perfil {pedido.Perfil} reduz mais, mas degrada as imagens " +
                "de forma visível. Confirme que aceita a perda para continuar.");
        }

        return bloqueios;
    }
}
