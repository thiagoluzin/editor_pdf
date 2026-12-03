using System.Diagnostics;
using System.Text;
using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Analysis;
using PDFStudio.Tests.Unit.Support;
using UglyToad.PdfPig;
using Xunit;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// S28 — o resgate do Salvar: quando o gravador incremental recusa um PDF por
/// marcador que o qpdf resolve (/ObjStm, xref stream, linearizacao), o Salvar
/// normaliza o arquivo num temporario e grava o patch a partir da copia.
/// </summary>
/// <remarks>
/// <para>
/// <b>A prova que fecha a feature e uma so:</b> um PDF com objetos comprimidos
/// (gerado pelo proprio qpdf, produtor real) no qual o <c>Apply</c> direto
/// recusa — a recusa que apareceu TRES vezes no log do usuario em 2026-09-21 —
/// sai do <see cref="GravadorComResgate.Aplicar"/> com a edicao gravada. Nada
/// disso exige reabrir o arquivo nem refazer a edicao: os planos sao os MESMOS
/// (ids estruturais <c>p0/c0</c>) e o writer resolve os numeros de objeto dos
/// bytes que recebe.
/// </para>
/// <para>
/// <b>Os falsos cobrem o que a maquina cheia nao mostra:</b> recusa nao
/// resgatavel (criptografado NAO e resgatado — quem resolve e o fluxo de senha
/// da S25), resgate que falha (a mensagem do qpdf chega ao usuario) e copia que
/// sai sem ficar gravavel (a conferencia apaga o que criou).
/// </para>
/// </remarks>
public sealed class S28CopiaDeGravacaoTests
{
    /// <summary>Fact que so roda com o qpdf da arvore; sem ele, SKIP visivel.</summary>
    public sealed class QpdfRequiredFactAttribute : FactAttribute
    {
        public QpdfRequiredFactAttribute()
        {
            if (!new QpdfTool().IsAvailable)
            {
                Skip = "qpdf ausente: native/qpdf/qpdf.exe (tools/fetch-native.ps1)";
            }
        }
    }

    // ------------------------------------------------------- fato ponta a ponta ----

    /// <summary>
    /// <b>A prova da sessao:</b> o arquivo que o Apply recusa direto sai do
    /// resgate com a edicao gravada, e o original nao muda.
    /// </summary>
    [QpdfRequiredFact]
    public void ObjStm_RecusadoNoApplyDireto_EGravadoPeloResgate()
    {
        var qpdf = new QpdfTool().ExecutablePath!;
        var pasta = Directory.CreateTempSubdirectory("s28-");
        try
        {
            // 1. O produtor real cria o caso: um PDF com objetos comprimidos.
            var simples = Path.Combine(pasta.FullName, "amostra.pdf");
            File.Copy(
                AnalysisTestSupport.CorpusPath("sample-01-texto-1pagina.pdf"), simples);
            var comprimido = Path.Combine(pasta.FullName, "comprimido.pdf");
            Rodar(qpdf, ["--object-streams=generate", simples, comprimido]);

            var plansComprimido = Planos(comprimido);
            Assert.NotEmpty(plansComprimido);

            // 2. O Apply DIRETO recusa — exatamente o que o log do usuario mostra.
            var saida = Path.Combine(pasta.FullName, "editada.pdf");
            var recusa = Assert.Throws<NotSupportedException>(
                () => new IncrementalPatchWriter().Apply(comprimido, saida, plansComprimido));
            Assert.Contains("ObjStm", recusa.Message, StringComparison.Ordinal);

            var antesDoOriginal = File.ReadAllBytes(comprimido);

            // 3. O resgate grava: mesma gravacao, mesmos planos, sem reabrir nada.
            GravadorComResgate.Aplicar(
                comprimido,
                origem => new IncrementalPatchWriter().Apply(origem, saida, plansComprimido));

            Assert.True(File.Exists(saida));
            Assert.Contains(MarcadorDeEdicao, ExtrairTexto(saida), StringComparison.Ordinal);

            // 4. O original nao foi tocado por nada disso.
            Assert.Equal(antesDoOriginal, File.ReadAllBytes(comprimido));
        }
        finally
        {
            pasta.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Caminho feliz sem resgate: o aplicar roda UMA vez, com o caminho original.
    /// </summary>
    [Fact]
    public void ArquivoGravavel_NaoDisparaResgate()
    {
        var pasta = Directory.CreateTempSubdirectory("s28-ok-");
        try
        {
            var gravavel = Path.Combine(pasta.FullName, "gravavel.pdf");
            File.WriteAllBytes(gravavel, SyntheticPdf.BuildBlankPage());

            var caminhos = new List<string>();
            var qpdfFalso = new QpdfFalso(contador: new List<string>());
            GravadorComResgate.Aplicar(
                gravavel,
                origem => caminhos.Add(origem),
                new CopiaDeGravacaoPorQpdf(qpdfFalso));

            var chamada = Assert.Single(caminhos);
            Assert.Equal(Path.GetFullPath(gravavel), Path.GetFullPath(chamada));
            Assert.Empty(qpdfFalso.Chamadas);
        }
        finally
        {
            pasta.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Recusa NAO resgatavel sobe intacta: criptografado tem fluxo proprio (S25)
    /// e o resgate nem chega a chamar o qpdf.
    /// </summary>
    [Fact]
    public void Criptografado_NaoEResgatado()
    {
        var pasta = Directory.CreateTempSubdirectory("s28-enc-");
        try
        {
            var protegido = Path.Combine(pasta.FullName, "protegido.pdf");
            File.WriteAllBytes(protegido, PdfComMarcador("/Encrypt"));

            var qpdfFalso = new QpdfFalso(new List<string>());
            var ex = Assert.Throws<NotSupportedException>(() =>
                GravadorComResgate.Aplicar(
                    protegido,
                    _ => throw new NotSupportedException("PDF criptografado: recusa do gravador."),
                    new CopiaDeGravacaoPorQpdf(qpdfFalso)));

            Assert.Contains("criptografado", ex.Message, StringComparison.Ordinal);
            Assert.Empty(qpdfFalso.Chamadas);
        }
        finally
        {
            pasta.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Resgate que falha: a mensagem original E o motivo do resgate chegam
    /// juntos — o usuario nao fica com um "falhou" sem caminho.
    /// </summary>
    [Fact]
    public void ResgateQueFalha_NaoEscondeNemAMensagemOriginalNemOMotivo()
    {
        var pasta = Directory.CreateTempSubdirectory("s28-falha-");
        try
        {
            var comprimido = Path.Combine(pasta.FullName, "comprimido.pdf");
            File.WriteAllBytes(comprimido, PdfComMarcador("/Type /ObjStm"));

            var qpdfFalso = new QpdfFalso(
                new List<string>(),
                aoDesabilitar: (_, _) => new QpdfResult(
                    2, string.Empty, "qpdf: invalid object stream\n", "qpdf falso"));

            var ex = Assert.Throws<NotSupportedException>(() =>
                GravadorComResgate.Aplicar(
                    comprimido,
                    _ => throw new NotSupportedException("recusa original do gravador"),
                    new CopiaDeGravacaoPorQpdf(qpdfFalso)));

            Assert.Contains("recusa original do gravador", ex.Message, StringComparison.Ordinal);
            Assert.Contains("resgate automatico", ex.Message, StringComparison.Ordinal);
            Assert.Contains("invalid object stream", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            pasta.Delete(recursive: true);
        }
    }

    // ------------------------------------------------- CopiaDeGravacaoPorQpdf ----

    /// <summary>A copia nasce no temporario da sessao e passa na medida do gravador.</summary>
    [Fact]
    public void CopiaFicaNoTemporarioDeGravacao_EConferida()
    {
        var pasta = Directory.CreateTempSubdirectory("s28-copia-");
        try
        {
            var original = Path.Combine(pasta.FullName, "origem.pdf");
            File.WriteAllBytes(original, PdfComMarcador("/Type /ObjStm"));

            // qpdf falso que "funciona": grava um arquivo gravavel no destino.
            var gravavel = SyntheticPdf.BuildBlankPage();
            var preparador = new CopiaDeGravacaoPorQpdf(new QpdfFalso(
                new List<string>(),
                aoDesabilitar: (origem, destino) =>
                {
                    File.WriteAllBytes(destino, gravavel);
                    return new QpdfResult(0, string.Empty, string.Empty, "qpdf falso");
                }));

            using var resultado = preparador.Preparar(original);

            Assert.True(resultado.Preparada, resultado.Motivo);
            Assert.Contains("normalizado.pdf", resultado.Caminho, StringComparison.Ordinal);
            Assert.Contains(
                Path.Combine("PDFStudioLocal", "gravacao"),
                Path.GetFullPath(resultado.Caminho),
                StringComparison.Ordinal);
            Assert.True(SuporteDeGravacao.AvaliarArquivo(resultado.Caminho).PodeGravar);
            using var segunda = preparador.Preparar(original);
            Assert.True(segunda.Preparada, segunda.Motivo);
            Assert.NotEqual(resultado.Caminho, segunda.Caminho);
            resultado.Dispose();
            Assert.False(File.Exists(resultado.Caminho));
            Assert.True(File.Exists(segunda.Caminho));
        }
        finally
        {
            pasta.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Copia que sai SEM ficar gravavel e apagada: entregar um arquivo em que o
    /// patch tambem recusaria seria pior que falhar (o usuario ja editou).
    /// </summary>
    [Fact]
    public void CopiaNaoGravavel_EApagadaEDevolveMotivo()
    {
        var pasta = Directory.CreateTempSubdirectory("s28-ruim-");
        try
        {
            var original = Path.Combine(pasta.FullName, "origem.pdf");
            File.WriteAllBytes(original, PdfComMarcador("/Type /ObjStm"));

            string? tentativa = null;
            // qpdf falso que NAO resolve: copia o comprimido como estava.
            var preparador = new CopiaDeGravacaoPorQpdf(new QpdfFalso(
                new List<string>(),
                aoDesabilitar: (origem, destino) =>
                {
                    File.Copy(origem, destino, overwrite: true);
                    tentativa = destino;
                    return new QpdfResult(0, string.Empty, string.Empty, "qpdf falso");
                }));

            var resultado = preparador.Preparar(original);

            Assert.False(resultado.Preparada);
            Assert.Contains("ainda nao e gravavel", resultado.Motivo!, StringComparison.Ordinal);

            // O temporario da copia reprovada nao fica no disco.
            Assert.NotNull(tentativa);
            Assert.False(File.Exists(tentativa));
        }
        finally
        {
            pasta.Delete(recursive: true);
        }
    }

    /// <summary>Sem qpdf: motivo legivel, nao excecao de DLL sumida.</summary>
    [Fact]
    public void QpdfAusente_RecusaComMotivoLegivel()
    {
        var pasta = Directory.CreateTempSubdirectory("s28-semqpdf-");
        try
        {
            var original = Path.Combine(pasta.FullName, "origem.pdf");
            File.WriteAllBytes(original, PdfComMarcador("/Type /ObjStm"));

            var resultado = new CopiaDeGravacaoPorQpdf(
                    new QpdfFalso(new List<string>(), disponivel: false))
                .Preparar(original);

            Assert.False(resultado.Preparada);
            Assert.Contains("qpdf", resultado.Motivo!, StringComparison.Ordinal);
        }
        finally
        {
            pasta.Delete(recursive: true);
        }
    }

    // ------------------------------------------------------------------ apoio ----

    private const string MarcadorDeEdicao = "S28 RESGATE";

    /// <summary>PDF valido com o marcador acrescentado (a varredura olha o arquivo inteiro).</summary>
    private static byte[] PdfComMarcador(string marcador) =>
        [.. SyntheticPdf.BuildBlankPage(), .. Encoding.Latin1.GetBytes($"\n% {marcador}\n")];

    /// <summary>
    /// Plano de texto aplicavel: o primeiro objeto Native que o motor aceita
    /// editar — o mesmo padrao dos testes da S26b (o plano sai do proprio
    /// arquivo, e nao de um id fixo).
    /// </summary>
    private static IReadOnlyList<TextEditPlan> Planos(string pdf)
    {
        var model = new PdfAnalyzer().Analyze(pdf);
        var engine = new TextEngine();

        foreach (var pagina in model.Pages)
        {
            foreach (var objeto in pagina.TextObjects)
            {
                if (objeto.IsReliable
                    && objeto.EditCapability == EditCapability.Native
                    && engine.Edit(objeto, MarcadorDeEdicao).CanApply)
                {
                    objeto.CurrentText = MarcadorDeEdicao;
                    return EditPlanBuilder.CollectDirtyPlans(model.Pages, engine);
                }
            }
        }

        return [];
    }

    private static string ExtrairTexto(string path)
    {
        using var doc = PdfDocument.Open(path);
        return string.Join(" ", doc.GetPages().SelectMany(p => p.GetWords()).Select(w => w.Text));
    }

    private static void Rodar(string qpdf, string[] argumentos)
    {
        var psi = new ProcessStartInfo
        {
            FileName = qpdf,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (var argumento in argumentos)
        {
            psi.ArgumentList.Add(argumento);
        }

        using var processo = Process.Start(psi)!;
        processo.StandardOutput.ReadToEnd();
        processo.StandardError.ReadToEnd();
        processo.WaitForExit(60_000);
        Assert.Equal(0, processo.ExitCode);
    }

    /// <summary>
    /// qpdf de mentira: decide o veredito (e o efeito) sem subprocesso, e
    /// registra as chamadas para os testes provarem QUEM foi chamado.
    /// </summary>
    private sealed class QpdfFalso(
        List<string> contador,
        Func<string, string, QpdfResult>? aoDesabilitar = null,
        bool disponivel = true) : IEditableCopyTool
    {
        public List<string> Chamadas => contador;

        public bool IsAvailable => disponivel;

        public QpdfResult DisableObjectStreams(
            string sourcePdf, string outputPdf, CancellationToken cancellationToken = default)
        {
            contador.Add(outputPdf);
            return aoDesabilitar?.Invoke(sourcePdf, outputPdf)
                ?? new QpdfResult(0, string.Empty, string.Empty, "qpdf falso");
        }
    }
}
