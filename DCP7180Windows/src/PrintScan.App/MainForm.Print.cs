using PrintScan.Core;

namespace PrintScan.App;

internal sealed partial class MainForm
{
    readonly SemaphoreSlim printPreparationGate = new(1);
    readonly Dictionary<Guid, CancellationTokenSource> printPreparations = [];
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<string, CancellationToken, Task<PreparedDocument>> PreparePrintDocument { get; set; } = null!;
    PrintFileGrid? printFileGrid;
    bool installingWord;
    string printImportSummary = "";
    readonly List<string> printImportDetails = [];

    void AddPrintFiles(IEnumerable<string> paths)
    {
        if (printingNow) return;
        var imported = new List<string>(); int duplicates = 0;
        var known = printBatch.Items.Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        printImportDetails.Clear();
        foreach (string path in paths)
        {
            try
            {
                var files = Directory.Exists(path) ? Directory.EnumerateFiles(path).OrderBy(x => Path.GetFileName(x), StringComparer.OrdinalIgnoreCase) : new[] { path }.AsEnumerable();
                foreach (var file in files)
                {
                    string name = Path.GetFileName(file);
                    try
                    {
                        if (name.StartsWith("~$", StringComparison.Ordinal)) { printImportDetails.Add($"{name} — Word 临时文件"); continue; }
                        if (!PrintBatch.Supported(file)) { printImportDetails.Add($"{name} — 格式不支持"); continue; }
                        if (File.Exists(file) && (File.GetAttributes(file) & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                        { printImportDetails.Add($"{name} — 隐藏文件或系统文件"); continue; }
                        string full = Path.GetFullPath(file);
                        if (!known.Add(full)) { duplicates++; printImportDetails.Add($"{name} — 已在列表"); continue; }
                        imported.Add(full);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                    { printImportDetails.Add($"{name} — 无法读取文件路径"); }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            { printImportDetails.Add($"{Path.GetFileName(Path.TrimEndingDirectorySeparator(path))} — 无法读取路径"); }
        }
        int added = printBatch.Add(imported);
        printImportSummary = printImportDetails.Count > 0
            ? $"已添加 {added} 个，已跳过 {printImportDetails.Count - duplicates} 个" + (duplicates > 0 ? $"，{duplicates} 个已在列表" : "") : "";
        if (!printBatch.Items.Any(x => x.Path == selectedFile)) selectedFile = printBatch.Items.FirstOrDefault()?.Path ?? "";
        foreach (var item in printBatch.Items.Where(x => x.Preparation == DocumentPreparationState.Queued).ToArray()) _ = PreparePrintItem(item);
        if (printImportSummary.Length > 0) SetNotice(printImportSummary + "。详细原因见“查看跳过项”。");
        RefreshViews();
    }
    async Task PreparePrintItem(PrintBatchItem item)
    {
        if (printPreparations.ContainsKey(item.Id) || quitting || !item.Pending) return;
        var cancellation = new CancellationTokenSource(); printPreparations[item.Id] = cancellation; bool entered = false;
        int generation = -1;
        try
        {
            await printPreparationGate.WaitAsync(cancellation.Token); entered = true;
            while (printingNow) await Task.Delay(100, cancellation.Token);
            if (!printBatch.Items.Contains(item)) return;
            generation = printBatch.BeginPreparation(item);
            if (generation < 0) return;
            var document = await PreparePrintDocument(item.Path, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            printBatch.CompletePreparation(item, generation, document, null);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            CrashHandling.Record(ex, "print-prepare");
            var failure = ex as PrintFailureException ?? PrintFailures.Create(PrintFailureCode.Unknown, item.Path);
            if (generation >= 0) printBatch.CompletePreparation(item, generation, null, failure.Message, failure.Code);
        }
        finally
        {
            printPreparations.Remove(item.Id); if (entered) printPreparationGate.Release(); cancellation.Dispose();
            if (!IsDisposed && !quitting) RefreshViews();
        }
        if (item.FailureCode == PrintFailureCode.InvalidPageRange && IsHandleCreated && !IsDisposed)
        {
            BeginInvoke(() =>
            {
                if (navigation.SelectedIndex == 1 && item.FailureCode == PrintFailureCode.InvalidPageRange)
                    printFileGrid?.FocusItem(item, "range");
            });
        }
    }
    void RemovePrintItems(IEnumerable<PrintBatchItem> items)
    {
        if (printingNow) return;
        var selection = items.ToArray();
        foreach (var item in selection) if (printPreparations.TryGetValue(item.Id, out var cancellation)) cancellation.Cancel();
        printBatch.Remove(selection.Select(x => x.Path)); selectedFile = printBatch.Items.FirstOrDefault()?.Path ?? ""; RefreshViews();
    }
    async Task ChoosePrintFile()
    {
        if (printingNow) return;
        using var dialog = new OpenFileDialog { Filter = "打印文档和图片|*.pdf;*.doc;*.docx;*.jpg;*.jpeg;*.png;*.tif;*.tiff", Title = "添加打印文件", Multiselect = true };
        if (dialog.ShowDialog(this) == DialogResult.OK) AddPrintFiles(dialog.FileNames);
        await Task.CompletedTask;
    }
    async Task ChoosePrintFolder()
    {
        if (printingNow) return;
        using var dialog = new FolderBrowserDialog { Description = "添加文件夹中的文档和图片（不含子文件夹）", UseDescriptionForTitle = true };
        if (dialog.ShowDialog(this) == DialogResult.OK) AddPrintFiles([dialog.SelectedPath]);
        await Task.CompletedTask;
    }
    async Task InstallWordSupport()
    {
        if (printingNow || installingWord) return;
        using var dialog = new OpenFileDialog { Title = "安装离线 Word 支持包", Filter = "Word 支持包|*.zip", Multiselect = false };
        while (dialog.ShowDialog(this) == DialogResult.OK)
        {
            installingWord = true; SetNotice("正在校验 Word 支持包并检查文档转换，请稍候…"); RefreshViews();
            try
            {
                await WordSupport.InstallAsync(directory, dialog.FileName);
                SetNotice("Word 支持已启用。");
                foreach (var item in printBatch.Items.Where(x => x.Pending && x.FailureCode is PrintFailureCode.WordSupportRequired or PrintFailureCode.WordSupportMissing).ToArray())
                    _ = PreparePrintItem(item);
                return;
            }
            catch (Exception ex)
            {
                var log = CrashHandling.Record(ex, "install-word-support");
                var retry = new TaskDialogButton("重新选择支持包…");
                var diagnose = new TaskDialogButton("查看诊断", enabled: log != null);
                var choice = ShowRecovery("Word 支持安装失败", Path.GetFileName(dialog.FileName),
                    ex is WordSupportInstallException ? ex.Message : "无法读取或安装 Word 支持包。请检查 ZIP 文件和本机存储后重试。", retry, diagnose);
                if (choice == diagnose) OpenDiagnostic(log);
                if (choice != retry) return;
            }
            finally { installingWord = false; RefreshViews(); }
        }
    }
    async Task PreviewPrintItem(PrintBatchItem item)
    {
        if (item.HasFailure) await HandlePrintFailure(item);
        else if (item.Document != null && File.Exists(item.Document.Path)) DocumentPreparation.Preview(item.Document);
        else if (item.Document != null && item.Pending && !printingNow)
        {
            var retry = new TaskDialogButton("重新准备");
            if (ShowRecovery("准备结果已失效", Path.GetFileName(item.Path), "请重新准备，再核对页码。", retry) == retry)
                await PreparePrintItem(item);
        }
    }
    async Task RetryPrintItem()
    {
        if (printFileGrid?.CurrentRow?.Tag is PrintBatchItem item && item.HasFailure) await HandlePrintFailure(item);
    }
    async Task HandlePrintFailure(PrintBatchItem item)
    {
        string name = Path.GetFileName(item.Path), detail = item.Error ?? item.PreparationError ?? item.Status;
        bool canAct = !printingNow && !installingWord;
        if (item.State is PrintItemState.Submitted or PrintItemState.Uncertain)
        {
            var queue = new TaskDialogButton("查看打印队列");
            var review = new TaskDialogButton("核对后重新准备", enabled: canAct);
            detail += $"\n\n打印队列：{item.ReviewQueue ?? "未知"}\n任务标识：{item.ReviewLabel ?? "未知"}";
            var buttons = item.State == PrintItemState.Uncertain ? new[] { queue, review } : [queue];
            var choice = ShowRecovery(item.Status, name, detail, buttons);
            if (choice == queue) OpenPrintQueue(item.ReviewQueue);
            if (choice != review || !canAct || MessageBox.Show(this,
                "请核对队列和实际出纸。若已有部分出纸，请核对需要重打的页码和份数。确认重新准备此文件？",
                "核对后重新准备", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        }
        else
        {
            string action = item.FailureCode switch
            {
                PrintFailureCode.SourceMissing or PrintFailureCode.SourceAccessDenied or PrintFailureCode.DocumentUnreadable or PrintFailureCode.PasswordRequired or PrintFailureCode.WordConversion => "添加文件…",
                PrintFailureCode.WordSupportRequired => "安装 Word 支持…",
                PrintFailureCode.WordSupportMissing => "修复 Word 支持…",
                PrintFailureCode.InvalidPageRange => "设置页码",
                _ => "重新准备"
            };
            var primary = new TaskDialogButton(action, enabled: canAct);
            var diagnosis = new TaskDialogButton("查看诊断");
            var choice = ShowRecovery(item.Status, name, detail, primary, diagnosis);
            if (choice == diagnosis) OpenDiagnostic();
            if (choice != primary || !canAct) return;
            switch (item.FailureCode)
            {
                case PrintFailureCode.SourceMissing or PrintFailureCode.SourceAccessDenied or PrintFailureCode.DocumentUnreadable or PrintFailureCode.PasswordRequired or PrintFailureCode.WordConversion:
                    await ChoosePrintFile(); return;
                case PrintFailureCode.WordSupportRequired or PrintFailureCode.WordSupportMissing:
                    await InstallWordSupport(); return;
                case PrintFailureCode.InvalidPageRange:
                    printFileGrid?.FocusItem(item, "range", openRange: true); return;
            }
        }
        if (item.State is PrintItemState.Failed or PrintItemState.Uncertain) printBatch.ResetAfterReview(item);
        await PreparePrintItem(item);
    }
    TaskDialogButton ShowRecovery(string title, string heading, string detail, params TaskDialogButton[] buttons)
    {
        var close = new TaskDialogButton("关闭");
        var page = new TaskDialogPage { Caption = title, Heading = heading, Text = detail, Icon = TaskDialogIcon.Warning, AllowCancel = true, DefaultButton = close };
        foreach (var button in buttons) page.Buttons.Add(button);
        page.Buttons.Add(close);
        return TaskDialog.ShowDialog(this, page);
    }
    void OpenPrintQueue(string? queue)
    {
        if (Printing.OpenQueue(queue)) return;
        var button = new TaskDialogButton("打开 Windows 打印设置");
        if (ShowRecovery("查看打印队列", "暂时无法直接打开队列", queue == null ? "请在 Windows 打印设置中查找本次使用的队列。" : $"请在 Windows 打印设置中查找“{queue}”。", button) == button)
            Processes.Open("ms-settings:printers");
    }
    async Task ApplyBatchCopies()
    {
        if (printingNow) return;
        var selected = printBatch.Items.Where(x => x.Selected && x.CanEdit).ToArray(); if (selected.Length == 0) return;
        using var dialog = new Form { Text = "批量设置", StartPosition = FormStartPosition.CenterParent, ClientSize = new(330, 140), FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, Font = Theme.Font() };
        var label = new Label { Text = $"将所选 {selected.Length} 个文件统一为", AutoSize = true, Location = new(18, 18) };
        var copies = new NumericUpDown { Minimum = 1, Maximum = 99, Value = selectedCopies, Location = new(18, 50), Width = 100, AccessibleName = "统一份数" };
        var apply = new Button { Text = "应用份数", DialogResult = DialogResult.OK, Location = new(210, 94), Size = new(100, 30) };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Location = new(100, 94), Size = new(100, 30) };
        dialog.Controls.AddRange([label, copies, apply, cancel]); dialog.AcceptButton = apply; dialog.CancelButton = cancel;
        if (dialog.ShowDialog(this) == DialogResult.OK) { selectedCopies = (int)copies.Value; foreach (var item in selected) item.Copies = selectedCopies; printBatch.Notify(); }
        await Task.CompletedTask;
    }
    async Task StartPrintBatch()
    {
        if (printingNow || printBatch.PendingCount == 0 || installingWord) return;
        if (printFileGrid != null && !printFileGrid.CommitParameters()) return;
        var options = new PrintBatchSettings(settings.PrinterIp, settings.PrinterQueue, settings.QueueBoundIp, new[] { "simplex", "duplexlong", "duplexshort" }[selectedSides]);
        SetNotice("");
        await printBatch.RunPreparedAsync(options, async job =>
        {
            try { await DocumentPreparation.VerifyAsync(job); }
            catch (Exception ex)
            {
                CrashHandling.Record(ex, "print-preflight:" + job.ItemId);
                if (ex is PrintFailureException) throw;
                throw PrintFailures.Create(PrintFailureCode.Unknown, job.SourcePath, ex);
            }
        }, printing.PrintAsync, () => CheckPrintDevice(options));
        recordsRevision++; RefreshViews();
    }
    async Task CheckPrintDevice(PrintBatchSettings options)
    {
        try { await printing.CheckPrinter(new Settings { PrinterIp = options.PrinterIp, PrinterQueue = options.PrinterQueue, QueueBoundIp = options.QueueBoundIp }); }
        catch (Exception ex)
        {
            CrashHandling.Record(ex, "print-device-check");
            if (ex is PrintFailureException) throw;
            throw new PrintFailureException(PrintFailureCode.PrinterUnavailable, "无法检测打印机。请检查电源、网络和队列设置后再检测。", ex);
        }
    }
    async Task RecheckPrintDevice()
    {
        var options = new PrintBatchSettings(settings.PrinterIp, settings.PrinterQueue, settings.QueueBoundIp, "");
        try { await CheckPrintDevice(options); printBatch.ClearDeviceFailure(); SetNotice("打印机连接检查通过，可以开始打印。"); }
        catch (PrintFailureException ex) { printBatch.ReportDeviceFailure(ex, options); }
    }
    UtilityPage PrintPage()
    {
        var page = new UtilityPage("批量打印") { WrapFooter = true };
        Help(page, "帮助", "添加 Word、PDF 或图片，点击每行页码范围选择全部页、指定单页或自定义范围。自定义可逐段选择起始页和结束页，重叠页码自动合并；点击应用范围后保存，取消保持原设置。页码按文件物理页序号计算。Word 支持包安装一次后可离线使用。\n\n按列表顺序逐个提交。移出列表不删除源文件。失败或需核对时暂停后续提交，不自动重打。停止后续提交不撤回已经进入 Windows 队列的任务。");
        var content = new Panel { BackColor = Theme.Surface }; page.SetFlexibleContent(content);
        var formats = Ui.Label("支持 PDF、Word（.doc / .docx）及图片", true);
        var word = ActionButton("安装 Word 支持…", InstallWordSupport, quiet: true);
        var add = ActionButton("添加文件", ChoosePrintFile, quiet: true); add.LeadingIcon = "document";
        var folder = ActionButton("添加文件夹", ChoosePrintFolder, quiet: true); folder.LeadingIcon = "folder";
        var remove = ActionButton("移出所选", () => { RemovePrintItems(printBatch.Items.Where(x => x.Selected)); return Task.CompletedTask; }, quiet: true);
        var retry = ActionButton("处理所选", RetryPrintItem, quiet: true);
        var skipped = ActionButton("查看跳过项", () => { ShowImportDetails(); return Task.CompletedTask; }, quiet: true);
        var toolbar = Ui.Actions(add, folder, remove, retry, skipped);
        var grid = new PrintFileGrid(printBatch); printFileGrid = grid;
        grid.PreviewRequested += async item => await PreviewPrintItem(item); grid.RemoveRequested += item => RemovePrintItems([item]);
        grid.CurrentCellChanged += (_, _) => { if (grid.CurrentRow?.Tag is PrintBatchItem item) selectedFile = item.Path; };
        var empty = Ui.Label("添加文件或将文档拖到这里", true); empty.TextAlign = ContentAlignment.MiddleCenter; empty.BackColor = Theme.Card;
        var rangeHelp = Ui.Label("选择打印页码；自定义支持多个范围。", true);
        var parameters = new FlowLayoutPanel { BackColor = Theme.Card, WrapContents = true, AutoScroll = false, Padding = new Padding(8), Margin = Padding.Empty };
        var printer = Ui.Field(""); printer.AccessibleName = "当前绑定打印机";
        var sides = Ui.Combo(["单面", "双面 · 长边翻转", "双面 · 短边翻转"], selectedSides); sides.AccessibleName = "打印方式";
        sides.SelectedIndexChanged += (_, _) => selectedSides = sides.SelectedIndex;
        var batch = ActionButton("批量设置", ApplyBatchCopies, quiet: true);
        var printerLabel = Ui.Label("打印机"); var paper = Ui.Field("A4"); var scale = Ui.Field("适合纸张");
        parameters.Controls.AddRange([printerLabel, printer, sides, paper, scale, batch]);
        var status = new StatusLine { AccessibleName = "批量打印状态" };
        var bind = ActionButton("绑定打印队列…", ChooseQueue, quiet: true);
        var detect = ActionButton("检测连接", RecheckPrintDevice, quiet: true);
        var problems = Ui.Button("查看问题", quiet: true);
        problems.Click += (_, _) =>
        {
            var item = printBatch.Items.FirstOrDefault(x => x.Selected && x.HasFailure) ?? printBatch.Items.FirstOrDefault(x => x.HasFailure);
            if (item != null) grid.FocusItem(item, "preview");
        };
        status.Actions.Controls.AddRange([bind, detect, problems]);
        content.Controls.AddRange([formats, word, toolbar, grid, empty, rangeHelp, parameters, status]);
        content.Layout += (_, _) =>
        {
            int px(int n) => Theme.Px(content, n);
            int w = content.Width, pad = px(4), settingsHeight = px(w < px(960) ? 86 : 46);
            int wordWidth = word.Visible ? word.GetPreferredSize(Size.Empty).Width : 0;
            formats.SetBounds(0, 0, Math.Max(1, w - wordWidth - pad), px(28)); word.SetBounds(w - wordWidth, 0, wordWidth, px(30));
            toolbar.SetBounds(0, px(32), w, px(38));
            int bottom = Math.Max(px(150), content.Height - settingsHeight - px(70));
            grid.SetBounds(0, px(76), w, Math.Max(px(68), bottom - px(76))); empty.Bounds = grid.Bounds;
            rangeHelp.SetBounds(0, bottom + px(3), w, px(24)); parameters.SetBounds(0, bottom + px(30), w, settingsHeight);
            status.SetBounds(0, parameters.Bottom + px(3), w, px(34));
            printerLabel.Size = new(px(64), px(30)); printer.Size = new(px(w < px(960) ? 210 : 260), px(30));
            sides.Size = new(px(158), px(30)); paper.Size = new(px(52), px(30)); scale.Size = new(px(92), px(30)); batch.Size = new(px(90), px(30));
            foreach (Control control in parameters.Controls) control.Margin = new Padding(0, 0, px(8), px(8));
        };
        void Drop(object? _, DragEventArgs e) { if (!printingNow && e.Data?.GetData(DataFormats.FileDrop) is string[] files) AddPrintFiles(files); }
        foreach (var target in new Control[] { content, grid, empty })
        {
            target.AllowDrop = true; target.DragEnter += (_, e) => e.Effect = !printingNow && e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
            target.DragDrop += Drop;
        }
        var submit = ActionButton("开始打印", StartPrintBatch, true);
        var stop = Ui.Button("停止后续提交"); stop.Click += (_, _) => printBatch.Stop(); page.Footer(stop, submit);
        page.Updates.Add(() =>
        {
            grid.RefreshItems(); empty.Visible = printBatch.Items.Count == 0; grid.Visible = !empty.Visible;
            bool support = WordSupport.Find(directory) != null;
            word.Visible = !support; word.Enabled = !printingNow && !installingWord; word.Text = installingWord ? "正在检查支持包…" : "安装 Word 支持…";
            formats.Text = support ? "支持 PDF、Word（.doc / .docx）及图片" : "PDF、图片可用 · Word 支持未启用";
            add.Enabled = folder.Enabled = remove.Enabled = batch.Enabled = sides.Enabled = !printingNow;
            remove.Enabled &= printBatch.Items.Any(x => x.Selected);
            retry.Visible = grid.CurrentRow?.Tag is PrintBatchItem current && current.HasFailure;
            retry.Enabled = !printingNow;
            skipped.Visible = printImportDetails.Count > 0;
            printer.Text = QueueBound ? settings.PrinterQueue : "未绑定打印队列";
            var selected = printBatch.Items.Where(x => x.Selected).ToArray();
            int failed = selected.Count(x => x.HasFailure);
            bool bindRequired = !QueueBound || printBatch.DeviceFailure == PrintFailureCode.QueueUnavailable;
            bind.Visible = !printingNow && bindRequired;
            detect.Visible = !printingNow && !bindRequired && printBatch.DeviceFailure != null;
            problems.Visible = !printingNow && !bind.Visible && !detect.Visible && printBatch.Items.Any(x => x.HasFailure);
            bool valid = selected.Length > 0 && !grid.HasInputErrors && selected.All(x => x.Pending && x.ValidationError == null && !x.HasFailure);
            submit.Visible = !printingNow; submit.Enabled = !bindRequired && printBatch.DeviceFailure == null && valid && !installingWord;
            submit.Text = $"{(printBatch.SubmittedCount > 0 ? "打印剩余" : "开始打印")}（{printBatch.PendingCount}）";
            stop.Visible = printingNow; stop.Enabled = !printBatch.StopRequested;
            stop.Text = printBatch.StopRequested ? "正在停止后续提交…" : "停止后续提交";
            page.FooterSummary.Text = printingNow ? printBatch.Message : $"已选 {printBatch.PendingCount} 个文件" + (!grid.HasInputErrors && printBatch.SelectedPageTotal is { } total ? $" · 共打印 {total} 页" : " · 页数待核对");
            page.FooterSummary.AutoEllipsis = true;
            string text = printingNow || printBatch.DeviceFailure != null ? printBatch.Message
                : bindRequired ? "请为当前打印机绑定 Windows 打印队列"
                : failed > 0 ? $"有 {failed} 个文件需处理，可取消勾选后打印其余文件"
                : printBatch.Error != null ? printBatch.Message
                : selected.Any(x => x.Document == null) ? "正在准备文档…"
                : !valid && selected.Length > 0 ? "请检查所选文件的页码或提交状态"
                : "开始前将核对文件与打印机连接";
            status.Set(text, warning: bindRequired || printBatch.Error != null || failed > 0, active: printingNow);
        });
        return page;
    }
    void ShowImportDetails()
    {
        using var dialog = new Form { Text = printImportSummary, Font = Font, StartPosition = FormStartPosition.CenterParent,
            ClientSize = new(Theme.Px(this, 570), Theme.Px(this, 300)), MinimizeBox = false, MaximizeBox = false };
        var list = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true, AccessibleName = "跳过的文件及原因" };
        list.Items.AddRange(printImportDetails.ToArray());
        var close = Ui.Button("关闭"); close.Dock = DockStyle.Bottom; close.DialogResult = DialogResult.Cancel;
        dialog.Controls.Add(list); dialog.Controls.Add(close); dialog.CancelButton = close; dialog.ShowDialog(this);
    }
}
