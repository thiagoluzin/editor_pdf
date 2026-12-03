using System.Text;
using PDFStudio.Core.Editing;
using PDFStudio.Tests.Unit.Analysis;
using PDFStudio.Tests.Unit.Support;
using Xunit;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// S26b — a medida unica de "o gravador incremental aceita este PDF?", que a
/// abertura consulta para oferecer a copia editavel.
/// </summary>
/// <remarks>
/// <para>
/// <b>O que estes testes protegem.</b> Nao e "a mensagem diz ObjStm" — isso os
/// testes do writer ja cobrem. E a <b>coerencia entre a tela e o gravador</b>: a
/// tela pergunta pelo veredito e promete (ou nao) gravacao com base nele; se o
/// veredito divergisse do guard do writer, o app prometeria um Salvar que falha
/// depois do trabalho feito. E exatamente o defeito medido no laudo real.
/// </para>
/// <para>
/// <b>Marcadores por <i>append</i>, de proposito.</b> A varredura do gravador
/// olha o arquivo inteiro em Latin1 (nunca so os dicionarios), entao acrescentar
/// o texto do marcador depois do <c>%%EOF</c> reproduz o caso com um PDF valido
/// na frente — e um PDF valido e o que falta nos testes que so olham a mensagem.
/// </para>
/// </remarks>
public sealed class S26bSuporteDeGravacaoTests
{
    /// <summary>PDF valido, com o marcador acrescentado no fim.</summary>
    private static byte[] ComMarcador(string marcador) =>
        [.. SyntheticPdf.BuildBlankPage(), .. Encoding.Latin1.GetBytes($"\n% {marcador}\n")];

    [Fact]
    public void PdfComum_E_GravavelENaoTemOQuePerguntar()
    {
        var suporte = SuporteDeGravacao.Avaliar(SyntheticPdf.BuildBlankPage());

        Assert.True(suporte.PodeGravar);
        Assert.Equal(RecusaDeGravacao.Nenhuma, suporte.Recusa);
        Assert.False(suporte.TemCopiaEditavel);
        Assert.Null(suporte.PerguntaDeCopiaEditavel("qualquer.pdf"));
    }

    /// <summary>
    /// Cada marcador vira um motivo com nome — e so tres deles o qpdf resolve.
    /// </summary>
    /// <remarks>
    /// <b>As duas formas de escrita contam.</b> Os PDFs reais escrevem
    /// <c>/Type /ObjStm</c> e <c>/Type/ObjStm</c> conforme o produtor (com ou sem
    /// espaco); a varredura aceita as duas desde a S12, e uma teoria que so
    /// testasse a forma com espaco deixaria a outra cair sem ninguem notar.
    /// </remarks>
    [Theory]
    [InlineData("/Type /ObjStm", RecusaDeGravacao.ObjetosComprimidos, true)]
    [InlineData("/Type/ObjStm", RecusaDeGravacao.ObjetosComprimidos, true)]
    [InlineData("/Type /XRef", RecusaDeGravacao.XRefStream, true)]
    [InlineData("/Type/XRef", RecusaDeGravacao.XRefStream, true)]
    [InlineData("/Linearized", RecusaDeGravacao.Linearizado, true)]
    [InlineData("/Encrypt 6 0 R", RecusaDeGravacao.Criptografado, false)]
    public void Marcador_DefineORotuloESeHaCopiaEditavel(
        string marcador, RecusaDeGravacao esperada, bool temCopia)
    {
        var suporte = SuporteDeGravacao.Avaliar(ComMarcador(marcador));

        Assert.False(suporte.PodeGravar);
        Assert.Equal(esperada, suporte.Recusa);
        Assert.Equal(temCopia, suporte.TemCopiaEditavel);
        Assert.False(string.IsNullOrWhiteSpace(suporte.Rotulo));
        Assert.False(string.IsNullOrWhiteSpace(suporte.Mensagem));

        // Criptografado tem caminho proprio (o fluxo de senha da S25) e assinado
        // exige decisao do usuario: para os dois, a oferta de copia seria um
        // convite a contornar a decisao em vez de tomar ela.
        if (temCopia)
        {
            var pergunta = suporte.PerguntaDeCopiaEditavel("laudo.pdf");
            Assert.NotNull(pergunta);
            Assert.Contains("laudo.pdf", pergunta, StringComparison.Ordinal);
            Assert.Contains("NAO e alterado", pergunta, StringComparison.Ordinal);
        }
        else
        {
            Assert.Null(suporte.PerguntaDeCopiaEditavel("laudo.pdf"));
        }
    }

    [Fact]
    public void SignatureMustBelongToCurrentRevisionBeforeNormalizationIsOffered()
    {
        Assert.True(SuporteDeGravacao.Avaliar(ComMarcador("/Type/Sig /Type /Sig")).PodeGravar);
        var signed = SyntheticPdf.BuildSignedPage();
        Assert.Equal(RecusaDeGravacao.Assinado, SuporteDeGravacao.Avaliar(signed).Recusa);
        byte[] packed = [.. signed, .. "\n% /Type /ObjStm\n"u8];
        Assert.False(SuporteDeGravacao.Avaliar(packed).TemCopiaEditavel);
        Assert.Equal(RecusaDeGravacao.ObjetosComprimidos,
            SuporteDeGravacao.Avaliar(packed, permitirPerdaDeAssinatura: true).Recusa);
    }

    /// <summary>
    /// A prioridade entre marcadores: criptografia primeiro, e o resto na ordem
    /// da gravidade.
    /// </summary>
    /// <remarks>
    /// <b>Um arquivo pode ter mais de um marcador</b> (o caso real do corpus do
    /// Word: objetos comprimidos <i>e</i> xref stream). Qual motivo aparece na
    /// tela nao pode depender da ordem das linhas no arquivo.
    /// </remarks>
    [Fact]
    public void MaisDeUmMarcador_OCriptografadoVence()
    {
        var suporte = SuporteDeGravacao.Avaliar(
            ComMarcador("/Type /ObjStm /Type /XRef /Encrypt 6 0 R"));

        Assert.Equal(RecusaDeGravacao.Criptografado, suporte.Recusa);
    }

    /// <summary>
    /// <b>Armadilha que nao pode voltar:</b> uma segunda lista de marcadores no
    /// gravador.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Na S12 a varredura e as mensagens moravam dentro do
    /// <see cref="IncrementalPatchWriter"/>. A S26b precisou da mesma medida na
    /// abertura; a alternativa seria copiar a lista — e duas listas divergem no
    /// primeiro marcador novo, com a tela prometendo um Salvar que o writer
    /// recusa. O marcador passa a existir <b>em um arquivo so</b>, e este teste
    /// le o codigo-fonte para provar isso (mesmo metodo do
    /// <c>OverlaySourceInvariantTests</c>).
    /// </para>
    /// <para>
    /// <b>Comentarios saem antes da varredura.</b> Os dois arquivos explicam a
    /// delegacao por escrito — citando o marcador — e sem o corte o teste
    /// reprovaria a propria documentacao.
    /// </para>
    /// </remarks>
    [Fact]
    public void Marcadores_ExistemSoNaMedidaUnica()
    {
        string[] marcadores = ["/Type/ObjStm", "/Type /ObjStm", "/Type/XRef", "/Type /XRef", "/Linearized"];

        var medida = SemComentarios(LerFonte("src/PDFStudio.Core/Editing/SuporteDeGravacao.cs"));
        var writer = SemComentarios(LerFonte("src/PDFStudio.Core/Editing/IncrementalPatchWriter.cs"));

        // Guarda de vacuidade: se o corte de comentarios apagasse o arquivo, as
        // assercoes abaixo passariam sozinhas.
        Assert.Contains("RecusaDeGravacao", medida, StringComparison.Ordinal);
        Assert.Contains("RejectUnsupportedFeatures", writer, StringComparison.Ordinal);

        foreach (var marcador in marcadores)
        {
            Assert.Contains(marcador, medida, StringComparison.Ordinal);
            Assert.DoesNotContain(marcador, writer, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// O writer <b>delega</b>: a recusa dele e o veredito da medida unica,
    /// literalmente.
    /// </summary>
    [Fact]
    public void Gravador_UsaAVarreduraDaMedidaUnica()
    {
        var writer = SemComentarios(LerFonte("src/PDFStudio.Core/Editing/IncrementalPatchWriter.cs"));

        Assert.Contains("SuporteDeGravacao.Avaliar(bytes.Stream, permitirPerdaDeAssinatura)", writer, StringComparison.Ordinal);
        Assert.Contains("NotSupportedException(suporte.Mensagem)", writer, StringComparison.Ordinal);
    }

    private static string LerFonte(string relativo) => File.ReadAllText(
        Path.Combine(AnalysisTestSupport.RepoRoot, relativo.Replace('/', Path.DirectorySeparatorChar)));

    /// <summary>Remove comentarios de bloco e de linha para a varredura nao ler prosa.</summary>
    private static string SemComentarios(string fonte)
    {
        var semBlocos = System.Text.RegularExpressions.Regex.Replace(
            fonte, @"/\*.*?\*/", " ", System.Text.RegularExpressions.RegexOptions.Singleline);

        var linhas = new StringBuilder(semBlocos.Length);
        foreach (var linha in semBlocos.Split('\n'))
        {
            var podada = linha.TrimStart();
            if (podada.StartsWith("//", StringComparison.Ordinal)
                || podada.StartsWith("*", StringComparison.Ordinal))
            {
                continue;
            }

            linhas.Append(linha).Append('\n');
        }

        return linhas.ToString();
    }
}
