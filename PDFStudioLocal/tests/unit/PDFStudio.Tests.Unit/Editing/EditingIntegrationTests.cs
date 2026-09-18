using System.Security.Cryptography;
using PDFStudio.Analysis;
using PDFStudio.Core;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Analysis;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// Integracao end-to-end do S10: workspace + pilha + journal sobre PDF real.
/// </summary>
/// <remarks>
/// <para>
/// Cobre o DoD literal: "Editar -> Ctrl+Z -> volta exatamente ao estado
/// anterior", "O arquivo original do usuario NAO e modificado ate o Salvar
/// (teste com hash)" e "Fechar e reabrir oferece recuperar o trabalho nao
/// salvo".
/// </para>
/// <para>
/// O recovery nao re-aplica comandos automaticamente: e o usuario que
/// decide (armadilha 13 — recovery opcional, Nao como default). O teste
/// verifica que apos reabrir o workspace, o journal contem os registros
/// dos comandos aplicados, em ordem, com o hash do source ainda valido.
/// </para>
/// </remarks>
public sealed class EditingIntegrationTests : IDisposable
{
    private const string RealPdf = "real-02-word.pdf";

    private readonly string _tempRoot;
    private readonly string _originalCopy;
    private readonly string _originalOriginal;

    public EditingIntegrationTests()
    {
        _tempRoot = Path.Combine(
            Path.GetTempPath(), "PDFStudio.EditingIntegration." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        AppPaths.EnsureCreated();

        var corpusPath = AnalysisTestSupport.CorpusPath(RealPdf);
        _originalOriginal = corpusPath;
        _originalCopy = Path.Combine(_tempRoot, "original.pdf");
        File.Copy(corpusPath, _originalCopy, overwrite: false);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); }
        catch { /* ignore */ }
    }

    [Fact]
    public void DoD_Original_NuncaModificadoAteSalvar()
    {
        var beforeHash = ComputeSha256(_originalOriginal);

        using (var session = OpenSession(_originalCopy, out var workspace))
        {
            var target = session.Document.GetText(0, 0);
            var originalText = target.CurrentText;
            Assert.False(string.IsNullOrWhiteSpace(originalText));

            session.Stack.Push(new EditTextCommand(target, "TEXTO EDITADO"));
            session.Journal.Close();

            // Hash do original NAO mudou.
            Assert.Equal(beforeHash, ComputeSha256(_originalOriginal));
            // Hash do originalCopy NAO mudou.
            Assert.Equal(beforeHash, ComputeSha256(_originalCopy));
        }
    }

    [Fact]
    public void DoD_EditarDepoisCtrlZ_VoltaExatamente()
    {
        using var session = OpenSession(_originalCopy, out _);
        var target = session.Document.GetText(0, 0);
        var original = target.CurrentText;

        session.Stack.Push(new EditTextCommand(target, "EDITADO"));
        Assert.Equal("EDITADO", target.CurrentText);

        session.Stack.Undo();
        Assert.Equal(original, target.CurrentText);
    }

    [Fact]
    public void DoD_Reabrir_OfereceRecuperar_ComHashValido()
    {
        var workspacePath = default(string);
        var session = OpenSession(_originalCopy, out var ws);
        session.KeepWorkspace(); // recovery test: workspace permanece
        var arquivos = Directory.GetFiles(ws.Path);
        Assert.True(File.Exists(Path.Combine(ws.Path, "manifest.json")),
            $"apos Create: manifest esperado em {ws.Path}; arquivos=" + string.Join(",", arquivos));
        try
        {
            workspacePath = ws.Path;
            var target = session.Document.GetText(0, 0);
            session.Apply(new EditTextCommand(target, "primeira mudanca"));
            session.Apply(new EditTextCommand(target, "segunda mudanca"));
            session.Journal.Close();
        }
        finally
        {
            session.Dispose();
        }

        // Recovery: re-abrir o workspace, conferir hash e journal.
        // O cleanup do workspace so acontece DEPOIS — senao o Open nao acha o
        // manifest e a recuperacao falha (achado falso).
        try
        {
            Assert.True(workspacePath != null && File.Exists(Path.Combine(workspacePath, "manifest.json")),
                $"manifest esperado em {workspacePath}");
            var recovery = Workspace.Open(workspacePath!);
            Assert.Equal(WorkspaceRecoveryStatus.Ok, recovery.Status);
            Assert.True(recovery.Workspace!.SourceMatches());

            var records = new CommandJournal(recovery.Workspace).ReadAll();
            Assert.Equal(2, records.Count);
            Assert.Equal(typeof(EditTextCommand).FullName, records[0].Type);
        }
        finally
        {
            // Limpa o workspace manualmente apos o teste.
            try { if (workspacePath != null && Directory.Exists(workspacePath)) Directory.Delete(workspacePath, recursive: true); }
            catch { /* ignore */ }
        }
    }

    [Fact]
    public void DoD_1000Comandos_SemDegradacao()
    {
        using var session = OpenSession(_originalCopy, out _);
        var page = session.Document;
        var target = page.GetText(0, 0);

        // Tres medidas de cada tamanho, e vale o MENOR tempo. Com uma medida
        // so, uma interrupcao do escalonador vira "regressao": o harness de
        // mutacao roda esta suite logo depois de 10 builds, e foi exatamente
        // ahi que este teste falhou duas vezes (e passou em todas asexecucoes
        // isoladas). O minimo e o que mais se aproxima do custo real.
        //
        // 200 e 2000 (e nao 100 e 1000) porque a referencia e o denominador:
        // quanto menor ela for, mais o ruido domina a razao.
        var referencia = MelhorDe(3, 200, target);
        var medida = MelhorDe(3, 2000, target);

        // O teto ABSOLUTO (30 s) media a MAQUINA, nao o codigo: contra os ~20 ms
        // reais era uma folga de 1500x, que nenhuma regressao plausivel
        // atravessa — o teste passava numa maquina lenta e numa rapida pela
        // mesma razao, ou seja, nao media nada.
        //
        // O invariante que sobrevive ao hardware e o de ESCALA: empilhar e O(1)
        // por comando, entao 10x os comandos custam ~10x o tempo. O teto de 30x
        // (= 3x o ideal) absorve ruido de maquina ocupada e ainda pega uma
        // regressao quadratica, que daria ~100x.
        var razao = medida / Math.Max(referencia, 0.0005);
        Assert.True(
            razao <= 30.0,
            $"2000 comandos custaram {razao:0.0}x os 200 de referencia medidos na " +
            "mesma execucao (esperado ~10x).");

        // O DoD literal: 1000 comandos na pilha. Limite alto de proposito — o
        // default de producao e 500 (armadilha 12) e descartaria metade, o que
        // mediria a politica de retencao, nao o custo de empilhar.
        var pilha = new CommandStack(undoLimit: 2000);
        for (var i = 0; i < 1000; i++)
        {
            pilha.Push(new EditTextCommand(target, $"final-{i:D4}", committal: true));
        }

        Assert.Equal(1000, pilha.UndoCount);
    }

    /// <summary>Menor tempo, de <paramref name="vezes"/> rodadas, para empilhar.</summary>
    private static double MelhorDe(int vezes, int quantos, TextObject target)
    {
        var melhor = double.MaxValue;

        for (var v = 0; v < vezes; v++)
        {
            // Pilha nova por rodada: o limite de undo (armadilha 12) nao pode
            // entrar na conta — descartar a entrada mais antiga tambem custa.
            var stack = new CommandStack(undoLimit: quantos + 1);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (var i = 0; i < quantos; i++)
            {
                stack.Push(new EditTextCommand(target, $"t-{v}-{i}", committal: true));
            }

            sw.Stop();
            melhor = Math.Min(melhor, sw.Elapsed.TotalMilliseconds);
        }

        return melhor;
    }

    /// <summary>
    /// Sessao de teste: a composicao pilha + journal vem de
    /// <see cref="EditSession"/> (producao), nao de uma copia aqui dentro.
    /// </summary>
    /// <remarks>
    /// <b>Por que delegar (S10a, R5).</b> A ordem "journal DEPOIS do Execute"
    /// era a unica regra da armadilha 5 que existia — e existia <b>só neste
    /// fixture</b>: <see cref="CommandJournal"/> nao tinha nenhum chamador em
    /// producao. Um teste que mede a composicao do proprio fixture prova que o
    /// fixture faz a ordem certa, e nada sobre o produto. A regra foi para
    /// <see cref="EditSession.Apply"/>; este tipo agora so trata do ciclo de
    /// vida do workspace.
    /// </remarks>
    private sealed class Session : IDisposable
    {
        private readonly EditSession _inner;
        private bool ownsWorkspace = true;

        public Session(Workspace workspace, EditableDocument document)
        {
            Document = document;
            _inner = new EditSession(workspace);
        }

        public Workspace Workspace => _inner.Workspace;
        public EditableDocument Document { get; }
        public CommandStack Stack => _inner.Stack;
        public CommandJournal Journal => _inner.Journal;

        public void Apply(ICommand command) => _inner.Apply(command);

        public void Dispose()
        {
            _inner.Dispose();
            if (ownsWorkspace)
            {
                Workspace.Delete();
            }
        }

        public void KeepWorkspace() => ownsWorkspace = false;
    }

    private Session OpenSession(string originalPath, out Workspace workspace)
    {
        workspace = Workspace.Create(originalPath);
        var model = new PdfAnalyzer().Analyze(workspace.WorkspaceSourcePath);
        var doc = new EditableDocument(model.Pages.Select(p => p.TextObjects));
        return new Session(workspace, doc);
    }

    private static string ComputeSha256(string path)
    {
        using var s = File.OpenRead(path);
        var bytes = SHA256.HashData(s);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}