using System.Security.Cryptography;
using PDFStudio.Analysis;
using PDFStudio.Core;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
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

        // Limite padrao (500) descartaria metade dos commits por design
        // (armadilha 12). Aqui medimos degradacao, nao politica de retencao:
        // pilha com limite alto.
        var stack = new CommandStack(undoLimit: 2000);

        var startTicks = Environment.TickCount64;
        for (var i = 0; i < 1000; i++)
        {
            stack.Push(new EditTextCommand(target, $"texto-{i:D4}", committal: true));
        }
        var elapsed = Environment.TickCount64 - startTicks;

        // Sanidade: 1000 commits nao devem demorar mais que 30 segundos em
        // hardware de escritorio comum. Em pratica mede ~20 ms.
        Assert.True(elapsed < 30_000, $"1000 commits levou {elapsed} ms");
        Assert.Equal(1000, stack.UndoCount);
    }

    private sealed class Session : IDisposable
    {
        public Workspace Workspace { get; }
        public EditableDocument Document { get; }
        public CommandStack Stack { get; } = new();
        public CommandJournal Journal { get; }
        private bool ownsWorkspace = true;

        public Session(Workspace workspace, EditableDocument document)
        {
            Workspace = workspace;
            Document = document;
            Journal = new CommandJournal(workspace);
        }

        /// <summary>
        /// Aplica um comando na pilha e o anexa ao journal (atomicamente).
        /// </summary>
        /// <remarks>
        /// O journal grava DEPOIS do Execute (armadilha 5): se a aplicacao
        /// falha, nao ha registro orfao no disco. Esta ordem e a que a S10
        /// exige — nao escreva no journal antes de aplicar.
        /// </remarks>
        public void Apply(ICommand command)
        {
            Stack.Push(command);
            Journal.Append(command.Serialize());
        }

        public void Dispose()
        {
            Journal.Close();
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