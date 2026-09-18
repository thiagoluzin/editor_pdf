using System.Globalization;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing;

/// <summary>
/// Monta o comando de <b>inserir imagem</b> a partir da caixa que o usuario
/// desenhou e do arquivo que ele escolheu (S14d).
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que isto existe, se o comando ja existe.</b> Por causa de <b>uma</b>
/// coisa: o id. O bloco novo de imagem e <c>p{pagina}/img{n}</c>, e ate a S14d
/// nenhum chamador calculava <c>n</c> — os testes de <see cref="InsertImageCommand"/>
/// passavam <c>1</c> na mao. Duas insercoes na mesma pagina produzem <b>dois
/// objetos com o mesmo id</b>, e o id e a chave do overlay, da selecao e do
/// journal: a partir dali, selecionar um seleciona os dois.
/// </para>
/// <para>
/// <b>E por que a conta nao pode ficar na interface.</b> A regra e
/// "maior <c>img{n}</c> existente + 1", e nao "quantos existem + 1". A diferenca
/// aparece quando um bloco sai da lista no meio do caminho: inserir <c>img1</c>,
/// inserir <c>img2</c>, apagar <c>img1</c> e inserir de novo daria
/// <c>Count + 1 = 2</c> — o id de um bloco que ja existe. Quem conta e o Core,
/// onde ha teste de unidade; o projeto de teste nao referencia
/// <c>PDFStudio.UI</c>, entao uma regra escrita la nasceria sem teste (a
/// armadilha nº 8 da S09).
/// </para>
/// <para>
/// <b>Mesmo desenho de <see cref="TextInsertionPlanner"/>.</b> A S11d fez
/// exatamente esta separacao para o texto (<c>BuildBlock</c> +
/// <c>NextSequence</c>); a imagem segue o mesmo caminho, e nao um paralelo.
/// </para>
/// <para>
/// <b>O comando valida no construtor.</b> Arquivo ausente, JPEG CMYK, JPEG com
/// EXIF orientado, PNG com alfa, caixa sem area: <see cref="InsertImageCommand"/>
/// lanca com o motivo legivel e o bloco <b>nao chega a existir</b>. Quem chama
/// mostra a mensagem — a mesma divisao da S11d.
/// </para>
/// </remarks>
public static class ImageInsertionPlanner
{
    /// <summary>
    /// Proximo numero de sequencia da pagina — <c>maior existente + 1</c>.
    /// </summary>
    /// <remarks>
    /// <b>Varre as duas listas.</b> Os blocos novos vivem em
    /// <see cref="PageModel.InsertedImageObjects"/>, mas o id tambem tem de ser
    /// unico contra as imagens analisadas — uma pagina cujo arquivo viesse com um
    /// id <c>p0/img7</c> (arquivo estranho, ou um golden futuro) nao pode colidir
    /// com uma insercao nova. E o mesmo cuidado que
    /// <c>TextInsertionPlanner.NextSequence</c> toma com <c>new{n}</c>.
    /// </remarks>
    public static int NextSequence(PageModel page)
    {
        ArgumentNullException.ThrowIfNull(page);

        var maior = 0;

        foreach (var id in IdsDaPagina(page))
        {
            var n = SequenceOf(id, page.PageIndex);
            if (n > maior)
            {
                maior = n;
            }
        }

        return maior + 1;
    }

    /// <summary>Id que o proximo bloco novo de imagem vai receber.</summary>
    public static string NextId(PageModel page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return $"p{page.PageIndex}/img{NextSequence(page)}";
    }

    /// <summary>
    /// Monta o comando de insercao, com o id calculado aqui.
    /// </summary>
    /// <param name="page">Pagina que vai receber o bloco.</param>
    /// <param name="box">Caixa desenhada pelo usuario, em pontos da pagina.</param>
    /// <param name="sourceFilePath">Arquivo de imagem escolhido no dialogo.</param>
    /// <exception cref="InvalidOperationException">
    /// O arquivo nao pode ser convertido ou o motor recusou o bloco. A mensagem e
    /// o motivo legivel, o mesmo que a interface deve mostrar.
    /// </exception>
    public static InsertImageCommand BuildCommand(
        PageModel page,
        ModelBounds box,
        string sourceFilePath)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFilePath);

        return new InsertImageCommand(page, box, sourceFilePath, NextSequence(page));
    }

    private static IEnumerable<string?> IdsDaPagina(PageModel page)
    {
        foreach (var imagem in page.ImageObjects)
        {
            yield return imagem.Id;
        }

        foreach (var inserida in page.InsertedImageObjects)
        {
            yield return inserida.Id;
        }
    }

    /// <summary>
    /// Numero de sequencia de um id <c>p{page}/img{n}</c>, ou zero.
    /// </summary>
    /// <remarks>
    /// <b>Formato estrito, cultura invariante.</b> Aceitar qualquer sufixo
    /// numerico faria <c>p0/i12</c> (imagem analisada) contar como sequencia 12 e
    /// pular numeros sem motivo; e usar a cultura da maquina faria
    /// <c>img1.000</c> virar 1000 numa maquina e recusar noutra. O prefixo
    /// <c>i</c> das imagens do arquivo nao casa com <c>img</c>, entao as duas
    /// familias de id ficam separadas de proposito.
    /// </remarks>
    private static int SequenceOf(string? id, int pageIndex)
    {
        if (string.IsNullOrEmpty(id))
        {
            return 0;
        }

        var prefixo = $"p{pageIndex}/img";
        if (!id.StartsWith(prefixo, StringComparison.Ordinal))
        {
            return 0;
        }

        var sufixo = id.AsSpan(prefixo.Length);
        return int.TryParse(sufixo, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0
            ? n
            : 0;
    }
}
