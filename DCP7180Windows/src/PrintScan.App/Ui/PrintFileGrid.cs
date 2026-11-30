using PrintScan.Core;

namespace PrintScan.App;

internal sealed class PrintFileGrid : DataGridView
{
    readonly PrintBatch batch;
    readonly PageRangeMenu ranges;
    readonly CheckBox all = new() { ThreeState = true, AutoCheck = false, AccessibleName = "勾选全部待打印文件", BackColor = Theme.Sidebar };
    bool updating;
    readonly Dictionary<(Guid Id, int Column), string> inputErrors = [];
    internal bool HasInputErrors => batch.Items.Any(x => x.Selected && inputErrors.Keys.Any(key => key.Id == x.Id));
    internal bool CommitParameters()
    {
        if (ranges.HasActiveEditor) return false;
        return CommitCopies() && !HasInputErrors;
    }
    bool CommitCopies()
    {
        if (IsCurrentCellInEditMode && CurrentCell is { OwningRow: { } row } cell && cell.ColumnIndex == 4 &&
            !ApplyValue(row, cell.ColumnIndex, EditingControl?.Text)) return false;
        return EndEdit() && !inputErrors.Keys.Any(key => key.Column == 4 && batch.Items.Any(x => x.Id == key.Id && x.Selected));
    }
    internal void ClearRangeError(Guid id) => inputErrors.Remove((id, 3));
    internal void SetRangeError(Guid id, string message) { inputErrors[(id, 3)] = message; RefreshItems(); }
    internal ContextMenuStrip RangePopup => ranges.Popup;
    internal bool HasRangeEditor => ranges.HasActiveEditor;
    internal event Action<PrintBatchItem>? PreviewRequested;
    internal event Action<PrintBatchItem>? RemoveRequested;
    internal PrintFileGrid(PrintBatch batch)
    {
        this.batch = batch; ranges = new(this, batch);
        AccessibleName = "批量打印文件"; AllowUserToAddRows = false; AllowUserToDeleteRows = false; AllowUserToResizeRows = false;
        RowHeadersVisible = false; MultiSelect = false; SelectionMode = DataGridViewSelectionMode.CellSelect;
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None; ScrollBars = ScrollBars.Both;
        BackgroundColor = Theme.Card; BorderStyle = BorderStyle.None; EnableHeadersVisualStyles = false;
        CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal; GridColor = Theme.Border;
        ColumnHeadersDefaultCellStyle.BackColor = Theme.Sidebar; ColumnHeadersDefaultCellStyle.ForeColor = Theme.Text;
        DefaultCellStyle.BackColor = Theme.Card; DefaultCellStyle.ForeColor = Theme.Text;
        DefaultCellStyle.SelectionBackColor = Theme.Selection; DefaultCellStyle.SelectionForeColor = Theme.Text;
        DefaultCellStyle.Padding = new Padding(8, 0, 8, 0); Font = Theme.Font(11); ColumnHeadersDefaultCellStyle.Font = Theme.Font(11, FontStyle.Bold);
        AdvancedColumnHeadersBorderStyle.Left = AdvancedColumnHeadersBorderStyle.Right = DataGridViewAdvancedCellBorderStyle.None;
        AdvancedColumnHeadersBorderStyle.Top = DataGridViewAdvancedCellBorderStyle.None; AdvancedColumnHeadersBorderStyle.Bottom = DataGridViewAdvancedCellBorderStyle.Single;
        Columns.Add(new DataGridViewCheckBoxColumn { Name = "selected", HeaderText = "", Frozen = true });
        Columns.Add(new DataGridViewTextBoxColumn { Name = "file", HeaderText = "文件名", ReadOnly = true, Frozen = true });
        Columns.Add(new DataGridViewTextBoxColumn { Name = "pages", HeaderText = "页数", ReadOnly = true });
        Columns.Add(new DataGridViewTextBoxColumn { Name = "range", HeaderText = "页码范围", ReadOnly = true });
        Columns.Add(new DataGridViewTextBoxColumn { Name = "copies", HeaderText = "份数" });
        Columns.Add(new DataGridViewTextBoxColumn { Name = "state", HeaderText = "状态", ReadOnly = true });
        Columns.Add(new DataGridViewLinkColumn { Name = "preview", HeaderText = "操作", ReadOnly = true, LinkColor = Theme.Accent, ActiveLinkColor = Theme.Accent, VisitedLinkColor = Theme.Accent });
        Columns.Add(new DataGridViewLinkColumn { Name = "remove", HeaderText = "", ReadOnly = true, LinkColor = Theme.Muted, ActiveLinkColor = Theme.Accent, VisitedLinkColor = Theme.Muted });
        foreach (DataGridViewColumn column in Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
        Columns[1].DefaultCellStyle.Padding = new Padding(28, 0, 6, 0);
        Columns[2].DefaultCellStyle.Alignment = Columns[4].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        Columns[3].ToolTipText = "选择全部页、指定单页或自定义范围"; Columns[4].ToolTipText = "点击输入 1–99 份";
        Controls.Add(all);
        all.Click += (_, _) =>
        {
            if (batch.IsRunning) return;
            bool check = all.CheckState != CheckState.Checked;
            foreach (var item in batch.Items.Where(x => x.State != PrintItemState.Submitted)) item.Selected = check;
            batch.Notify();
        };
        CurrentCellDirtyStateChanged += (_, _) => { if (CurrentCell?.ColumnIndex == 0 && IsCurrentCellDirty) CommitEdit(DataGridViewDataErrorContexts.Commit); };
        CellValueChanged += (_, e) =>
        {
            if (updating || e.RowIndex < 0 || batch.IsRunning) return;
            var row = Rows[e.RowIndex]; var item = (PrintBatchItem)row.Tag!;
            if (e.ColumnIndex == 0) item.Selected = Equals(row.Cells[0].Value, true);
            else if (e.ColumnIndex == 4) ApplyValue(row, e.ColumnIndex, row.Cells[e.ColumnIndex].Value?.ToString());
            else return;
            batch.Notify();
        };
        CellBeginEdit += (_, e) =>
        {
            var item = (PrintBatchItem)Rows[e.RowIndex].Tag!;
            e.Cancel = e.ColumnIndex == 3 || batch.IsRunning || item.State == PrintItemState.Submitted || (e.ColumnIndex != 0 && (!item.CanEdit || item.Document == null));
        };
        CellValidating += (_, e) =>
        {
            if (updating || e.RowIndex < 0 || e.ColumnIndex != 4 || Rows[e.RowIndex].Cells[e.ColumnIndex].ReadOnly) return;
            e.Cancel = !ApplyValue(Rows[e.RowIndex], e.ColumnIndex, e.FormattedValue?.ToString());
        };
        CellEndEdit += (_, e) => { if (e.RowIndex >= 0 && e.ColumnIndex == 4) ApplyValue(Rows[e.RowIndex], e.ColumnIndex, Rows[e.RowIndex].Cells[e.ColumnIndex].Value?.ToString()); batch.Notify(); RefreshItems(); };
        CellMouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || e.RowIndex < 0 || e.ColumnIndex is not (3 or 4)) return;
            var cell = Rows[e.RowIndex].Cells[e.ColumnIndex];
            if (e.ColumnIndex == 3) { if (CurrentCell == cell) OpenRange(cell); return; }
            // Validation can keep focus in the previous cell; only edit the cell actually clicked.
            if (CurrentCell != cell || cell.ReadOnly) return;
            if (!IsCurrentCellInEditMode) BeginEdit(true);
            if (EditingControl is TextBox editor) editor.SelectAll();
        };
        KeyDown += (_, e) =>
        {
            if (CurrentCell?.ColumnIndex == 3 && (e.KeyCode is Keys.F4 or Keys.Enter or Keys.Space || e.Alt && e.KeyCode == Keys.Down))
            { e.Handled = e.SuppressKeyPress = true; OpenRange(CurrentCell); }
        };
        Scroll += (_, _) => ranges.CloseMenu(); SizeChanged += (_, _) => ranges.CloseMenu();
        HandleCreated += (_, _) =>
        {
            if (FindForm() is { } owner) { owner.LocationChanged += CloseRangeMenu; owner.SizeChanged += CloseRangeMenu; owner.DpiChanged += (_, _) => ranges.CloseMenu(); }
        };
        CellContentClick += (_, e) =>
        {
            if (e.RowIndex < 0) return;
            var item = (PrintBatchItem)Rows[e.RowIndex].Tag!;
            if (e.ColumnIndex == 6) PreviewRequested?.Invoke(item);
            if (e.ColumnIndex == 7 && !batch.IsRunning) RemoveRequested?.Invoke(item);
        };
        CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && e.ColumnIndex is 1 or 5) PreviewRequested?.Invoke((PrintBatchItem)Rows[e.RowIndex].Tag!); };
        DataError += (_, e) => { if (e.RowIndex >= 0) Rows[e.RowIndex].ErrorText = "请输入有效的页码或 1–99 份。"; e.ThrowException = false; };
        CellPainting += (_, e) =>
        {
            if (e.RowIndex < 0) return;
            if (e.ColumnIndex is 3 or 4)
            {
                e.Paint(e.ClipBounds, DataGridViewPaintParts.Background | DataGridViewPaintParts.SelectionBackground | DataGridViewPaintParts.Border);
                var item = (PrintBatchItem)Rows[e.RowIndex].Tag!; int inset = Theme.Px(this, 7);
                var field = Rectangle.Inflate(e.CellBounds, -inset, -Theme.Px(this, 7));
                bool enabled = e.ColumnIndex == 3 ? PageRangeMenu.CanSelect(item) : item.CanEdit && item.Document != null;
                Theme.Outline(e.Graphics!, field, enabled ? Theme.Card : Theme.Sidebar, inputErrors.ContainsKey((item.Id, e.ColumnIndex)) ? Theme.Warning : CurrentCell == Rows[e.RowIndex].Cells[e.ColumnIndex] && Focused ? Theme.Accent : Theme.Border, Theme.Px(this, 4));
                var text = Rectangle.Inflate(field, -Theme.Px(this, 8), 0);
                if (e.ColumnIndex == 3)
                {
                    text.Width -= Theme.Px(this, 24); int x = field.Right - Theme.Px(this, 17), y = field.Top + field.Height / 2;
                    using var pen = new Pen(enabled ? Theme.Text : Theme.Muted, Math.Max(1, Theme.Px(this, 1)));
                    e.Graphics!.DrawLines(pen, [new(x - Theme.Px(this, 4), y - Theme.Px(this, 2)), new(x, y + Theme.Px(this, 2)), new(x + Theme.Px(this, 4), y - Theme.Px(this, 2))]);
                }
                TextRenderer.DrawText(e.Graphics!, e.FormattedValue?.ToString() ?? "", Font, text, enabled ? Theme.Text : Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | (e.ColumnIndex == 4 ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left));
                e.Handled = true; return;
            }
            if (e.ColumnIndex != 1) return;
            e.Paint(e.ClipBounds, e.PaintParts); var icon = UiIcons.Get("document", true);
            int size = Theme.Px(this, 16);
            if (icon != null) e.Graphics!.DrawImage(icon, e.CellBounds.Left + Theme.Px(this, 7), e.CellBounds.Top + (e.CellBounds.Height - size) / 2, size, size);
            e.Handled = true;
        };
        Layout += (_, _) => FitColumns();
    }
    void CloseRangeMenu(object? sender, EventArgs e) => ranges.CloseMenu();
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (CurrentCell?.ColumnIndex == 3 && keyData is Keys.F4 or Keys.Enter or Keys.Space or (Keys.Alt | Keys.Down))
        { OpenRange(CurrentCell); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }
    void OpenRange(DataGridViewCell cell)
    {
        if (cell.OwningRow?.Tag is not PrintBatchItem item || !PageRangeMenu.CanSelect(item) || !CommitCopies()) return;
        if (GetCellDisplayRectangle(3, cell.RowIndex, true).Width < Columns[3].Width) FirstDisplayedScrollingColumnIndex = 3;
        ranges.Show(item, GetCellDisplayRectangle(3, cell.RowIndex, true));
    }
    internal void FocusItem(PrintBatchItem item, string column, bool openRange = false)
    {
        var row = Rows.Cast<DataGridViewRow>().FirstOrDefault(x => x.Tag == item);
        if (row == null || IsCurrentCellInEditMode && !EndEdit()) return;
        var cell = row.Cells[column];
        Focus();
        CurrentCell = cell;
        if (openRange && CurrentCell == cell) OpenRange(cell);
    }
    bool ApplyValue(DataGridViewRow row, int column, string? text)
    {
        var item = (PrintBatchItem)row.Tag!;
        try
        {
            if (!int.TryParse(text, out int copies)) throw new ArgumentException("份数须为 1–99 的整数。"); item.Copies = copies;
            inputErrors.Remove((item.Id, column)); row.ErrorText = inputErrors.FirstOrDefault(x => x.Key.Id == item.Id).Value ?? ""; return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { inputErrors[(item.Id, column)] = row.ErrorText = ex.Message; return false; }
    }
    void FitColumns()
    {
        int rangeWidth = Math.Clamp((int)Math.Round(ClientSize.Width * 96.0 / Theme.Dpi(this)) - 320, 210, 280);
        int[] sizes = [36, 240, 64, rangeWidth, 80, 96, 70, 58];
        int spare = Math.Max(0, ClientSize.Width - Theme.Px(this, sizes.Sum() + 22));
        for (int i = 0; i < sizes.Length; i++) { int width = Theme.Px(this, sizes[i]) + (i == 1 ? spare : 0); if (Columns[i].Width != width) Columns[i].Width = width; }
        Columns[1].DefaultCellStyle.Padding = new Padding(Theme.Px(this, 28), 0, Theme.Px(this, 6), 0);
        ColumnHeadersHeight = Theme.Px(this, 38); RowTemplate.Height = Theme.Px(this, 44);
        foreach (DataGridViewRow row in Rows) row.Height = Theme.Px(this, 44);
        int box = Theme.Px(this, 18); all.SetBounds(Theme.Px(this, 10), (ColumnHeadersHeight - box) / 2, box, box);
    }
    internal void RefreshItems()
    {
        if (IsDisposed) return; updating = true;
        try
        {
            var ids = batch.Items.Select(x => x.Id).ToHashSet();
            foreach (var key in inputErrors.Keys.Where(x => !ids.Contains(x.Id)).ToArray()) inputErrors.Remove(key);
            foreach (DataGridViewRow row in Rows.Cast<DataGridViewRow>().ToArray()) if (row.Tag is PrintBatchItem item && !ids.Contains(item.Id)) Rows.Remove(row);
            var existing = Rows.Cast<DataGridViewRow>().ToDictionary(x => ((PrintBatchItem)x.Tag!).Id);
            foreach (var item in batch.Items)
            {
                if (!existing.TryGetValue(item.Id, out var row)) { row = Rows[Rows.Add()]; row.Tag = item; }
                string action = item.HasFailure ? "处理" : item.Document != null ? "预览" : "";
                object?[] values = [item.Selected, Path.GetFileName(item.Path), item.Document?.PageCount.ToString() ?? "—", PageRangeMenu.Summary(item), item.Copies, item.Status, action, "移出"];
                for (int c = 0; c < values.Length; c++) if (!(c == 4 && inputErrors.ContainsKey((item.Id, c))) && (CurrentCell != row.Cells[c] || !IsCurrentCellInEditMode)) if (!Equals(row.Cells[c].Value, values[c])) row.Cells[c].Value = values[c];
                row.Cells[0].ReadOnly = batch.IsRunning || item.State == PrintItemState.Submitted;
                row.Cells[3].ReadOnly = true; row.Cells[4].ReadOnly = !item.CanEdit || item.Document == null;
                row.Cells[3].ToolTipText = PageRangeMenu.Summary(item) + (PageRangeMenu.CanSelect(item) ? " · 单击或按 F4 选择" : "");
                row.Cells[1].ToolTipText = item.Path;
                row.Cells[5].ToolTipText = item.Error ?? item.PreparationError ?? item.Status;
                if (!IsCurrentCellInEditMode || CurrentCell?.OwningRow != row) row.ErrorText = item.Selected ? inputErrors.FirstOrDefault(x => x.Key.Id == item.Id).Value ?? item.Error ?? item.PreparationError ?? "" : "";
                row.Cells[5].Style.ForeColor = item.Error != null || item.PreparationError != null ? Theme.Warning : item.State == PrintItemState.Submitting ? Theme.Accent : Theme.Text;
            }
            var selectable = batch.Items.Where(x => x.State != PrintItemState.Submitted).ToArray();
            int count = selectable.Count(x => x.Selected);
            all.CheckState = count == 0 ? CheckState.Unchecked : count == selectable.Length ? CheckState.Checked : CheckState.Indeterminate;
            all.Enabled = !batch.IsRunning && selectable.Length > 0; FitColumns();
        }
        finally { updating = false; }
    }
    protected override void Dispose(bool disposing) { if (disposing) ranges.Dispose(); base.Dispose(disposing); }
}
