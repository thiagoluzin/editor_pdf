using PDFStudio.Core.Editing;

// Test process only: the parent waits for this exact checkpoint, then kills only
// this child. No production command-line flag can activate a crash checkpoint.
if (args.Length != 4) return 2;
var checkpoint = Enum.Parse<PublicationCheckpoint>(args[3]);
var transaction = new DocumentSaveTransaction(args[2])
{
    CheckpointForTest = current =>
    {
        if (current != checkpoint) return;
        Console.WriteLine($"READY {current}");
        Console.Out.Flush();
        using var wait = new ManualResetEvent(false);
        wait.WaitOne();
    }
};
transaction.Save(args[0], args[1], [], null, []);
return 0;
