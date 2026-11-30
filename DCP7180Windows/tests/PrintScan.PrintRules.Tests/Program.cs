using PrintScan.Core;

static void Assert(bool condition, string reason) { if (!condition) throw new Exception(reason); }
static void Reject(Action action, string reason) { try { action(); } catch (ArgumentException) { return; } catch (InvalidOperationException) { return; } throw new Exception(reason); }
var folder = Path.GetFullPath(args[0]); Directory.CreateDirectory(folder);
foreach (var (text, expected, count) in new[] { ("全部", "全部", 12L), ("", "全部", 12L), ("1-4， 6", "1-4,6", 5L), ("3-5, 2, 1-3", "1-5", 5L), ("12", "12", 1L) })
{
    var pages = PageSelection.Parse(text, 12); Assert(pages.Canonical == expected && pages.Count == count, "range normalization: " + text);
}
foreach (string text in new[] { "0", "-1", "13", "5-2", "1-", "1,,2", "a", "+1", "1.5", "1-2-3", new string('1', 4097) }) Reject(() => PageSelection.Parse(text, 12), "accepted invalid range " + text);
Assert(PageSelection.Parse("1-2147483647", int.MaxValue).Count == int.MaxValue, "large range overflow");
PrintBatch Fixture()
{
    var batch = new PrintBatch(); batch.Add(Enumerable.Range(0, 6).Select(x => Path.Combine(folder, x + ".pdf")));
    int[] pages = [12, 8, 3, 6, 1, 1];
    for (int i = 0; i < pages.Length; i++) { var item = batch.Items[i]; batch.CompletePreparation(item, batch.BeginPreparation(item), new(item.Path + ".prepared.pdf", pages[i], "source", "content", "fixture", "1"), null); }
    batch.Items[0].RangeText = "1-4"; batch.Items[0].Copies = 2; batch.Items[3].RangeText = "2-5"; return batch;
}
// A valid older selection migrates once. An old invalidated queue must be chosen again.
string settingsFile = Path.Combine(folder, "legacy-settings.json");
const string legacyQueue = "Existing Brother queue";
foreach (bool valid in new[] { true, false })
{
    Json.Save(settingsFile, new Settings
    {
        PrinterIp = "192.0.2.1", PrinterQueue = legacyQueue,
        QueueBoundIp = valid ? "192.0.2.1" : "192.0.2.2",
        ScannerId = "test-scanner", ScannerBoundIp = "192.0.2.1", PanelEnabled = true
    });
    var loaded = Json.Read<Settings>(settingsFile);
    Assert(loaded.PrinterQueue == (valid ? legacyQueue : ""), "migration changed the meaning of an older queue binding");
    Assert(loaded.ScannerId == "test-scanner" && loaded.ScannerBoundIp == "192.0.2.1" && loaded.PanelEnabled,
        "print queue migration overwrote scan settings");
    loaded.PrinterQueue = "USB Office Printer";
    loaded.PrinterIp = "";
    Json.Save(settingsFile, loaded);
    Assert(!File.ReadAllText(settingsFile).Contains("queueBoundIp") && Json.Read<Settings>(settingsFile).PrinterQueue == "USB Office Printer",
        "new queue selection depends on the scan address");
}
var options = new PrintBatchSettings(@"\\printserver\Warehouse Printer", "simplex");
var batch = Fixture(); Assert(batch.SelectedPageTotal == 25, "design total is not 25");
batch.Items[^1].Selected = false; Assert(batch.SelectedPageTotal == 24, "unchecked file counted");
batch.Items[0].RangeText = "13"; Assert(batch.SelectedPageTotal == null, "invalid range reported a complete total");
int calls = 0; await batch.RunPreparedAsync(options, _ => Task.CompletedTask, _ => { calls++; return Task.CompletedTask; }); Assert(calls == 0, "invalid batch partially printed");
batch.Items[0].RangeText = "1-4"; batch.Items[0].Copies = 99; Assert(batch.SelectedPageTotal == 412, "per-file copies wrong"); Reject(() => batch.Items[0].Copies = 0, "zero copies");
batch = Fixture(); var entered = new TaskCompletionSource(); var release = new TaskCompletionSource(); var jobs = new List<PrintJobSnapshot>();
var running = batch.RunPreparedAsync(options, _ => Task.CompletedTask, async job => { jobs.Add(job); entered.TrySetResult(); await release.Task; });
await entered.Task;
Reject(() => batch.Items[0].Copies = 3, "copies edited while submitting"); Reject(() => batch.Items[0].RangeText = "2", "range edited while submitting"); Reject(() => batch.Items[1].Selected = false, "selection edited while submitting");
await batch.RunPreparedAsync(options, _ => Task.CompletedTask, _ => throw new Exception("duplicate batch"));
batch.Stop(); release.SetResult(); await running;
Assert(jobs.Count == 1 && jobs[0].Settings.PrinterQueue == options.PrinterQueue && jobs[0].Copies == 2 && jobs[0].Pages.Canonical == "1-4" && jobs[0].PrintedPages == 8 && jobs[0].PrintArguments == "1-4,2x,simplex,fit", "snapshot/stop/arguments failed");
Assert(!batch.Items[0].Selected && batch.SubmittedCount == 1 && batch.PendingCount == 5, "submitted item remained selected");
await batch.RunPreparedAsync(options, _ => Task.CompletedTask, job => { jobs.Add(job); return Task.CompletedTask; }); Assert(jobs.Count == 6 && batch.SelectedPageTotal == 0, "resume replayed accepted job");
foreach (bool uncertain in new[] { false, true })
{
    batch = Fixture(); calls = 0;
    await batch.RunPreparedAsync(options, _ => Task.CompletedTask, _ => { calls++; return Task.FromException(new PrintSubmissionException("fixture", uncertain)); });
    Assert(calls == 1 && batch.Items[0].State == (uncertain ? PrintItemState.Uncertain : PrintItemState.Failed), "result classification");
    await batch.RunPreparedAsync(options, _ => Task.CompletedTask, _ => { calls++; return Task.CompletedTask; }); Assert(calls == 1, "unchecked failure replayed/skipped silently");
    batch.Items[0].Selected = false;
    await batch.RunPreparedAsync(options, _ => Task.CompletedTask, _ => { calls++; return Task.CompletedTask; }); Assert(calls == 6, "explicit remaining selection blocked");
}
batch = Fixture(); int checkedFiles = 0; calls = 0;
await batch.RunPreparedAsync(options, _ => ++checkedFiles == 3 ? Task.FromException(new IOException("source changed")) : Task.CompletedTask, _ => { calls++; return Task.CompletedTask; });
Assert(calls == 0 && checkedFiles == 6, "preflight did not check all files before admission");
batch = Fixture(); calls = 0;
var blocked = batch.Items[1]; var missing = batch.Items[4];
await batch.RunPreparedAsync(options, job => job.ItemId == blocked.Id ? Task.FromException(new PrintFailureException(PrintFailureCode.SourceInUse, "locked"))
    : job.ItemId == missing.Id ? Task.FromException(new PrintFailureException(PrintFailureCode.SourceMissing, "missing")) : Task.CompletedTask,
    _ => { calls++; return Task.CompletedTask; });
Assert(calls == 0 && batch.Message.Contains("2 个文件") && blocked.SourceInUse && missing.FailureCode == PrintFailureCode.SourceMissing,
    "preflight did not preserve both row reasons");
Assert(blocked.FailureStage == PrintFailureStage.Preflight && missing.FailureStage == PrintFailureStage.Preflight, "incorrect failure stage");
batch = Fixture(); calls = 0;
await batch.RunPreparedAsync(options, _ => Task.CompletedTask, _ => { calls++; return Task.CompletedTask; },
    () => Task.FromException(new PrintFailureException(PrintFailureCode.QueueUnavailable, "queue missing")));
Assert(calls == 0 && batch.DeviceFailure == PrintFailureCode.QueueUnavailable && batch.Message.Contains(options.PrinterQueue) && batch.Items.All(x => !x.HasFailure), "queue failure lost its destination or polluted file state");
batch.ClearDeviceFailure();
await batch.RunPreparedAsync(options, _ => Task.CompletedTask, _ => ++calls == 2
    ? Task.FromException(new PrintSubmissionException("accepted but not saved", false, queue: options.PrinterQueue, label: "fixture-job", submitted: true))
    : Task.CompletedTask);
Assert(calls == 2 && batch.SubmittedCount == 2 && !batch.Items[1].Selected && batch.Items[1].ReviewLabel == "fixture-job",
    "history write error converted a submitted job into a retry");
await batch.RunPreparedAsync(options, _ => Task.CompletedTask, _ => { calls++; return Task.CompletedTask; });
Assert(calls == 6 && batch.SubmittedCount == 6, "continuing after a save error replayed an accepted job");
var removed = batch.Items[0]; int generation = batch.BeginPreparation(removed); batch.Remove([removed.Path]);
batch.CompletePreparation(removed, generation, new("late", 1, "s", "c", "f", "1"), null); Assert(!batch.Items.Contains(removed), "late result resurrected removed item");
var ranges = Fixture(); var rangeItem = ranges.Items[0]; int rangeGeneration = rangeItem.PreparationGeneration; int notifications = 0;
ranges.Changed += () => notifications++;
ranges.ApplyPageRange(rangeItem.Id, PrintPageRangeMode.Custom, "1-3,5-5,7-9", rangeGeneration);
Assert(rangeItem.RangeText == "1-3,5,7-9" && rangeItem.RangeMode == PrintPageRangeMode.Custom && ranges.SelectedPageTotal == 31 && notifications == 0, "range draft application / total / notification contract");
var customJob = new PrintJobSnapshot(Guid.NewGuid(), rangeItem.Id, rangeItem.Path, rangeItem.Document!, PageSelection.Parse(rangeItem.RangeText, 12), rangeItem.Copies, options);
Assert(customJob.PrintArguments == "1-3,5,7-9,2x,simplex,fit" && customJob.PrintedPages == 14, "design custom range did not enter exact print arguments");
void RangeUnchanged(Action action, string reason)
{
    var before = (rangeItem.RangeText, rangeItem.RangeMode); Reject(action, reason);
    Assert(before == (rangeItem.RangeText, rangeItem.RangeMode), reason + " changed saved state");
}
RangeUnchanged(() => ranges.ApplyPageRange(rangeItem.Id, PrintPageRangeMode.Single, "1-2", rangeGeneration), "multiple pages in single mode");
RangeUnchanged(() => ranges.ApplyPageRange(rangeItem.Id, PrintPageRangeMode.Custom, "", rangeGeneration), "blank custom became all");
RangeUnchanged(() => ranges.ApplyPageRange(rangeItem.Id, PrintPageRangeMode.Custom, "13", rangeGeneration), "out-of-bounds custom");
RangeUnchanged(() => ranges.ApplyPageRange(rangeItem.Id, PrintPageRangeMode.Custom, "全部", rangeGeneration), "custom accepted all sentinel");
RangeUnchanged(() => ranges.ApplyPageRange(rangeItem.Id, (PrintPageRangeMode)99, "1", rangeGeneration), "invalid range mode");
RangeUnchanged(() => ranges.ApplyPageRange(rangeItem.Id, PrintPageRangeMode.Single, "12", rangeGeneration - 1), "stale preparation generation");
ranges.ApplyPageRange(rangeItem.Id, PrintPageRangeMode.Custom, "5-5", rangeGeneration);
Assert(rangeItem.RangeText == "5" && rangeItem.RangeMode == PrintPageRangeMode.Custom, "custom single page lost its mode");
ranges.ApplyPageRange(rangeItem.Id, PrintPageRangeMode.Custom, "1-12", rangeGeneration);
Assert(rangeItem.RangeMode == PrintPageRangeMode.Custom && rangeItem.RangeText == "1-12", "custom whole document lost its mode");
ranges.ApplyPageRange(rangeItem.Id, PrintPageRangeMode.Single, "12", rangeGeneration);
Assert(rangeItem.RangeText == "12" && rangeItem.RangeMode == PrintPageRangeMode.Single, "last-page single selection");
var rangeJobs = new List<PrintJobSnapshot>();
foreach (var other in ranges.Items.Skip(1)) other.Selected = false;
await ranges.RunPreparedAsync(options, _ => Task.CompletedTask, job => { rangeJobs.Add(job); return Task.CompletedTask; });
Assert(rangeJobs.Single().PrintArguments == "12,2x,simplex,fit", "single page did not enter print arguments");
RangeUnchanged(() => ranges.ApplyPageRange(rangeItem.Id, PrintPageRangeMode.All, "全部", rangeGeneration), "submitted range changed");
ranges = Fixture(); rangeItem = ranges.Items[0]; rangeGeneration = rangeItem.PreparationGeneration;
ranges.ApplyPageRange(rangeItem.Id, PrintPageRangeMode.All, "", rangeGeneration);
Assert(rangeItem.RangeMode == PrintPageRangeMode.All && rangeItem.RangeText == "全部", "explicit all mode");
ranges.Remove([rangeItem.Path]);
RangeUnchanged(() => ranges.ApplyPageRange(rangeItem.Id, PrintPageRangeMode.Single, "1", rangeGeneration), "removed range target accepted");
await PrintBatchTests.Run(Path.Combine(folder, "legacy"));
Console.WriteLine("PASS print rules: ranges, 25-page sample, checkbox selection, per-file copies, immutable snapshots, all-file preflight, serial stop/resume, uncertain admission and late results; no hardware.");
