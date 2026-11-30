using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;
using PrintScan.App;
using PrintScan.Core;

internal static partial class PrintUiRegression
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr window, int message, IntPtr parameter, IntPtr data);
    [DllImport("user32.dll")] static extern IntPtr GetLastActivePopup(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string windowName);
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static object? Get(object target, string name) => target.GetType().GetField(name, Flags)!.GetValue(target);
    static object? Invoke(object target, string name, params object[] args) => target.GetType().GetMethods(Flags).Single(m => m.Name == name && m.GetParameters().Length == args.Length).Invoke(target, args);
    static void Assert(bool value, string reason) { if (!value) throw new Exception(reason); }
    static void Wait(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition() && watch.Elapsed < TimeSpan.FromSeconds(20)) { Application.DoEvents(); Thread.Sleep(5); }
        Assert(condition(), "UI fixture timed out");
    }
    static void Complete(Task task) { Wait(() => task.IsCompleted); task.GetAwaiter().GetResult(); Application.DoEvents(); }
    static void ClickCell(DataGridView grid, int row, int column)
    {
        var bounds = grid.GetCellDisplayRectangle(column, row, true);
        var position = (IntPtr)(((bounds.Top + bounds.Height / 2) << 16) | (bounds.Left + bounds.Width / 2));
        SendMessage(grid.Handle, 0x201, (IntPtr)1, position);
        SendMessage(grid.Handle, 0x202, IntPtr.Zero, position);
        Application.DoEvents();
    }
    internal static void RealBoard(string installationFile, string sourceFolder, string output)
    {
        Directory.CreateDirectory(output); Theme.PreviewDpi = 96;
        File.Copy(installationFile, Path.Combine(output, "word-support.json"));
        Json.Save(Path.Combine(output, "settings.json"), new Settings { PrinterIp = "192.0.2.1", PrinterQueue = "Brother DCP-7180DN", OutputFolder = output });
        using var form = new MainForm(true, output);
        var shown = typeof(Form).GetFields(BindingFlags.Static | BindingFlags.NonPublic).Single(f => f.Name.Equals("s_shownEvent", StringComparison.OrdinalIgnoreCase));
        var events = (EventHandlerList)typeof(Component).GetProperty("Events", Flags)!.GetValue(form)!; var key = shown.GetValue(null)!; events.RemoveHandler(key, events[key]);
        typeof(MainForm).GetField("deviceChecked", Flags)!.SetValue(form, true);
        typeof(MainForm).GetField("printerStatus", Flags)!.SetValue(form, new PrinterStatus("Brother DCP-7180DN", "准备就绪", 0, 62, true));
        form.ShowInTaskbar = false; form.MinimumSize = Size.Empty; form.ClientSize = new(1440, 1024); form.Show();
        var navigation = Get(form, "navigation")!; navigation.GetType().GetProperty("SelectedIndex", Flags)!.SetValue(navigation, 1);
        var batch = (PrintBatch)Get(form, "printBatch")!;
        try
        {
            string[] names = ["会议资料.docx", "项目说明.pdf", "报名登记表.doc", "合同附件.pdf", "发票.jpg", "现场照片.png"];
            Invoke(form, "AddPrintFiles", (object)names.Select(x => Path.Combine(sourceFolder, x)).ToArray());
            var watch = Stopwatch.StartNew();
            while (batch.Items.Any(x => x.Preparation is DocumentPreparationState.Queued or DocumentPreparationState.Preparing) && watch.Elapsed < TimeSpan.FromMinutes(5)) { Application.DoEvents(); Thread.Sleep(10); }
            Assert(batch.Items.Count == 6 && batch.Items.All(x => x.Document != null), string.Join("; ", batch.Items.Select(x => Path.GetFileName(x.Path) + ": " + (x.PreparationError ?? x.Status))));
            Assert(batch.Items.Select(x => x.Document!.PageCount).SequenceEqual(new[] { 12, 8, 3, 6, 1, 1 }), "real document page counts wrong");
            batch.Items[0].RangeText = "1-4"; batch.Items[0].Copies = 2; batch.Items[3].RangeText = "2-5";
            Invoke(form, "RefreshViews"); Application.DoEvents(); Assert(batch.SelectedPageTotal == 25, "real document total is not 25");
            using var bitmap = new Bitmap(form.ClientSize.Width, form.ClientSize.Height); form.DrawToBitmap(bitmap, form.ClientRectangle); bitmap.Save(Path.Combine(output, "windows-real-ready.png"), ImageFormat.Png);
            Json.Save(Path.Combine(output, "real-document-report.json"), new { passed = true, hardwareOperations = 0, printerState = "offline UI fixture", total = batch.SelectedPageTotal, items = batch.Items.Select(x => new { file = Path.GetFileName(x.Path), x.Document, x.RangeText, x.Copies }) });
            Console.WriteLine("PASS real Word/PDF/image board: real worker, DOCX 12 pages, DOC 3 pages, exact 25-page selection, installed offline engine; no print admission.");
        }
        finally { Complete((Task)Invoke(form, "Quit")!); Theme.PreviewDpi = 0; }
    }
    static IEnumerable<Control> Children(Control root)
    { foreach (Control child in root.Controls) { yield return child; foreach (var nested in Children(child)) yield return nested; } }
    internal static void Run(string output, int dpi = 96, bool layoutOnly = false)
    {
        const string queue = @"\\printserver\Office queue";
        Directory.CreateDirectory(output); Theme.PreviewDpi = dpi;
        Json.Save(Path.Combine(output, "settings.json"), new Settings { PrinterIp = "192.0.2.1", PrinterQueue = "Brother DCP-7180DN", OutputFolder = output });
        var names = new[] { "会议资料.docx", "项目说明.pdf", "报名登记表.doc", "合同附件.pdf", "发票.jpg", "现场照片.png" };
        int[] pageCounts = [12, 8, 3, 6, 1, 1]; var files = names.Select(x => Path.Combine(output, x)).ToArray();
        var prepared = new Dictionary<string, PreparedDocument>();
        using (var image = new Bitmap(200, 300))
        {
            using var graphics = Graphics.FromImage(image); graphics.Clear(Color.White); graphics.DrawString("Batch print fixture", SystemFonts.DefaultFont, Brushes.Black, 10, 10);
            image.Save(files[4], ImageFormat.Jpeg); image.Save(files[5], ImageFormat.Png);
        }
        for (int i = 0; i < files.Length; i++)
        {
            string work = Path.Combine(output, "prepared-" + i + ".pdf");
            JpegPdf.Save(work, Enumerable.Repeat(new JpegPage(File.ReadAllBytes(files[4]), 200, 300), pageCounts[i]).ToArray());
            if (i is 1 or 3) File.Copy(work, files[i]);
            else if (i < 4) File.WriteAllText(files[i], "Opaque Word fixture; injected preparer only, not a valid Office document.");
            if (i >= 4) work = files[i];
            prepared[files[i]] = new(work, pageCounts[i], DocumentWorker.Hash(files[i]), DocumentWorker.Hash(work), "UI fixture", "1");
        }
        using var form = new MainForm(true, output);
        var shown = typeof(Form).GetFields(BindingFlags.Static | BindingFlags.NonPublic).Single(f => f.Name.Equals("s_shownEvent", StringComparison.OrdinalIgnoreCase));
        var events = (EventHandlerList)typeof(Component).GetProperty("Events", Flags)!.GetValue(form)!;
        var key = shown.GetValue(null)!; events.RemoveHandler(key, events[key]);
        var prepareDocument = form.PreparePrintDocument;
        form.PreparePrintDocument = (path, token) => prepared.TryGetValue(path, out var document) ? Task.FromResult(document) : prepareDocument(path, token);
        form.ShowInTaskbar = false; form.MinimumSize = Size.Empty;
        form.ClientSize = layoutOnly ? dpi == 144 ? new(1380, 882) : new(1600, 1040) : new(1440, 1024); form.Show(); Application.DoEvents();
        var batch = (PrintBatch)Get(form, "printBatch")!; var printing = (Printing)Get(form, "printing")!; var settings = (Settings)Get(form, "settings")!;
        typeof(MainForm).GetField("deviceChecked", Flags)!.SetValue(form, true);
        typeof(MainForm).GetField("printerStatus", Flags)!.SetValue(form, new PrinterStatus("Brother DCP-7180DN", "准备就绪", 0, 62, true));
        settings.PrinterIp = "";
        settings.PrinterQueue = queue;
        string[] availableQueues = ["USB Office Printer", queue];
        printing.GetType().GetProperty("InstalledQueues", Flags)!.SetValue(printing, (Func<IEnumerable<string>>)(() => availableQueues));
        var calls = new List<string[]>(); var gate = new TaskCompletionSource<int>();
        printing.GetType().GetProperty("SubmitProcess", Flags)!.SetValue(printing, (Func<ProcessStartInfo, Task<int>>)(start => { calls.Add(start.ArgumentList.ToArray()); return calls.Count == 2 ? gate.Task : Task.FromResult(0); }));
        var navigation = Get(form, "navigation")!; navigation.GetType().GetProperty("SelectedIndex", Flags)!.SetValue(navigation, 1);
        var page = (Control)((IDictionary)Get(form, "pages")!)[1]!; var grid = Children(page).OfType<PrintFileGrid>().Single();
        void Refresh() { Invoke(form, "RefreshViews"); Application.DoEvents(); form.PerformLayout(); }
        void Capture(string name) { Refresh(); using var bitmap = new Bitmap(form.ClientSize.Width, form.ClientSize.Height); form.DrawToBitmap(bitmap, form.ClientRectangle); bitmap.Save(Path.Combine(output, name), ImageFormat.Png); }
        void Click(string text) { var button = Children(page).Single(x => x.Visible && x.Text == text); Invoke(button, "OnClick", EventArgs.Empty); }
        try
        {
            Invoke(form, "AddPrintFiles", (object)files.Concat([files[0]]).ToArray());
            Wait(() => batch.Items.All(x => x.Document != null));
            Assert(batch.Items.Count == 6 && batch.Items.Select(x => x.Path).SequenceEqual(files), "drop order / path deduplication");
            Assert(((List<string>)Get(form, "printImportDetails")!).Single().EndsWith("已在列表"), "duplicate import was counted as a file error");
            CheckPageRanges(form, grid, batch, output, layoutOnly);
            if (layoutOnly) { Capture("windows-layout.png"); return; }
            CheckSourceInUse();
            CheckDocumentFailures(Path.Combine(output, "document-failures"));
            CheckSubmissionFailures(Path.Combine(output, "submission-failures"), prepared[files[1]]);
            Refresh(); Assert(batch.SelectedPageTotal == 25, "ready total is not 25");
            grid.Rows[^1].Cells[0].Value = false; Assert(!batch.Items[^1].Selected && batch.SelectedPageTotal == 24, "checkbox/model out of sync");
            grid.Rows[^1].Cells[0].Value = true;
            var sides = Children(page).OfType<ChoiceField>().Single(x => x.AccessibleName == "打印方式"); sides.SelectedIndex = 1;
            if (!layoutOnly) Capture("windows-table-ready.png");
            foreach (var size in new[] { new Size(920, 588), new Size(800, 520) })
            {
                form.ClientSize = new(Theme.Px(form, size.Width), Theme.Px(form, size.Height)); Refresh();
                var action = Children(page).Single(x => x.Visible && x.Text == "开始打印（6）");
                var position = page.PointToClient(action.PointToScreen(Point.Empty)); Assert(page.ClientRectangle.Contains(new Rectangle(position, action.Size)), "primary action outside compact page");
                Assert(grid.Columns[0].Frozen && grid.Columns[1].Frozen && grid.ScrollBars == ScrollBars.Both, "compact table loses fixed file columns / scrolling");
                Capture($"windows-table-{size.Width}.png");
            }
            if (layoutOnly) return;
            form.ClientSize = new(1440, 1024); Refresh();
            availableQueues = ["USB Office Printer"];
            Complete((Task)Invoke(form, "StartPrintBatch")!);
            Assert(calls.Count == 0 && batch.DeviceFailure == PrintFailureCode.QueueUnavailable && batch.PendingCount == 6,
                "removed queue submitted a job or changed the pending files");
            availableQueues = ["USB Office Printer", queue];
            Complete((Task)Invoke(form, "RecheckPrintQueue")!);
            Assert(batch.DeviceFailure == null, "restored queue could not be rechecked without a scan address");
            var run = (Task)Invoke(form, "StartPrintBatch")!; Wait(() => calls.Count == 2);
            Assert(batch.IsRunning && batch.Items[0].State == PrintItemState.Submitted && batch.Items[1].State == PrintItemState.Submitting, "not serial");
            Assert(!sides.Enabled && grid.Rows[2].Cells[3].ReadOnly && !Children(page).Single(x => x.Text == "添加文件").Enabled, "submit parameters editable");
            Capture("windows-table-submitting.png");
            Complete((Task)Invoke(form, "StartPrintBatch")!); Assert(calls.Count == 2, "duplicate start admitted another batch");
            settings.PrinterQueue = "changed after snapshot"; sides.SelectedIndex = 2;
            Click("停止后续提交"); gate.SetResult(0); Complete(run);
            Assert(calls.Count == 2 && batch.PendingCount == 4 && batch.SubmittedCount == 2, "stop did not preserve current admission");
            Assert(calls[0][3] == "1-2,4-5,2x,duplexlong,fit" && calls[1][3] == "1x,duplexlong,fit" && calls.All(x => x[1] == queue), "page ranges lost or snapshot changed mid-submit");
            settings.PrinterQueue = queue; batch.Items[2].Copies = 9;
            Capture("windows-table-stopped.png"); Complete((Task)Invoke(form, "StartPrintBatch")!);
            Assert(calls.Count == 6 && calls[2][3] == "9x,duplexshort,fit" && calls.Select(x => x[^1]).Distinct().Count() == 6, "remaining jobs replayed or copies lost");
            var history = Json.Read<List<PrintRecord>>(Path.Combine(output, "print-history.json"));
            Assert(history.Count == 6 && history.All(x => x.Queue == queue) && history[0].File.EndsWith(".docx") && history[0].PreparedFile.EndsWith(".pdf") && history[0].Label.EndsWith(".pdf") && history[0].PrintedPages == 8, "Word source/history/staged format lost");
            Assert(history[2].Copies == 9 && history[0].BatchId != history[2].BatchId, "history parameters / batch identity wrong");
            Complete((Task)Invoke(form, "StartPrintBatch")!); Assert(calls.Count == 6, "finished batch replayed");
            RemoveAndReadd();
            Console.WriteLine("PASS native print UI: range dropdown and dialogs, draft/cancel, 25-to-31-page total, invalid input, refresh preservation, checkbox, compact footer, exact range arguments, stop/resume and history. No hardware.");
            void CheckSourceInUse()
            {
                var path = Path.Combine(output, "占用测试.pdf");
                File.Copy(files[1], path);
                using (var writer = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
                {
                    Invoke(form, "AddPrintFiles", (object)new[] { path });
                    Wait(() => batch.Items[^1].Preparation == DocumentPreparationState.Failed);
                }
                Refresh();
                var item = batch.Items[^1]; var row = grid.Rows[^1];
                Assert(item.SourceInUse && Equals(row.Cells[5].Value, "文件被占用") && Equals(row.Cells[6].Value, "处理"),
                    $"source sharing failure did not reach the affected row: {item.PreparationError}, {row.Cells[5].Value}, {row.Cells[6].Value}");
                Assert(item.PreparationError?.Contains("关闭正在打开或预览此文件的窗口") == true, "missing guidance to close the source");
                bool clicked = false;
                var popupWait = Stopwatch.StartNew();
                using var timer = new System.Windows.Forms.Timer { Interval = 40 };
                timer.Tick += (_, _) =>
                {
                    var dialog = GetLastActivePopup(form.Handle);
                    if (dialog == form.Handle || dialog == IntPtr.Zero) return;
                    var retry = FindWindowEx(dialog, IntPtr.Zero, "Button", "重新准备");
                    if (retry != IntPtr.Zero)
                    {
                        timer.Stop(); clicked = true; SendMessage(retry, 0x00F5, IntPtr.Zero, IntPtr.Zero); // BM_CLICK
                    }
                    else if (popupWait.Elapsed > TimeSpan.FromSeconds(5))
                    {
                        timer.Stop(); SendMessage(dialog, 0x0010, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE
                    }
                };
                void RetryRow()
                {
                    int generation = item.PreparationGeneration;
                    clicked = false; popupWait.Restart();
                    timer.Start(); ClickCell(grid, row.Index, 6); timer.Stop();
                    Assert(clicked, "source-in-use dialog has no working 重新准备 button");
                    Wait(() => item.PreparationGeneration > generation && item.Preparation == DocumentPreparationState.Ready);
                    Refresh();
                }
                RetryRow();
                Refresh();
                Assert(!item.SourceInUse && item.Document?.PageCount == 8 && Equals(row.Cells[6].Value, "预览") && calls.Count == 0,
                    "retry did not restore the row without submitting a print");
                item.RangeText = "8"; item.Copies = 3;
                using (var writer = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
                    Complete((Task)Invoke(form, "StartPrintBatch")!);
                Assert(item.FailureStage == PrintFailureStage.Preflight && item.SourceInUse && calls.Count == 0 && Equals(row.Cells[6].Value, "处理"),
                    "a source reopened after preparation was not recoverable from its row");
                File.Copy(files[3], path, overwrite: true);
                RetryRow();
                Assert(item.Document?.PageCount == 6 && item.Copies == 3 && item.FailureCode == PrintFailureCode.InvalidPageRange && calls.Count == 0,
                    $"a shorter replacement did not require reselection of the page range: pages={item.Document?.PageCount}, copies={item.Copies}, " +
                    $"range={item.RangeText}, failure={item.FailureCode}, focus={grid.CurrentCell?.RowIndex}/{grid.CurrentCell?.ColumnIndex}, submissions={calls.Count}");
                Wait(() => grid.CurrentCell == row.Cells[3]);
                Invoke(grid, "OnCellContentClick", new DataGridViewCellEventArgs(7, row.Index));
                Console.WriteLine("PASS source sharing violation at import and preflight, row recovery, shorter replacement requires new range, no print admission.");
            }
            void RemoveAndReadd()
            {
                Invoke(grid, "OnCellContentClick", new DataGridViewCellEventArgs(7, grid.Rows.Count - 1));
                Application.DoEvents(); Assert(batch.Items.Count == 5 && File.Exists(files[^1]), $"list removal: count={batch.Items.Count}, sourceExists={File.Exists(files[^1])}, busy={batch.IsRunning}");
                Invoke(form, "AddPrintFiles", (object)new[] { files[^1] }); Wait(() => batch.Items.Count == 6 && batch.Items[^1].Document != null);
            }
        }
        finally { Theme.PreviewDpi = 0; gate.TrySetResult(0); Complete((Task)Invoke(form, "Quit")!); }
    }
    static void CheckDocumentFailures(string folder)
    {
        Directory.CreateDirectory(folder);
        var preparation = new DocumentPreparation(folder);
        var invalidPdf = Path.Combine(folder, "bad.pdf"); File.WriteAllText(invalidPdf, "invalid PDF fixture");
        async Task Expect(string path, PrintFailureCode code)
        {
            try { await preparation.PrepareAsync(path, CancellationToken.None); }
            catch (PrintFailureException ex) when (ex.Code == code) { return; }
            throw new Exception($"Expected {code} for {Path.GetFileName(path)}");
        }
        Complete(Expect(invalidPdf, PrintFailureCode.DocumentUnreadable));
        Complete(Expect(Path.Combine(folder, "missing.pdf"), PrintFailureCode.SourceMissing));
        try { PrintFailures.ReadSource<object>(invalidPdf, () => throw new UnauthorizedAccessException()); }
        catch (PrintFailureException ex) { Assert(ex.Code == PrintFailureCode.SourceAccessDenied, "access denied was not identified"); }
        var marker = Path.Combine(folder, "word-support.json");
        File.WriteAllText(marker, "existing installation fixture");
        async Task CheckSupportFailure()
        {
            try { await WordSupport.InstallAsync(folder, invalidPdf); throw new Exception("Wrong package passed"); }
            catch (WordSupportInstallException ex) { Assert(ex.Message.Contains("配套的完整 ZIP"), "wrong package lacks guidance"); }
            try { await WordSupport.VerifyAndEnableAsync(folder, Path.Combine(folder, "incomplete-runtime")); throw new Exception("Incomplete runtime passed"); }
            catch (WordSupportInstallException ex) { Assert(ex.Message.Contains("自检未通过"), "self-test lacks install context"); }
            Assert(File.ReadAllText(marker) == "existing installation fixture", "failed Word self-test changed the installed marker");
        }
        Complete(CheckSupportFailure());
        Console.WriteLine("PASS unreadable and missing documents, access denial, offline support mismatch, and failed self-test preserves installation.");
    }
    static void CheckSubmissionFailures(string folder, PreparedDocument fixture)
    {
        var options = new PrintBatchSettings("USB Office Printer", "simplex");
        foreach (string failure in new[] { "before", "during", "history" })
        {
            var directory = Path.Combine(folder, failure); Directory.CreateDirectory(directory);
            var batch = new PrintBatch();
            var files = Enumerable.Range(1, 3).Select(i => Path.Combine(directory, i + ".pdf")).ToArray();
            foreach (string file in files) File.Copy(fixture.Path, file);
            batch.Add(files);
            foreach (var item in batch.Items) batch.CompletePreparation(item, batch.BeginPreparation(item), fixture, null);
            int launches = 0;
            var printer = new Printing(directory)
            {
                InstalledQueues = () => [options.PrinterQueue],
                SubmitProcess = _ => ++launches == 2 && failure == "during" ? Task.FromException<int>(new TimeoutException("fixture")) : Task.FromResult(0),
                SaveRecords = (path, records) =>
                {
                    if (records.Count == 2 && (failure == "before" || failure == "history" && launches == 2)) throw new IOException("fixture write failure");
                    Json.Save(path, records);
                }
            };
            Complete(batch.RunPreparedAsync(options, DocumentPreparation.VerifyAsync, printer.PrintAsync));
            var expected = failure switch { "before" => PrintItemState.Failed, "during" => PrintItemState.Uncertain, _ => PrintItemState.Submitted };
            Assert(batch.Items[0].State == PrintItemState.Submitted && batch.Items[1].State == expected && batch.Items[2].State == PrintItemState.Pending,
                $"admission state or stop boundary incorrect for {failure}");
            Assert(launches == (failure == "before" ? 1 : 2) && batch.Items[1].ReviewQueue == options.PrinterQueue && batch.Items[1].ReviewLabel == printer.Records[1].Label,
                "incorrect component invocation or reviewed task identity");
            if (failure == "history")
            {
                Complete(batch.RunPreparedAsync(options, DocumentPreparation.VerifyAsync, printer.PrintAsync));
                Assert(launches == 3 && batch.SubmittedCount == 3 && printer.Records.Count == 3, "continuation replayed a submitted file");
            }
        }
        Console.WriteLine("PASS before-submit failure, unknown admission and successful admission with failed history, with no replay.");
    }
}
