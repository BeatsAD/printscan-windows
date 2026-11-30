using PrintScan.Core;

static class PrintBatchTests
{
    static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
    public static async Task Run(string folder)
    {
        Directory.CreateDirectory(folder);
        var paths = new[] { "01.pdf", "02.jpg", "03.png" }.Select(n => Path.Combine(folder, n)).ToArray();
        foreach (var path in paths) File.WriteAllText(path, "fake printable bytes; submit delegate only");
        var batch = new PrintBatch(); batch.Add([paths[0], paths[1], paths[0], Path.Combine(folder, ".", "03.png")]);
        Assert(batch.Items.Select(i => i.Path).SequenceEqual(paths), "selection order or path deduplication failed");
        var sameName = Path.Combine(folder, "other", "01.pdf"); Directory.CreateDirectory(Path.GetDirectoryName(sameName)!); File.WriteAllText(sameName, "fixture");
        batch.Add([sameName]); Assert(batch.Items.Count == 4, "different folders with same filename were collapsed");
        batch.Remove([sameName]); Assert(File.Exists(sameName), "removing selection deleted original file");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var calls = new List<string>();
        var running = batch.RunAsync(async path => { calls.Add(path); entered.TrySetResult(); await release.Task; });
        await entered.Task;
        batch.Add([sameName]); batch.Remove(paths); await batch.RunAsync(_ => throw new Exception("duplicate batch started"));
        Assert(batch.Items.Count == 3 && calls.Count == 1 && batch.Current?.Path == paths[0], "running list mutated or submitted in parallel");
        batch.Stop(); batch.Stop(); release.SetResult(); await running;
        Assert(calls.SequenceEqual([paths[0]]) && batch.SubmittedCount == 1 && batch.PendingCount == 2, "stop cancelled current result or submitted remaining files");
        await batch.RunAsync(path => { calls.Add(path); return Task.CompletedTask; });
        Assert(calls.SequenceEqual(paths) && batch.SubmittedCount == 3, "resume replayed a submitted file or changed order");
        await batch.RunAsync(_ => throw new Exception("finished batch was replayed"));

        foreach (bool uncertain in new[] { false, true })
        {
            batch = new PrintBatch(); batch.Add(paths); calls.Clear();
            await batch.RunAsync(path => { calls.Add(path); return calls.Count == 2 ? Task.FromException(new PrintSubmissionException("fixture failure", uncertain)) : Task.CompletedTask; });
            Assert(calls.SequenceEqual(paths.Take(2)) && batch.Items[1].State == (uncertain ? PrintItemState.Uncertain : PrintItemState.Failed) && batch.PendingCount == 1, "failure did not stop or was misclassified");
            await batch.RunAsync(path => { calls.Add(path); return Task.CompletedTask; });
            Assert(calls.SequenceEqual(paths), "explicit remaining submission replayed failed, uncertain or accepted file");
        }
        batch = new PrintBatch(); var missing = Path.Combine(folder, "missing.pdf"); batch.Add([paths[0], missing]);
        await batch.RunAsync(_ => throw new Exception("preflight failure still printed a valid file"));
        Assert(batch.Items[1].State == PrintItemState.Invalid && batch.SubmittedCount == 0, "all-file preflight failed");
        File.WriteAllText(missing, "fixture repaired"); calls.Clear();
        await batch.RunAsync(path => { calls.Add(path); return Task.CompletedTask; });
        Assert(calls.SequenceEqual([paths[0], missing]), "repaired preflight entry cannot be submitted");
        batch = new PrintBatch(); batch.Add([paths[0], Path.Combine(folder, "unsupported.docx")]);
        await batch.RunAsync(_ => throw new Exception("unsupported batch printed"));
        Assert(batch.Items[1].State == PrintItemState.Invalid, "unsupported format accepted");
        batch = new PrintBatch(); batch.Add([paths[0]]); calls.Clear();
        batch.Changed += () => { if (batch.Current != null) batch.Stop(); };
        await batch.RunAsync(path => { calls.Add(path); return Task.CompletedTask; });
        Assert(calls.Count == 0 && batch.PendingCount == 1, "stop before admission touched print backend");
        Assert(new PrintBatch().Items.Count == 0, "new process restored and replayed a selection");
        Console.WriteLine("PASS batch printing: multi-selection, deduplication, serial admission, duplicate clicks, stop, resume, validation and uncertain failures");
    }
}
