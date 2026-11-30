using PrintScan.Core;

namespace PrintScan.App;

internal sealed class PageRangeMenu : IDisposable
{
    readonly PrintFileGrid grid;
    readonly PrintBatch batch;
    readonly ContextMenuStrip popup = new() { ShowImageMargin = true, BackColor = Theme.Card };
    PageRangeDialog? dialog;
    bool opening, disposed;
    internal bool HasActiveEditor => opening || dialog != null;
    internal ContextMenuStrip Popup => popup;
    internal PageRangeMenu(PrintFileGrid grid, PrintBatch batch)
    {
        this.grid = grid; this.batch = batch;
        popup.Renderer = new ToolStripProfessionalRenderer(new MenuColors());
        popup.Closed += (_, _) => { if (!disposed && grid.IsHandleCreated) grid.BeginInvoke(() => { if (!disposed && !popup.Visible && !HasActiveEditor && grid.CanFocus) grid.Focus(); }); };
    }
    internal static string FormatPages(string canonical) => canonical.Replace("-", "–").Replace(",", "、");
    internal static string Summary(PrintBatchItem item)
    {
        if (item.Document == null) return item.Preparation == DocumentPreparationState.Failed ? "不可用" : "准备中…";
        if (item.ValidationError != null && item.Pending) return "范围需重新确认";
        if (item.Document.PageCount == 1) return "全部（1页）";
        return item.RangeMode switch
        {
            PrintPageRangeMode.All => $"全部（1–{item.Document.PageCount}）",
            PrintPageRangeMode.Single => $"第 {item.RangeText} 页",
            _ => "自定义：" + FormatPages(item.RangeText)
        };
    }
    internal static bool CanSelect(PrintBatchItem item) => item.CanEdit && item.Preparation == DocumentPreparationState.Ready && item.Document != null && (item.Document.PageCount > 1 || item.ValidationError != null);
    internal void CloseMenu() { if (!disposed && popup.Visible) popup.Close(ToolStripDropDownCloseReason.CloseCalled); }
    internal void Show(PrintBatchItem item, Rectangle cellBounds)
    {
        if (disposed || HasActiveEditor || !CanSelect(item)) return;
        CloseMenu(); popup.Items.Clear();
        Guid id = item.Id; int generation = item.PreparationGeneration; var document = item.Document!;
        bool valid() => !disposed && !grid.IsDisposed && batch.Items.Contains(item) && CanSelect(item) && item.PreparationGeneration == generation && item.Document == document;
        string[] choices = [$"全部页（1–{document.PageCount}）", "指定单页…", "自定义范围…"];
        popup.Font = grid.Font; popup.ForeColor = Theme.Text;
        int inset = Theme.Px(grid, 7), width = cellBounds.Width - inset * 2;
        popup.MinimumSize = new(width, 0);
        for (int i = 0; i < choices.Length; i++)
        {
            var mode = (PrintPageRangeMode)i;
            var entry = new ToolStripMenuItem(choices[i]) { Checked = item.RangeMode == mode, AutoSize = false, Size = new(width - Theme.Px(grid, 8), Theme.Px(grid, 32)), Enabled = mode == PrintPageRangeMode.All || document.PageCount > 1 };
            entry.Click += (_, _) =>
            {
                if (!valid()) return;
                if (mode == PrintPageRangeMode.All)
                {
                    try { batch.ApplyPageRange(id, mode, "全部", generation); grid.ClearRangeError(id); batch.Notify(); }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { grid.SetRangeError(id, ex.Message); }
                    return;
                }
                opening = true;
                grid.BeginInvoke(() =>
                {
                    if (!valid()) { opening = false; return; }
                    var owner = grid.FindForm(); if (owner == null || owner.IsDisposed) { opening = false; return; }
                    try
                    {
                        using var editor = new PageRangeDialog(item, mode, text => batch.ApplyPageRange(id, mode, text, generation), valid);
                        dialog = editor;
                        using var shade = new RangeShade { Bounds = owner.RectangleToScreen(owner.ClientRectangle), BackColor = Color.FromArgb(40, 54, 78), Opacity = SystemInformation.HighContrast ? 0 : .13 };
                        shade.Show(owner);
                        if (editor.ShowDialog(owner) == DialogResult.OK) { grid.ClearRangeError(id); batch.Notify(); }
                    }
                    finally
                    {
                        dialog = null; opening = false;
                        if (!grid.IsDisposed) { grid.RefreshItems(); if (grid.CanFocus) grid.Focus(); }
                    }
                });
            };
            popup.Items.Add(entry);
        }
        popup.Show(grid, new Point(cellBounds.Left + inset, cellBounds.Bottom - inset));
    }
    public void Dispose()
    {
        if (disposed) return; disposed = true;
        if (dialog is { IsDisposed: false }) { dialog.DialogResult = DialogResult.Cancel; dialog.Close(); }
        popup.Dispose();
    }
    sealed class MenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Theme.Card;
        public override Color ImageMarginGradientBegin => Theme.Card;
        public override Color ImageMarginGradientMiddle => Theme.Card;
        public override Color ImageMarginGradientEnd => Theme.Card;
        public override Color MenuItemSelected => Theme.Selection;
        public override Color MenuItemBorder => Theme.Selection;
        public override Color MenuBorder => Theme.Border;
        public override Color CheckBackground => Theme.Selection;
        public override Color CheckSelectedBackground => Theme.Selection;
    }
    sealed class RangeShade : Form
    {
        internal RangeShade() { FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; }
        protected override bool ShowWithoutActivation => true;
    }
}
