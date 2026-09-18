using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// A ordem "journal DEPOIS do Execute" (armadilha 5), medida no journal.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que uma classe nova.</b> Antes da S10a nao havia como medir isto:
/// <see cref="CommandJournal"/> nao tinha nenhum chamador em producao, e a
/// unica composicao <c>Push</c> + <c>Append</c> vivia dentro de um fixture de
/// teste. Medir o fixture mediria o teste, nao o produto.
/// </para>
/// <para>
/// <b>O par recusa/controle e obrigatorio aqui.</b> "Journal vazio depois de
/// uma falha" tambem e o resultado de um journal que <b>nunca</b> escreve —
/// por isso o primeiro teste exige que o caminho normal grave, e o segundo que
/// a falha nao grave. So o segundo deixaria passar um <c>Apply</c> que nao
/// anexa nada.
/// </para>
/// </remarks>
public sealed class EditSessionTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly Workspace _workspace;

    public EditSessionTests()
    {
        _tempRoot = Path.Combine(
            Path.GetTempPath(), "PDFStudio.EditSessionTests." + Guid.NewGuid().ToString("N"));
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
            // ignorado: cleanup nao pode falhar o teste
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
    public void Apply_ComandoAplicado_GravaNoJournal()
    {
        using var session = new EditSession(_workspace);
        var alvo = Texto("p0/t0", "");

        session.Apply(new EditTextCommand(alvo, "a"));

        Assert.Equal(1, session.UndoCount);
        session.Journal.Close();

        // Controle positivo: o caminho normal TEM de gravar. Sem isto, o teste
        // da falha passaria com um Apply que nao anexa nada.
        Assert.Single(new CommandJournal(_workspace).ReadAll());
    }

    [Fact]
    public void Apply_ExecuteQueLanca_NaoGravaNoJournal()
    {
        using var session = new EditSession(_workspace);

        Assert.Throws<InvalidOperationException>(
            () => session.Apply(new ComandoQueFalha()));

        // A armadilha 5 medida no JOURNAL, nao so na pilha: nenhum registro de
        // um comando que nao foi aplicado.
        Assert.Equal(0, session.UndoCount);
        session.Journal.Close();

        Assert.Empty(new CommandJournal(_workspace).ReadAll());
    }

    [Fact]
    public void Apply_ExecuteQueLanca_NaoCriaLinhaParcialNoDisco()
    {
        using var session = new EditSession(_workspace);

        Assert.Throws<InvalidOperationException>(() => session.Apply(new ComandoQueFalha()));
        session.Journal.Close();

        // O append e a ultima coisa do Apply: se o Execute lanca, o writer nem
        // chega a ser aberto, e o arquivo nao nasce.
        Assert.False(
            File.Exists(Path.Combine(_workspace.Path, "edits.jsonl")),
            "um comando que nao foi aplicado nao pode ter criado o journal.");
    }

    private static TextObject Texto(string id, string texto) => new()
    {
        Id = id,
        PageIndex = 0,
        OriginalText = texto,
        CurrentText = texto,
    };

    /// <summary>Comando cujo <c>Execute</c> sempre lanca.</summary>
    private sealed class ComandoQueFalha : ICommand
    {
        public string Description => "falha sempre";

        public void Execute() => throw new InvalidOperationException("boom");

        public void Undo()
        {
        }

        public CommandRecord Serialize() => new(
            CommandJournal.FormatVersion, "0", "ComandoQueFalha", "", "{}");
    }
}
