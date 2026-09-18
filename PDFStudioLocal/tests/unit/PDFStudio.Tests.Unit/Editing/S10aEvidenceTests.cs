using System.Globalization;
using System.Text;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Analysis;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// Gera a evidencia da S10a em <c>artifacts/analysis/s10/</c>: o journal com
/// registros validos, o journal recusado por versao e o prompt de recovery.
/// </summary>
/// <remarks>
/// <para>
/// <b>Os tres arquivos saem da execucao, nao do teclado.</b> Um journal
/// escrito a mao no relatorio seria um numero presumido — e a regra da casa e
/// que numero que nao sai da execucao nao vale. O que este teste grava e o que
/// <see cref="EditSession"/> produziu de fato.
/// </para>
/// <para>
/// <b>Cada gravacao vem com assercao.</b> Sem elas isto seria um gerador de
/// arquivo disfarcado de teste: passaria com o journal quebrado. Aqui o
/// journal valido tem de dar 2 registros, o recusado tem de dar
/// <see cref="JournalVersionException"/> com a linha certa, e o prompt de
/// recovery tem de dizer "nao descarte" nos dois.
/// </para>
/// <para>
/// Como <c>artifacts/</c> esta no <c>.gitignore</c>, a evidencia nao e
/// versionada — regenera-se rodando este teste. O que fica versionado sao
/// <see cref="CommandJournalTests"/>, <see cref="EditSessionTests"/> e
/// <see cref="WorkspaceTests"/>, que medem os mesmos fatos.
/// </para>
/// </remarks>
public sealed class S10aEvidenceTests : IDisposable
{
    private readonly string _dir = Path.Combine(AnalysisTestSupport.ArtifactsDirectory, "s10");
    private readonly string _tempRoot;
    private readonly Workspace _workspace;

    public S10aEvidenceTests()
    {
        _tempRoot = Path.Combine(
            Path.GetTempPath(), "PDFStudio.S10aEvidence." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        PDFStudio.Core.AppPaths.EnsureCreated();

        var sample = Path.Combine(_tempRoot, "sample.pdf");
        File.WriteAllText(sample, "%PDF-1.4\nfake\n%%EOF");
        _workspace = Workspace.Create(sample);
    }

    public void Dispose()
    {
        try
        {
            _workspace.Delete();
        }
        catch
        {
            // ignorado
        }

        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // ignorado
        }
    }

    [Fact]
    public void Gerar_Evidencia_JournalValido_Recusado_E_PromptDeRecovery()
    {
        Directory.CreateDirectory(_dir);
        var relatorio = new StringBuilder();

        // -------------------------------------------- A. journal valido ------
        var alvo = new TextObject
        {
            Id = "p0/t0",
            PageIndex = 0,
            OriginalText = string.Empty,
            CurrentText = string.Empty,
        };

        using (var session = new EditSession(_workspace))
        {
            session.Apply(new EditTextCommand(alvo, "Th"));
            session.Apply(new EditTextCommand(alvo, "Thi", committal: true));
        }

        var valido = File.ReadAllText(_workspace.JournalPath);
        var caminhoValido = Path.Combine(_dir, "journal-valido.jsonl");
        File.WriteAllText(caminhoValido, valido);

        // Assercao: sem ela isto seria um gerador de arquivo.
        var lidos = new CommandJournal(_workspace).ReadAll();
        Assert.Equal(2, lidos.Count);
        Assert.Contains("\"version\":1", valido);

        // ------------------------------------------ B. journal recusado ------
        // O mesmo journal, com a versao do SEGUNDO registro subida: e o caso que
        // antes carregava em silencio.
        var linhas = valido.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        linhas[1] = linhas[1].Replace("\"version\":1", "\"version\":2", StringComparison.Ordinal);
        var recusado = string.Join('\n', linhas) + "\n";

        var caminhoRecusado = Path.Combine(_dir, "journal-recusado.jsonl");
        File.WriteAllText(caminhoRecusado, recusado);
        File.WriteAllText(_workspace.JournalPath, recusado);

        var ex = Assert.Throws<JournalVersionException>(
            () => new CommandJournal(_workspace).ReadAll());
        Assert.Equal(2, ex.Linha);
        Assert.Equal(2, ex.Encontrada);
        Assert.Equal(1, ex.Esperada);

        // -------------------------------------- C. prompt de recovery --------
        File.WriteAllText(_workspace.JournalPath, recusado);
        var promptIlegivel = _workspace.PromptRecovery();

        var limpo = Workspace.Create(Path.Combine(_tempRoot, "sample.pdf"));
        var promptVazio = limpo.PromptRecovery();

        Assert.True(promptIlegivel.HaTrabalhoNaoSalvo);
        Assert.False(promptIlegivel.PadraoDescartar);
        Assert.False(promptVazio.HaTrabalhoNaoSalvo);

        // --------------------------------------------------- relatorio -------
        relatorio.AppendLine("S10a — evidencia em disco (gerada por S10aEvidenceTests)");
        relatorio.AppendLine();
        relatorio.AppendLine("A. journal valido (2 comandos reais via EditSession):");
        foreach (var linha in valido.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            relatorio.AppendLine("   " + linha);
        }

        relatorio.AppendLine();
        relatorio.AppendLine("B. journal recusado (versao 2 na linha 2):");
        relatorio.AppendLine("   " + ex.Message);
        relatorio.AppendLine(
            string.Format(
                CultureInfo.InvariantCulture,
                "   linha={0} encontrada={1} esperada={2}",
                ex.Linha, ex.Encontrada, ex.Esperada));
        relatorio.AppendLine();
        relatorio.AppendLine("C. prompt de recovery (armadilha 13):");
        relatorio.AppendLine("   journal vazio    -> " + promptVazio.Motivo);
        relatorio.AppendLine("   journal ilegivel -> " + promptIlegivel.Motivo);
        relatorio.AppendLine(
            string.Format(
                CultureInfo.InvariantCulture,
                "   PadraoDescartar: vazio={0} ilegivel={1} (precisa ser false nos dois)",
                promptVazio.PadraoDescartar, promptIlegivel.PadraoDescartar));
        relatorio.AppendLine();
        relatorio.AppendLine("Como reproduzir:");
        relatorio.AppendLine("  dotnetw test --filter \"FullyQualifiedName~S10aEvidenceTests\"");

        File.WriteAllText(Path.Combine(_dir, "relatorio.txt"), relatorio.ToString());
    }
}
