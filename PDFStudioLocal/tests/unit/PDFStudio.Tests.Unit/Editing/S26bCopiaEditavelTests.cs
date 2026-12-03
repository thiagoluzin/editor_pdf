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
/// S26b — o preparo da copia editavel: onde ela nasce, o que acontece quando o
/// preparo falha, e a prova de ponta a ponta com o qpdf da arvore.
/// </summary>
/// <remarks>
/// <para>
/// <b>A prova que fecha a sessao e uma so:</b> um PDF com objetos comprimidos,
/// <i>gerado pelo proprio qpdf</i> (produtor real, e nao bytes sinteticos),
/// vira uma copia na qual o gravador incremental <b>salva uma edicao de texto</b>
/// — e o comprimido original continua byte a byte como estava. "O qpdf saiu com
/// zero" nao prova nada disso: um arquivo sem o marcador mas com o mapa de
/// objetos quebrado passaria por essa assercao e falharia no primeiro Save do
/// usuario.
/// </para>
/// <para>
/// <b>Os falsos cobrem o que a maquina cheia nao mostra.</b> qpdf ausente e qpdf
/// que "da certo" sem resolver sao os dois caminhos que so aparecem longe do
/// desenvolvimento (maquina limpa sem <c>native/</c>) — e o segundo e o mais
/// perigoso, porque entregaria uma copia na qual o usuario ja teria editado.
/// </para>
/// </remarks>
public sealed class S26bCopiaEditavelTests
{
    /// <summary>Fact que so roda com o qpdf da arvore; sem ele, SKIP visivel.</summary>
    /// <remarks>
    /// Mesmo padrao do <c>QpdfRequiredFact</c> da S11d (e do S27): o skip
    /// <b>aparece</b> na saida do runner em vez de virar verde por vacuidade.
    /// </remarks>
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

    // ------------------------------------------------------------- nomes ----

    /// <summary>A copia nasce ao lado do original, com o sufixo <c>-editavel</c>.</summary>
    /// <remarks>
    /// <b>Ao lado, e nao no temporario, por causa do Ctrl+S.</b> Quem edita a
    /// copia salva nela; um arquivo no temporario do sistema desapareceria sem o
    /// usuario ter escolhido isso.
    /// </remarks>
    [Fact]
    public void NomeDaCopia_FicaAoLadoDoOriginal()
    {
        var destino = EditableCopyPreparer.SugerirDestino(
            @"C:\Users\PC\Documents\laudo.pdf", _ => false);

        Assert.Equal(@"C:\Users\PC\Documents\laudo-editavel.pdf", destino);
    }

    /// <summary>
    /// Nome ja tomado: sufixo numerado. <b>Nunca</b> sobrescreve.
    /// </summary>
    /// <remarks>
    /// O arquivo ao lado pode ser trabalho do usuario (a propria copia da sessao
    /// anterior, ja editada). Reaproveitar ou sobrescrever apagaria trabalho sem
    /// perguntar; o custo de nao sobrescrever e um nome a mais na pasta.
    /// </remarks>
    [Theory]
    [InlineData(0, "laudo-editavel.pdf")]
    [InlineData(1, "laudo-editavel-2.pdf")]
    [InlineData(2, "laudo-editavel-3.pdf")]
    [InlineData(3, "laudo-editavel-4.pdf")]
    public void NomeDaCopia_NaoSobrescreve(int jaExistentes, string esperado) =>
        Assert.Equal(
            Path.Combine(@"C:\docs", esperado),
            EditableCopyPreparer.SugerirDestino(
                @"C:\docs\laudo.pdf", _ => jaExistentes-- > 0));

    /// <summary>
    /// Pasta tomada demais para insistir: a copia vai para o temporario da
    /// sessao, e nao para um laco infinito de nomes.
    /// </summary>
    [Fact]
    public void NomeDaCopia_ComAPastaTomada_VaiParaOTemporario()
    {
        var destino = EditableCopyPreparer.SugerirDestino(@"C:\docs\laudo.pdf", _ => true);

        // Pasta do proprio aplicativo, dentro do temporario do usuario, com o
        // nome do original no arquivo (o hash do caminho entra como sufixo).
        Assert.Equal(
            Path.Combine(Path.GetTempPath(), "PDFStudioLocal", "editavel"),
            Path.GetDirectoryName(destino));
        Assert.Contains("laudo-", Path.GetFileName(destino), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------ falsos ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreparingAnotherCopyNeverReplacesChangesPublishedByAnotherWindow(bool temporary)
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-copias-");
        string? first = null, second = null;
        try
        {
            var name = temporary ? folder.Name : "laudo";
            var source = Path.Combine(folder.FullName, name + ".pdf");
            var sample = AnalysisTestSupport.CorpusPath("sample-01-texto-1pagina.pdf");
            File.Copy(sample, source);
            if (temporary)
                for (int n = 1; n <= 50; n++)
                    File.WriteAllText(Path.Combine(folder.FullName, n == 1 ? $"{name}-editavel.pdf" : $"{name}-editavel-{n}.pdf"), "ocupado");
            int calls = 0;
            var tool = new QpdfFalso("qpdf.exe", (_, staged) =>
            {
                // Another editor publishes its result after this window has chosen a name.
                if (!temporary && calls++ == 0)
                    File.WriteAllText(Path.Combine(folder.FullName, "laudo-editavel.pdf"), "trabalho da outra janela");
                File.Copy(sample, staged, true);
                return new QpdfResult(0, "", "", "qpdf");
            });
            var preparer = new EditableCopyPreparer(tool);
            var a = preparer.Preparar(source);
            Assert.True(a.Preparada, a.Motivo);
            first = a.Caminho;
            if (!temporary) Assert.Equal("trabalho da outra janela", File.ReadAllText(Path.Combine(folder.FullName, "laudo-editavel.pdf")));
            File.WriteAllText(first, "minha edição salva");
            var b = preparer.Preparar(source);
            Assert.True(b.Preparada, b.Motivo);
            second = b.Caminho;
            Assert.Equal("minha edição salva", File.ReadAllText(first));
            Assert.NotEqual(first, second);
            Assert.Equal(File.ReadAllBytes(sample), File.ReadAllBytes(second));
            Assert.Equal(File.ReadAllBytes(sample), File.ReadAllBytes(source));
        }
        finally
        {
            if (first is not null) File.Delete(first);
            if (second is not null) File.Delete(second);
            folder.Delete(true);
        }
    }

    [Fact]
    public void SemQpdf_FalhaComMotivoLegivelENaoCriaNada()
    {
        var pasta = Directory.CreateTempSubdirectory("s26b-fake-");
        try
        {
            var original = Path.Combine(pasta.FullName, "comprimido.pdf");
            File.WriteAllBytes(original, PdfComMarcador("/Type /ObjStm"));
            var antes = File.ReadAllBytes(original);

            var resultado = new EditableCopyPreparer(new QpdfFalso(null)).Preparar(original);

            Assert.False(resultado.Preparada);
            Assert.Contains("qpdf", resultado.Motivo!, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(antes, File.ReadAllBytes(original));
            Assert.Single(Directory.GetFiles(pasta.FullName));
        }
        finally
        {
            pasta.Delete(recursive: true);
        }
    }

    /// <summary>
    /// qpdf que sai com zero e <b>nao</b> resolve: a copia e reconferida e
    /// descartada.
    /// </summary>
    /// <remarks>
    /// <b>O teste que impede a copia-isca.</b> Entregar ao usuario uma copia que
    /// ainda nao grava seria pior do que nao oferecer copia nenhuma: ele editaria
    /// nela para descobrir a recusa no fim, exatamente o defeito que a S26b
    /// existe para remover.
    /// </remarks>
    [Fact]
    public void QpdfQueNaoResolve_DescartaACopiaEDizPorQue()
    {
        var pasta = Directory.CreateTempSubdirectory("s26b-fake-");
        try
        {
            var original = Path.Combine(pasta.FullName, "comprimido.pdf");
            File.WriteAllBytes(original, PdfComMarcador("/Type /ObjStm"));

            // "Copia" que carrega o marcador junto: o caso do qpdf que devolve
            // zero tocando o arquivo errado.
            var resultado = new EditableCopyPreparer(
                new QpdfFalso("qpdf.exe", (origem, destino) =>
                {
                    File.Copy(origem, destino, overwrite: true);
                    return new QpdfResult(0, string.Empty, string.Empty, "qpdf falso");
                })).Preparar(original);

            Assert.False(resultado.Preparada);
            Assert.Contains("/ObjStm", resultado.Motivo!, StringComparison.Ordinal);
            Assert.DoesNotContain(
                Directory.GetFiles(pasta.FullName),
                p => p.EndsWith("-editavel.pdf", StringComparison.Ordinal));
        }
        finally
        {
            pasta.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Erro do qpdf: a mensagem dele chega a tela, e nao um "falhou" generico.
    /// </summary>
    [Fact]
    public void QpdfQueFalha_LevaOMotivoDaFerramentaParaOMotivo()
    {
        var pasta = Directory.CreateTempSubdirectory("s26b-fake-");
        try
        {
            var original = Path.Combine(pasta.FullName, "comprimido.pdf");
            File.WriteAllBytes(original, PdfComMarcador("/Type /ObjStm"));

            var resultado = new EditableCopyPreparer(
                new QpdfFalso("qpdf.exe", (_, _) =>
                    new QpdfResult(2, string.Empty, "qpdf: cannot open input file\n", "qpdf falso")))
                .Preparar(original);

            Assert.False(resultado.Preparada);
            Assert.Contains("cannot open input file", resultado.Motivo!, StringComparison.Ordinal);
        }
        finally
        {
            pasta.Delete(recursive: true);
        }
    }

    // ----------------------------------------------------------- evidencia ----

    /// <summary>
    /// <b>A prova da sessao:</b> o comprimido do qpdf vira copia gravavel, o
    /// gravador salva nela, e o original nao muda.
    /// </summary>
    [QpdfRequiredFact]
    public void Comprimido_ViraCopiaGravavel_EOOriginalNaoMuda()
    {
        var qpdf = new QpdfTool().ExecutablePath!;
        var pasta = Directory.CreateTempSubdirectory("s26b-");
        try
        {
            // 1. O produtor real cria o caso: um PDF com objetos comprimidos.
            var simples = Path.Combine(pasta.FullName, "amostra.pdf");
            File.Copy(
                AnalysisTestSupport.CorpusPath("sample-01-texto-1pagina.pdf"), simples);
            var comprimido = Path.Combine(pasta.FullName, "comprimido.pdf");
            GerarObjetosComprimidos(qpdf, simples, comprimido);

            // O marcador esta no arquivo de verdade (e nao num PDF sintetico).
            var suporte = SuporteDeGravacao.AvaliarArquivo(comprimido);
            Assert.Equal(RecusaDeGravacao.ObjetosComprimidos, suporte.Recusa);
            Assert.True(suporte.TemCopiaEditavel);
            Assert.NotNull(suporte.PerguntaDeCopiaEditavel("comprimido.pdf"));

            // E o gravador recusa esse arquivo — a recusa que a abertura antecipa.
            //    O plano sai da edicao real do modelo; sem ele o Apply recusaria
            //    por argumento, e nao pelo marcador (outro teste, outro erro).
            var plansComprimido = Planos(comprimido);
            Assert.NotEmpty(plansComprimido);
            var recusa = Assert.Throws<NotSupportedException>(
                () => new IncrementalPatchWriter().Apply(comprimido, comprimido, plansComprimido));
            Assert.Contains("ObjStm", recusa.Message, StringComparison.Ordinal);

            var antesDoOriginal = File.ReadAllBytes(comprimido);

            // 2. A copia e preparada, e o preparo ja a confere.
            var preparador = new EditableCopyPreparer(new QpdfTool());
            var resultado = preparador.Preparar(comprimido);

            Assert.True(resultado.Preparada, resultado.Motivo);
            Assert.Equal(
                Path.Combine(pasta.FullName, "comprimido-editavel.pdf"), resultado.Caminho);
            Assert.True(File.Exists(resultado.Caminho));
            Assert.True(SuporteDeGravacao.AvaliarArquivo(resultado.Caminho).PodeGravar);

            // 3. E a copia SALVA: a edicao de texto chega ao arquivo. Este passo e
            //    o que distingue "sem o marcador" de "gravavel de verdade".
            var plans = Planos(resultado.Caminho);
            Assert.NotEmpty(plans);
            new IncrementalPatchWriter().Apply(resultado.Caminho, resultado.Caminho, plans);

            var texto = ExtrairTexto(resultado.Caminho);
            Assert.Contains(MarcadorDeEdicao, texto, StringComparison.Ordinal);

            // 4. O original nao foi tocado por nada disso.
            Assert.Equal(antesDoOriginal, File.ReadAllBytes(comprimido));

            // 5. E a segunda vez nao sobrescreve a primeira copia.
            var segunda = preparador.Preparar(comprimido);
            Assert.True(segunda.Preparada, segunda.Motivo);
            Assert.Equal(
                Path.Combine(pasta.FullName, "comprimido-editavel-2.pdf"), segunda.Caminho);
            Assert.True(File.Exists(resultado.Caminho));

            // 6. O --check do proprio qpdf aprova as duas copias.
            Assert.Equal(0, Checar(qpdf, resultado.Caminho));
            Assert.Equal(0, Checar(qpdf, segunda.Caminho));
        }
        finally
        {
            pasta.Delete(recursive: true);
        }
    }

    // ------------------------------------------------------------- apoio ----

    private const string MarcadorDeEdicao = "S26B EDITAVEL";

    /// <summary>PDF valido com o marcador acrescentado (a varredura olha o arquivo inteiro).</summary>
    private static byte[] PdfComMarcador(string marcador) =>
        [.. SyntheticPdf.BuildBlankPage(), .. Encoding.Latin1.GetBytes($"\n% {marcador}\n")];

    /// <summary>Plano de texto aplicavel: o primeiro objeto Native que o motor aceita editar.</summary>
    /// <remarks>
    /// <b>O plano sai do proprio arquivo</b>, e nao de um id fixo: a copia
    /// preparada pelo qpdf renumera objetos, e um id fixo passaria a apontar para
    /// outro lugar sem o teste perceber.
    /// </remarks>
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

    /// <summary>O produtor real do caso: qpdf escrevendo objetos comprimidos.</summary>
    private static void GerarObjetosComprimidos(string qpdf, string entrada, string saida) =>
        Assert.Equal(0, Rodar(qpdf, ["--object-streams=generate", entrada, saida]));

    private static int Checar(string qpdf, string pdf) => Rodar(qpdf, ["--check", pdf]);

    private static int Rodar(string qpdf, string[] argumentos)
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
        return processo.ExitCode;
    }

    /// <summary>
    /// qpdf de mentira: decide o veredito (e o efeito) sem subprocesso.
    /// </summary>
    /// <remarks>
    /// Implementa so a costura do preparo (<see cref="IEditableCopyTool"/>), e
    /// nao o <see cref="IQpdfTool"/> inteiro: um falso que precisa implementar
    /// merge e split para testar a copia editavel e um falso que mente sobre o
    /// que o teste mede.
    /// </remarks>
    private sealed class QpdfFalso(
        string? executablePath,
        Func<string, string, QpdfResult>? aoDesabilitar = null) : IEditableCopyTool
    {
        public bool IsAvailable => executablePath is not null;

        public QpdfResult DisableObjectStreams(
            string sourcePdf, string outputPdf, CancellationToken cancellationToken = default) =>
            aoDesabilitar?.Invoke(sourcePdf, outputPdf)
            ?? new QpdfResult(0, string.Empty, string.Empty, "qpdf falso");
    }
}
