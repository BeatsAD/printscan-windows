using PrintScan.Core;

namespace PrintScan.App;

internal sealed class PageRangeDialog : Form
{
    readonly int pageCount;
    readonly PrintPageRangeMode mode;
    readonly Action<string> applySelection;
    readonly Func<bool> targetValid;
    readonly Label title = new(), subtitle = new(), firstHeader = new(), lastHeader = new(), hint = new(), note = new(), summaryCount = new(), summary = new(), error = new();
    readonly Panel rowsPanel = new() { AutoScroll = true }, summaryPanel = new();
    readonly List<RangeRow> rows = [];
    readonly Button close = new() { Text = "×", FlatStyle = FlatStyle.Flat, TabStop = false, AccessibleName = "关闭页码设置", CausesValidation = false };
    readonly UtilityButton add, cancel, apply;
    readonly System.Windows.Forms.Timer guard = new() { Interval = 250 };
    bool arranging, invalidTarget, tooLong;
    internal IReadOnlyList<RangeRow> DraftRows => rows;
    internal string SummaryText => summaryCount.Text + " " + summary.Text;
    internal bool CanApply => apply.Enabled;
    internal event Action? DraftChanged;

    internal PageRangeDialog(PrintBatchItem item, PrintPageRangeMode mode, Action<string> applySelection, Func<bool> targetValid)
    {
        this.mode = mode; this.applySelection = applySelection; this.targetValid = targetValid; pageCount = item.Document!.PageCount;
        AutoScaleMode = AutoScaleMode.None; Font = Theme.Font(11); BackColor = Theme.Card; ForeColor = Theme.Text;
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false;
        Text = mode == PrintPageRangeMode.Single ? "指定单页" : "自定义页码范围"; AccessibleName = Text;
        DoubleBuffered = true;
        title.Text = Text; title.Font = Theme.Font(14, FontStyle.Bold);
        title.BackColor = close.BackColor = Theme.Surface;
        subtitle.Text = $"{Path.GetFileName(item.Path)} · 共 {pageCount} 页"; subtitle.AutoEllipsis = true;
        firstHeader.Text = mode == PrintPageRangeMode.Single ? "页码" : "起始页"; lastHeader.Text = "结束页";
        firstHeader.TextAlign = lastHeader.TextAlign = ContentAlignment.MiddleCenter;
        firstHeader.Font = lastHeader.Font = Theme.Font(11, FontStyle.Bold);
        hint.Text = "单页请将起始页和结束页设为相同页码。"; hint.ForeColor = Theme.Muted;
        hint.Visible = mode == PrintPageRangeMode.Custom;
        note.Text = "仅应用于此文件"; note.ForeColor = Theme.Muted;
        summaryPanel.BackColor = SystemInformation.HighContrast ? Theme.Surface : Color.FromArgb(231, 240, 255);
        summaryCount.BackColor = summary.BackColor = summaryPanel.BackColor;
        summaryCount.TextAlign = summary.TextAlign = ContentAlignment.MiddleLeft;
        summaryCount.Font = Theme.Font(11, FontStyle.Bold); summaryCount.Padding = new(Theme.Px(this, 16), 0, 0, 0);
        summary.AccessibleName = "所选页码汇总"; summary.AutoEllipsis = true; summaryPanel.Controls.AddRange([summaryCount, summary]);
        summaryPanel.Paint += (_, e) => { if (summary.Text.Length == 0) return; using var pen = new Pen(Theme.Border); int x = summaryCount.Right + Theme.Px(this, 6); e.Graphics.DrawLine(pen, x, Theme.Px(this, 12), x, summaryPanel.Height - Theme.Px(this, 12)); };
        error.ForeColor = Theme.Warning; error.AccessibleName = "范围设置错误"; error.AutoEllipsis = true;
        close.FlatAppearance.BorderSize = 0; close.Font = Theme.Font(17);
        add = Ui.Button("＋ 添加范围", quiet: true); add.AccessibleName = "添加范围";
        cancel = Ui.Button("取消"); cancel.DialogResult = DialogResult.Cancel; cancel.CausesValidation = false;
        apply = Ui.Button("应用范围", primary: true); apply.AccessibleName = "应用范围";
        Controls.AddRange([title, subtitle, firstHeader, lastHeader, rowsPanel, add, hint, summaryPanel, error, note, cancel, apply, close]);
        lastHeader.Visible = add.Visible = mode == PrintPageRangeMode.Custom;
        AcceptButton = apply; CancelButton = cancel; close.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        add.Click += (_, _) => AddDraft(); apply.Click += (_, _) => ApplyDraft();
        guard.Tick += (_, _) => { if (!targetValid()) { invalidTarget = true; RefreshDraft(); } };
        var work = Screen.PrimaryScreen!.WorkingArea;
        ClientSize = new(Math.Min(Theme.Px(this, 560), work.Width - Theme.Px(this, 24)), Math.Min(Theme.Px(this, mode == PrintPageRangeMode.Single ? 320 : 490), work.Height - Theme.Px(this, 24)));
        IReadOnlyList<PageInterval> intervals;
        try { intervals = PageSelection.Parse(item.RangeText, pageCount).Intervals; }
        catch (ArgumentException) { intervals = [new(1, pageCount)]; }
        if (mode == PrintPageRangeMode.Single)
        {
            int page = intervals.Count == 1 && intervals[0].First == intervals[0].Last ? intervals[0].First : 1;
            AddRow(page, page);
        }
        else foreach (var interval in intervals) AddRow(interval.First, interval.Last);
        Shown += (_, _) => { guard.Start(); rows[0].First.FocusInput(); };
        FormClosed += (_, _) => guard.Stop();
        RefreshDraft();
    }
    protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ClassStyle |= 0x20000; return p; } }
    internal void AddDraft()
    {
        if (!add.Enabled) return;
        rows[^1].TryRange(out var previous);
        int next = (int)Math.Min(pageCount, (long)previous.Last + 1);
        var row = AddRow(next, next); RefreshDraft(); rowsPanel.ScrollControlIntoView(row); row.First.FocusInput();
    }
    RangeRow AddRow(int first, int last)
    {
        var row = new RangeRow(pageCount, first, last, mode == PrintPageRangeMode.Single);
        rows.Add(row); rowsPanel.Controls.Add(row);
        row.Changed += RefreshDraft;
        row.RemoveRequested += () =>
        {
            if (rows.Count == 1) return;
            int index = rows.IndexOf(row); rows.Remove(row); rowsPanel.Controls.Remove(row); row.Dispose();
            RefreshDraft(); var next = rows[Math.Min(index, rows.Count - 1)]; rowsPanel.ScrollControlIntoView(next); next.First.FocusInput();
        };
        return row;
    }
    bool TryDraft(out string canonical, out PageSelection? selection)
    {
        canonical = ""; selection = null; tooLong = false; bool valid = true;
        var parts = new List<string>();
        foreach (var row in rows)
        {
            bool ok = row.TryRange(out var interval); valid &= ok;
            if (ok) parts.Add(interval.First == interval.Last ? interval.First.ToString(System.Globalization.CultureInfo.InvariantCulture) : $"{interval.First}-{interval.Last}");
        }
        if (!valid) return false;
        canonical = string.Join(",", parts);
        if (canonical.Length > PageSelection.MaxInputLength) { tooLong = true; return false; }
        selection = PageSelection.Parse(canonical, pageCount); canonical = selection.Canonical;
        return true;
    }
    void RefreshDraft()
    {
        bool valid = TryDraft(out _, out var pages);
        foreach (var row in rows) row.SetPosition(rows.IndexOf(row) + 1, rows.Count > 1);
        apply.Enabled = valid && !invalidTarget;
        add.Enabled = apply.Enabled && mode == PrintPageRangeMode.Custom && string.Join(",", rows.Select(r => r.First.DraftText + "-" + r.Last.DraftText)).Length + 24 <= PageSelection.MaxInputLength;
        summaryCount.Text = valid ? $"已选 {pages!.Count} 页" : "有范围需修正";
        summary.Text = valid ? PageRangeMenu.FormatPages(pages!.Canonical) : "";
        summaryCount.ForeColor = summary.ForeColor = valid ? Theme.Text : Theme.Warning;
        error.Text = invalidTarget ? "文件状态已变化，请取消后重新设置页码。" : tooLong ? "范围过多，请移除部分范围后应用。" :
            valid ? mode == PrintPageRangeMode.Custom && !add.Enabled ? "已达可添加范围上限，可调整或移除现有范围。" : "" : "请修正标记的范围；页码须为有效整数，起始页不能大于结束页。";
        PerformLayout(); DraftChanged?.Invoke();
    }
    internal void ApplyDraft()
    {
        if (!TryDraft(out string canonical, out _) || invalidTarget || !targetValid()) { invalidTarget |= !targetValid(); RefreshDraft(); return; }
        try { applySelection(canonical); DialogResult = DialogResult.OK; Close(); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { invalidTarget = true; RefreshDraft(); error.Text = ex.Message; }
    }
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e); if (apply == null || arranging) return; arranging = true;
        try
        {
            int px(int n) => Theme.Px(this, n);
            bool compact = Height < px(mode == PrintPageRangeMode.Single ? 310 : 450), single = mode == PrintPageRangeMode.Single;
            int margin = px(20), width = ClientSize.Width, height = ClientSize.Height;
            title.SetBounds(margin, px(compact ? 8 : 12), width - px(70), px(32));
            close.SetBounds(width - px(42), px(8), px(30), px(30));
            subtitle.SetBounds(margin, px(compact ? 42 : 54), width - margin * 2, px(26));
            int rowsTop = px(compact ? 96 : 132), footerTop = height - px(compact ? 48 : 60);
            int summaryTop = footerTop - px(compact ? 62 : 78), summaryHeight = px(compact ? 38 : 50);
            int hintTop = summaryTop - px(32), addTop = hintTop - px(36);
            int listBottom = single ? summaryTop - px(30) : addTop - px(4);
            rowsPanel.SetBounds(margin, rowsTop, width - margin * 2, Math.Max(px(36), listBottom - rowsTop));
            int top = rowsPanel.AutoScrollPosition.Y, rowWidth = Math.Max(1, rowsPanel.ClientSize.Width - SystemInformation.VerticalScrollBarWidth);
            foreach (var row in rows) { row.SetBounds(0, top, rowWidth, px(compact ? row.HasError ? 64 : 38 : row.HasError ? 70 : 46)); top += row.Height; }
            rowsPanel.AutoScrollMinSize = new(0, Math.Max(0, top - rowsPanel.AutoScrollPosition.Y));
            if (rows.Count > 0)
            {
                rows[0].PerformLayout();
                var first = rows[0].First.Bounds; var last = rows[0].Last.Bounds;
                firstHeader.SetBounds(margin + first.X, rowsTop - px(34), first.Width, px(26));
                lastHeader.SetBounds(margin + last.X, rowsTop - px(34), last.Width, px(26));
            }
            add.SetBounds(margin, addTop, px(135), px(32)); hint.SetBounds(margin, hintTop, width - margin * 2, px(28));
            summaryPanel.SetBounds(margin, summaryTop, width - margin * 2, summaryHeight);
            int countWidth = Math.Max(px(120), Theme.TextSize(summaryCount, summaryCount.Text).Width + px(40));
            summaryCount.SetBounds(0, 0, countWidth, summaryHeight); summary.SetBounds(countWidth + px(28), 0, Math.Max(1, summaryPanel.Width - countWidth - px(36)), summaryHeight);
            summaryPanel.Invalidate();
            error.SetBounds(margin, summaryTop + summaryHeight + px(2), width - margin * 2, px(22));
            note.SetBounds(margin, footerTop, Math.Max(1, width - px(270)), px(36));
            cancel.SetBounds(width - px(240), footerTop, px(102), px(36)); apply.SetBounds(width - px(122), footerTop, px(102), px(36));
        }
        finally { arranging = false; }
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e); using var fill = new SolidBrush(Theme.Surface); e.Graphics.FillRectangle(fill, 0, 0, Width, Theme.Px(this, 44));
        using var pen = new Pen(Theme.Border); e.Graphics.DrawLine(pen, 0, Theme.Px(this, 44), Width, Theme.Px(this, 44)); e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }
    protected override void Dispose(bool disposing) { if (disposing) guard.Dispose(); base.Dispose(disposing); }

    internal sealed class RangeRow : Panel
    {
        internal PageNumberPicker First { get; }
        internal PageNumberPicker Last { get; }
        readonly Label separator = new() { Text = "至", TextAlign = ContentAlignment.MiddleCenter }, warning = new() { ForeColor = Theme.Warning, AutoEllipsis = true };
        readonly Button remove = new RemoveRangeButton();
        readonly int maximum;
        readonly bool single;
        internal bool HasError => warning.Text.Length > 0;
        internal event Action? Changed;
        internal event Action? RemoveRequested;
        internal RangeRow(int maximum, int first, int last, bool single)
        {
            this.maximum = maximum; this.single = single; BackColor = Theme.Card; Font = Theme.Font(11);
            First = new(maximum, first, "起始页"); Last = new(maximum, last, "结束页");
            Controls.AddRange([First, Last, separator, remove, warning]); Last.Visible = separator.Visible = remove.Visible = !single;
            First.DraftChanged += () => Changed?.Invoke(); Last.DraftChanged += () => Changed?.Invoke();
            remove.FlatAppearance.BorderSize = 0; remove.ForeColor = Theme.Muted; remove.Font = Theme.Font(16); remove.Click += (_, _) => RemoveRequested?.Invoke();
        }
        sealed class RemoveRangeButton : Button
        {
            internal RemoveRangeButton() { FlatStyle = FlatStyle.Flat; CausesValidation = false; Cursor = Cursors.Hand; }
            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(BackColor); e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using var pen = new Pen(Enabled ? Theme.Muted : Theme.Border, Math.Max(1, Theme.Px(this, 1)));
                int r = Theme.Px(this, 8), d = Theme.Px(this, 3), x = Width / 2, y = Height / 2;
                e.Graphics.DrawEllipse(pen, x - r, y - r, r * 2, r * 2); e.Graphics.DrawLine(pen, x - d, y - d, x + d, y + d); e.Graphics.DrawLine(pen, x - d, y + d, x + d, y - d);
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle);
            }
        }
        internal bool TryRange(out PageInterval interval)
        {
            bool firstValid = First.TryGetPage(out int first), lastValid = single ? firstValid : Last.TryGetPage(out _);
            int last = first; if (!single) Last.TryGetPage(out last);
            bool order = firstValid && lastValid && first <= last;
            First.MarkInvalid(!firstValid); Last.MarkInvalid(!lastValid || firstValid && lastValid && !order);
            warning.Text = !firstValid || !lastValid ? $"请选择 1–{maximum} 之间的整数页码。" : !order ? "结束页不能小于起始页。" : "";
            interval = new(first, last); return firstValid && lastValid && order;
        }
        internal void SetPosition(int position, bool canRemove)
        {
            First.SetName(single ? "页码" : $"第 {position} 段起始页");
            Last.SetName($"第 {position} 段结束页"); remove.AccessibleName = $"移除第 {position} 段"; remove.Enabled = canRemove;
        }
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e); if (First == null) return;
            int px(int n) => Theme.Px(this, n);
            int pickerWidth = Math.Min(px(110), Math.Max(px(65), (Width - px(100)) / 3));
            int group = Math.Min(Width - px(16), px(370)), left = Math.Max(px(4), (Width - group) / 2), pickerHeight = px(34);
            if (single) First.SetBounds((Width - pickerWidth) / 2, px(2), pickerWidth, pickerHeight);
            else
            {
                int lastX = left + group - pickerWidth - px(60);
                First.SetBounds(left, px(2), pickerWidth, pickerHeight); Last.SetBounds(lastX, px(2), pickerWidth, pickerHeight);
                separator.SetBounds(left + pickerWidth, px(2), Math.Max(px(22), lastX - left - pickerWidth), pickerHeight);
                remove.SetBounds(left + group - px(30), px(1), px(28), pickerHeight);
            }
            warning.SetBounds(px(8), pickerHeight + px(4), Width - px(16), px(27));
        }
    }
}
