using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;
using PDFStudio.Storage;
using PDFStudio.Tests.Unit.Analysis;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.Unit.Editing;

public sealed class Fase1SessionTests
{
    [Fact]
    public void CommandStack_MarkSavedAndCoalesceBarrier_TracksDirtyAcrossUndoRedo()
    {
        var page = EmptyPage(0);
        var target = Text("t1", "Inicio");
        var stack = new CommandStack();

        Assert.False(stack.IsDirtySinceSave);

        stack.Push(new EditTextCommand(target, "Inicio A"));
        Assert.True(stack.IsDirtySinceSave);

        stack.MarkSaved();
        Assert.False(stack.IsDirtySinceSave);
        Assert.Equal(1, stack.UndoCount);

        // Digitacao apos Save nao pode coalescer com a entrada pre-Save.
        stack.Push(new EditTextCommand(target, "Inicio AB"));
        Assert.Equal(2, stack.UndoCount);
        Assert.True(stack.IsDirtySinceSave);

        Assert.True(stack.Undo());
        Assert.Equal("Inicio A", target.CurrentText);
        Assert.False(stack.IsDirtySinceSave);

        // Desfazer antes do checkpoint de Save volta a ficar sujo.
        Assert.True(stack.Undo());
        Assert.Equal("Inicio", target.CurrentText);
        Assert.True(stack.IsDirtySinceSave);

        // Novo ramo invalida o checkpoint salvo anterior.
        stack.Push(new EditTextCommand(target, "Outro ramo"));
        Assert.True(stack.Undo());
        Assert.True(stack.IsDirtySinceSave);
        Assert.NotNull(page);
    }

    [Fact]
    public void PdfDocumentSession_MaterializesWorkingRevisionWithoutTouchingOriginal()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-f1-session-").FullName;
        try
        {
            var source = Path.Combine(dir, "original.pdf");
            File.Copy(AnalysisTestSupport.CorpusPath("sample-01-texto-1pagina.pdf"), source);
            var originalSha = SHA256.HashData(File.ReadAllBytes(source));

            var analyzer = new PdfAnalyzer();
            var model = analyzer.Analyze(source);
            var block = InsertTextCommand.NewBlock(
                0, new ModelBounds(60, 220, 220, 32), "PREVIA AO VIVO", "Arial", 12, ModelColor.Black);

            using var session = new PdfDocumentSession(source, source);
            session.ActiveSegment.Model = model;
            session.ActiveStack.Push(new InsertTextCommand(model.Pages[0], block, new TextEngine()));

            var plans = EditPlanBuilder.CollectDirtyPlans(model.Pages, new TextEngine());
            var previewPath = session.MaterializeWorkingRevision(plans);

            Assert.NotEqual(source, previewPath);
            Assert.True(File.Exists(previewPath));
            Assert.Equal(originalSha, SHA256.HashData(File.ReadAllBytes(source)));

            using (var doc = PdfDocument.Open(previewPath))
            {
                Assert.Contains("PREVIA AO VIVO", doc.GetPage(1).Text);
            }

            // Sem planos sujos, retorna o baseline limpo sem alteracao.
            var resetPath = session.MaterializeWorkingRevision([]);
            Assert.Equal(session.ActiveBaselinePath, resetPath);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void PdfDocumentSession_ContinuousUndoRedoAcrossMultipleSaves()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-f1-multisave-").FullName;
        try
        {
            var rev0 = Path.Combine(dir, "doc.pdf");
            var rev1 = Path.Combine(dir, "doc_save1.pdf");
            var rev2 = Path.Combine(dir, "doc_save2.pdf");
            File.Copy(AnalysisTestSupport.CorpusPath("sample-01-texto-1pagina.pdf"), rev0);
            File.Copy(rev0, rev1);
            File.Copy(rev0, rev2);

            var t0 = Text("t0", "V0");
            var m0 = ModelWith(t0);
            using var session = new PdfDocumentSession(rev0, rev0);
            session.ActiveSegment.Model = m0;

            session.ActiveStack.Push(new EditTextCommand(t0, "V1", committal: true));
            Assert.True(session.CanUndo);
            Assert.True(session.IsDirtyRelativeToDisk);

            // Save #1
            session.CommitSaveCheckpoint(rev1, rev0, m0, null);
            var t1 = Text("t0", "V1");
            var m1 = ModelWith(t1);
            session.ActiveSegment.Model = m1;
            Assert.False(session.IsDirtyRelativeToDisk);
            Assert.True(session.CanUndo);

            session.ActiveStack.Push(new EditTextCommand(t1, "V2", committal: true));
            Assert.True(session.IsDirtyRelativeToDisk);

            // Save #2
            session.CommitSaveCheckpoint(rev2, rev0, m1, null);
            Assert.False(session.IsDirtyRelativeToDisk);
            Assert.True(session.CanUndo);

            // Undo #1 -> volta para seg1 (antes do Save #2)
            var s1 = session.Undo();
            Assert.True(s1.Executed);
            Assert.True(s1.SwitchedSegment);
            Assert.Equal("V1", t1.CurrentText);
            Assert.True(session.IsDirtyRelativeToDisk);

            // Undo #2 -> volta para seg0 (antes do Save #1)
            var s2 = session.Undo();
            Assert.True(s2.Executed);
            Assert.True(s2.SwitchedSegment);
            Assert.Equal("V0", t0.CurrentText);
            Assert.True(session.IsDirtyRelativeToDisk);
            Assert.False(session.CanUndo);

            // Redo #1 e Redo #2 retornam ao estado salvo em disco (seg2).
            var r1 = session.Redo();
            Assert.True(r1.Executed);
            Assert.Equal("V1", t0.CurrentText);
            Assert.True(session.IsDirtyRelativeToDisk);

            var r2 = session.Redo();
            Assert.True(r2.Executed);
            Assert.Equal("V2", t1.CurrentText);
            Assert.False(session.IsDirtyRelativeToDisk);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void SessionRecoveryStore_WalAutosave_RecoversDirtyDeadSessionAndPrunesCleanOrRemoved()
    {
        var dir = Path.Combine(Path.GetTempPath(), "PDFStudio_Fase1WalTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var sourcePdf = AnalysisTestSupport.CorpusPath("sample-01-texto-1pagina.pdf");
            var revPdf = Path.Combine(dir, "working_rev.pdf");
            File.Copy(sourcePdf, revPdf);

            using (var writerStore = new SessionRecoveryStore(dir))
            {
                writerStore.UpsertAutosave("sess-1", sourcePdf, sourcePdf, revPdf);
                Assert.True(File.Exists(Path.Combine(dir, "sessions.db")));
                // Processo corrente vivo: não deve ser ofertado para si mesmo.
                Assert.Empty(writerStore.FindRecoverableSessions());
            }

            // Simula reinício após crash (isProcessAlive: false).
            using (var recoveryStore = new SessionRecoveryStore(dir))
            {
                var found = recoveryStore.FindRecoverableSessions(_ => false);
                var entry = Assert.Single(found);
                Assert.Equal("sess-1", entry.SessionId);
                Assert.True(entry.IsDirty);
                Assert.True(File.Exists(entry.SnapshotPdfPath));

                recoveryStore.MarkClean("sess-1");
                Assert.False(File.Exists(entry.SnapshotPdfPath));
                Assert.Empty(recoveryStore.FindRecoverableSessions(_ => false));
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void FailedSnapshotPublicationKeepsMatchingPdfAndDraftAfterRestart()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-interrupted-autosave-");
        try
        {
            var original = Path.Combine(dir.FullName, "original.pdf");
            var first = File.ReadAllBytes(AnalysisTestSupport.CorpusPath("sample-01-texto-1pagina.pdf"));
            var next = AnalysisTestSupport.CorpusPath("sample-02-texto-3paginas.pdf");
            File.WriteAllBytes(original, first);
            using var db = new SqliteConnection($"Data Source={Path.Combine(dir.FullName, "sessions.db")};Pooling=False");
            using (var store = new SessionRecoveryStore(dir.FullName))
            {
                store.SetPendingText("doc", original, original, "primeiro");
                File.Copy(next, original, overwrite: true);
                db.Open();
                using var fault = db.CreateCommand();
                fault.CommandText = "CREATE TRIGGER fail_snapshot BEFORE UPDATE OF snapshot_pdf_path ON sessions BEGIN SELECT RAISE(ABORT,'falha simulada'); END;";
                fault.ExecuteNonQuery();
                Assert.Throws<SqliteException>(() => store.UpsertAutosave("doc", original, original, next, appliedDraft: "primeiro"));
                fault.CommandText = "DROP TRIGGER fail_snapshot";
                fault.ExecuteNonQuery();
            }

            using var reopened = new SessionRecoveryStore(dir.FullName);
            var old = Assert.Single(reopened.FindRecoverableSessions(_ => false));
            Assert.Equal("primeiro", old.PendingTextJson);
            Assert.Equal(first, File.ReadAllBytes(reopened.CreateRecoveredCopy(old)));
            reopened.SetPendingText("doc", original, original, "segundo");
            Assert.Throws<IOException>(() => reopened.CreateRecoveredCopy(old));
            reopened.UpsertAutosave("doc", original, original, next, appliedDraft: "primeiro");
            var current = Assert.Single(reopened.FindRecoverableSessions(_ => false));
            Assert.Equal("segundo", current.PendingTextJson);
            Assert.False(File.Exists(old.SnapshotPdfPath));
            Assert.Equal(File.ReadAllBytes(next), File.ReadAllBytes(reopened.CreateRecoveredCopy(current)));
            reopened.UpsertAutosave("doc", original, original, next, appliedDraft: "segundo");
            Assert.Null(Assert.Single(reopened.FindRecoverableSessions(_ => false)).PendingTextJson);
            Assert.Equal(File.ReadAllBytes(next), File.ReadAllBytes(original));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void TypingAfterCleanRecoversEvenWhenPreviousSnapshotWasLocked()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-locked-autosave-");
        try
        {
            var source = AnalysisTestSupport.CorpusPath("sample-01-texto-1pagina.pdf");
            using var store = new SessionRecoveryStore(dir.FullName);
            store.SetPendingText("doc", source, source, "antigo");
            var old = Assert.Single(store.FindRecoverableSessions(_ => false));
            using (File.OpenRead(old.SnapshotPdfPath))
            {
                store.MarkClean("doc");
                store.SetPendingText("doc", source, source, "novo");
            }
            var current = Assert.Single(store.FindRecoverableSessions(_ => false));
            Assert.Equal("novo", current.PendingTextJson);
            Assert.NotEqual(old.SnapshotPdfPath, current.SnapshotPdfPath);
            Assert.False(File.Exists(old.SnapshotPdfPath));
            Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(store.CreateRecoveredCopy(current)));
            store.RemoveSession("doc");
            Assert.False(File.Exists(current.SnapshotPdfPath));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void OlderJournalWithReusedProcessIdKeepsItsDraftThroughMigration()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-legacy-draft-");
        try
        {
            var snapshots = dir.CreateSubdirectory("snapshots");
            var snapshot = Path.Combine(snapshots.FullName, "legado.pdf");
            File.Copy(AnalysisTestSupport.CorpusPath("sample-01-texto-1pagina.pdf"), snapshot);
            using (var db = new SqliteConnection($"Data Source={Path.Combine(dir.FullName, "sessions.db")};Pooling=False"))
            {
                db.Open();
                using var cmd = db.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE sessions(session_id TEXT PRIMARY KEY,original_path TEXT,editable_source_path TEXT,
                        snapshot_pdf_path TEXT,process_id INTEGER,is_dirty INTEGER,updated_utc TEXT);
                    INSERT INTO sessions VALUES ('legado',$path,$path,$path,$pid,1,'2000-01-01T00:00:00Z');
                    PRAGMA user_version = 1;
                    """;
                cmd.Parameters.AddWithValue("$path", snapshot);
                cmd.Parameters.AddWithValue("$pid", Environment.ProcessId);
                cmd.ExecuteNonQuery();
            }
            using var store = new SessionRecoveryStore(dir.FullName);
            var recovered = Assert.Single(store.FindRecoverableSessions());
            Assert.Equal("legado", recovered.SessionId);
            Assert.Null(recovered.PendingTextJson);
            Assert.Equal(File.ReadAllBytes(snapshot), File.ReadAllBytes(store.CreateRecoveredCopy(recovered)));
        }
        finally { dir.Delete(true); }
    }

    private static PageModel EmptyPage(int index, IReadOnlyList<TextObject>? texts = null) =>
        new()
        {
            PageIndex = index,
            WidthPt = 595,
            HeightPt = 842,
            Rotation = 0,
            MediaBox = new ModelBounds(0, 0, 595, 842),
            CropBox = new ModelBounds(0, 0, 595, 842),
            TextObjects = texts ?? [],
        };

    private static PdfDocumentModel ModelWith(TextObject text)
    {
        var p = EmptyPage(0, [text]);
        return new PdfDocumentModel
        {
            FilePath = "mem.pdf",
            PageCount = 1,
            Pages = [p],
        };
    }

    private static TextObject Text(string id, string value) =>
        new()
        {
            Id = id,
            PageIndex = 0,
            OriginalText = value,
            CurrentText = value,
            BoundingBox = new ModelBounds(50, 500, 200, 20),
            Quad = ModelQuad.FromBounds(new ModelBounds(50, 500, 200, 20)),
            TransformMatrix = ModelMatrix.Identity,
            FontSize = 12,
            EditCapability = EditCapability.Native,
            Confidence = 1.0,
        };
}
