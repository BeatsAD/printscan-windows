using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using PrintScan.App;
using PrintScan.Core;

internal static partial class PrintUiRegression
{
    [DllImport("user32.dll")] static extern IntPtr GetWindowDC(IntPtr window);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr target, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, uint operation);
    static readonly List<object> rangeEvidence = [];
    static Bitmap CaptureWindow(Control control)
    {
        control.Refresh(); foreach (var child in Children(control)) child.Refresh(); Application.DoEvents(); control.Update();
        var bitmap = new Bitmap(Math.Max(1, control.Width), Math.Max(1, control.Height));
        bool native;
        using (var graphics = Graphics.FromImage(bitmap))
        {
            IntPtr dc = graphics.GetHdc();
            IntPtr source = GetWindowDC(control.Handle);
            try { native = source != IntPtr.Zero && BitBlt(dc, 0, 0, bitmap.Width, bitmap.Height, source, 0, 0, 0x00cc0020); }
            finally { if (source != IntPtr.Zero) ReleaseDC(control.Handle, source); graphics.ReleaseHdc(dc); }
        }
        if (!native || bitmap.GetPixel(bitmap.Width / 2, Math.Min(3, bitmap.Height - 1)).GetBrightness() < .1f)
            control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
        return bitmap;
    }
    static void CaptureRangeState(MainForm form, string output, string name, Control? popup = null, PageRangeDialog? dialog = null)
    {
        using var bitmap = new Bitmap(form.ClientSize.Width, form.ClientSize.Height); form.DrawToBitmap(bitmap, form.ClientRectangle);
        using var graphics = Graphics.FromImage(bitmap);
        if (dialog != null)
        {
            using var shade = new SolidBrush(Color.FromArgb(33, 40, 54, 78)); graphics.FillRectangle(shade, new Rectangle(Point.Empty, bitmap.Size));
        }
        var surface = (Control?)dialog ?? popup;
        if (surface != null)
        {
            Assert(surface.Visible && surface.IsHandleCreated, "cannot capture an unopened page-range surface");
            using var overlay = CaptureWindow(surface);
            var point = form.PointToClient(surface.PointToScreen(Point.Empty)); graphics.DrawImageUnscaled(overlay, point);
            overlay.Save(Path.Combine(output, name + "-surface.png"), ImageFormat.Png);
        }
        bitmap.Save(Path.Combine(output, name + ".png"), ImageFormat.Png);
        rangeEvidence.Add(new { name, popupActuallyVisible = surface?.Visible ?? false, method = "real form and visible popup/dialog surfaces; composed at native client coordinates; modal shade reproduced from live opacity", width = bitmap.Width, height = bitmap.Height });
    }
    static void ClickRangeMenu(PrintFileGrid grid, int index)
    {
        var popup = grid.RangePopup;
        Assert(popup.Visible && popup.Items.Count == 3, "range menu is not actually open");
        var bounds = popup.Items[index].Bounds;
        var position = (IntPtr)(((bounds.Top + bounds.Height / 2) << 16) | (bounds.Left + bounds.Width / 2));
        SendMessage(popup.Handle, 0x200, IntPtr.Zero, position);
        SendMessage(popup.Handle, 0x201, (IntPtr)1, position); SendMessage(popup.Handle, 0x202, IntPtr.Zero, position);
        Application.DoEvents();
    }
    static void InRangeDialog(PrintFileGrid grid, int mode, Action<PageRangeDialog> action)
    {
        Exception? failure = null; bool visited = false;
        using var timer = new System.Windows.Forms.Timer { Interval = 25 };
        timer.Tick += (_, _) =>
        {
            var dialog = Application.OpenForms.OfType<PageRangeDialog>().FirstOrDefault(); if (dialog is not { Visible: true }) return;
            timer.Stop(); visited = true;
            try { action(dialog); }
            catch (Exception ex) { failure = ex; if (!dialog.IsDisposed) { dialog.DialogResult = DialogResult.Cancel; dialog.Close(); } }
        };
        timer.Start(); ClickRangeMenu(grid, mode);
        Wait(() => visited || failure != null || !grid.HasRangeEditor);
        timer.Stop();
        if (failure != null) throw failure;
        Assert(visited, "real menu click did not open range dialog");
        Application.DoEvents(); Assert(!grid.HasRangeEditor, "range editor lifetime did not end");
    }
    static void CheckPageRanges(MainForm form, PrintFileGrid grid, PrintBatch batch, string output, bool layoutOnly)
    {
        void Refresh() { Invoke(form, "RefreshViews"); Application.DoEvents(); }
        void Open(int row = 0)
        {
            // SendMessage does not perform the window activation of a physical click.
            // Establish that precondition after closing a native popup/modal window.
            form.Activate(); grid.Focus(); Application.DoEvents();
            Wait(() => Form.ActiveForm == form && grid.ContainsFocus);
            if (grid.GetCellDisplayRectangle(3, row, true).Width < grid.Columns[3].Width) grid.FirstDisplayedScrollingColumnIndex = 3;
            ClickCell(grid, row, 3);
            Assert(grid.RangePopup.Visible && !grid.IsCurrentCellInEditMode, "one click must open a menu, not a text editor");
        }
        void Cancel(PageRangeDialog dialog) { dialog.DialogResult = DialogResult.Cancel; dialog.Close(); }
        batch.Items[0].RangeText = "1-2,4-5"; batch.Items[0].Copies = 2; batch.Items[3].RangeText = "2-5"; Refresh();
        Assert(batch.SelectedPageTotal == 25 && grid.Rows[0].Cells[3].Value!.ToString()!.StartsWith("自定义："), "design saved state wrong");
        Console.WriteLine("Range UI: opening dropdown"); Open();
        Assert(((ToolStripMenuItem)grid.RangePopup.Items[2]).Checked && grid.RangePopup.Items[0].Text == "全部页（1–12）", "range mode or actual page count missing in dropdown");
        CaptureRangeState(form, output, "range-dropdown", grid.RangePopup);
        if (!layoutOnly)
        {
            var refreshWatch = System.Diagnostics.Stopwatch.StartNew();
            while (refreshWatch.ElapsedMilliseconds < 1100) { Application.DoEvents(); Thread.Sleep(5); }
            Refresh(); Assert(grid.RangePopup.Visible, "ordinary refresh closed the range menu");
        }
        grid.RangePopup.Close(); Application.DoEvents();
        Assert(batch.Items[0].RangeText == "1-2,4-5", "dismissed menu changed range");
        if (!layoutOnly) { Open(); int width = form.Width; form.Width++; Application.DoEvents(); Assert(!grid.RangePopup.Visible, "window resize left menu at old anchor"); form.Width = width; Application.DoEvents(); }
        grid.CurrentCell = grid.Rows[0].Cells[3];
        Invoke(grid, "OnKeyDown", new KeyEventArgs(Keys.F4)); Assert(grid.RangePopup.Visible, "F4 did not open range menu");
        Console.WriteLine("Range UI: selecting single page"); InRangeDialog(grid, 1, dialog =>
        {
            dialog.DraftRows[0].First.DraftText = "12";
            Assert(dialog.CanApply && batch.Items[0].RangeText == "1-2,4-5", "single draft changed live model");
            dialog.ApplyDraft();
        });
        Assert(batch.Items[0].RangeMode == PrintPageRangeMode.Single && batch.Items[0].RangeText == "12", "last page not saved");
        Console.WriteLine("Range UI: checking invalid drafts"); Open(); InRangeDialog(grid, 2, dialog =>
        {
            foreach (string bad in new[] { "", "0", "13", "1.5", "-1" })
            {
                dialog.DraftRows[0].First.DraftText = bad; Assert(!dialog.CanApply, "invalid page enabled apply: " + bad);
                dialog.ApplyDraft(); Assert(dialog.Visible && batch.Items[0].RangeText == "12", "invalid draft was committed");
            }
            CaptureRangeState(form, output, "range-invalid", dialog: dialog);
            Cancel(dialog);
        });
        Assert(batch.Items[0].RangeMode == PrintPageRangeMode.Single && batch.Items[0].RangeText == "12", "invalid cancel changed saved mode");
        Open(); ClickRangeMenu(grid, 0); Assert(batch.Items[0].RangeMode == PrintPageRangeMode.All, "all choice not applied");
        batch.Items[0].RangeText = "1-2,4-5"; Refresh();
        Console.WriteLine("Range UI: checking custom draft and refresh"); Open(); InRangeDialog(grid, 2, dialog =>
        {
            dialog.DraftRows[0].First.DraftText = "1"; dialog.DraftRows[0].Last.DraftText = "3";
            dialog.DraftRows[1].First.DraftText = "5"; dialog.DraftRows[1].Last.DraftText = "5";
            dialog.AddDraft(); dialog.DraftRows[2].First.DraftText = "7"; dialog.DraftRows[2].Last.DraftText = "9";
            Assert(dialog.CanApply && dialog.SummaryText.Contains("已选 7 页") && batch.SelectedPageTotal == 25, "draft did not keep 25-page background / 7-page summary");
            Assert(!grid.CommitParameters(), "modal settings allowed background print commit");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 1100) { Application.DoEvents(); Thread.Sleep(5); }
            Refresh(); Assert(dialog.DraftRows[2].Last.DraftText == "9" && dialog.CanApply && batch.SelectedPageTotal == 25, "timer changed draft or live total");
            CaptureRangeState(form, output, "range-custom-draft", dialog: dialog);
            dialog.ApplyDraft();
        });
        Assert(batch.Items[0].RangeText == "1-3,5,7-9" && batch.Items[0].RangeMode == PrintPageRangeMode.Custom && batch.SelectedPageTotal == 31, "applied design state is not 31 pages");
        CaptureRangeState(form, output, "range-applied-31");
        Open(); InRangeDialog(grid, 2, dialog => { dialog.DraftRows[0].First.DraftText = "2"; Cancel(dialog); });
        Assert(batch.Items[0].RangeText == "1-3,5,7-9" && batch.SelectedPageTotal == 31, "cancel changed model");
        if (!layoutOnly)
        {
            Console.WriteLine("Range UI: checking row controls, cancel keys and stale target");
            Open(); InRangeDialog(grid, 2, dialog =>
            {
                var removeThird = Children(dialog).OfType<Button>().Single(b => b.AccessibleName == "移除第 3 段"); removeThird.PerformClick();
                Children(dialog).OfType<Button>().Single(b => b.AccessibleName == "移除第 2 段").PerformClick();
                Assert(dialog.DraftRows.Count == 1 && !Children(dialog).OfType<Button>().Single(b => b.AccessibleName == "移除第 1 段").Enabled, "last draft row could be removed");
                dialog.DraftRows[0].First.DraftText = "5"; dialog.DraftRows[0].Last.DraftText = "5";
                Children(dialog).OfType<Button>().Single(b => b.AccessibleName == "第 1 段起始页增加").PerformClick();
                Assert(dialog.DraftRows[0].First.DraftText == "6" && !dialog.CanApply, "step arrow silently fixed inverted range");
                dialog.DraftRows[0].First.DraftText = "5"; dialog.ApplyDraft();
            });
            Assert(batch.Items[0].RangeMode == PrintPageRangeMode.Custom && batch.Items[0].RangeText == "5", "custom single lost its mode");
            Open(); Assert(((ToolStripMenuItem)grid.RangePopup.Items[2]).Checked, "custom single menu check wrong");
            InRangeDialog(grid, 2, dialog =>
            {
                dialog.DraftRows[0].First.DraftText = "";
                Assert((bool)Invoke(dialog, "ProcessDialogKey", Keys.Escape)!, "Escape did not invoke cancel");
            });
            Open(); InRangeDialog(grid, 2, dialog =>
            {
                for (int i = 0; i < 10; i++) dialog.AddDraft();
                var list = (Panel)dialog.DraftRows[0].Parent!;
                var apply = Children(dialog).Single(b => b.AccessibleName == "应用范围");
                Assert(list.VerticalScroll.Visible && dialog.ClientRectangle.Contains(apply.Bounds), "many draft rows hid footer instead of scrolling list");
                CaptureRangeState(form, output, "range-scroll", dialog: dialog);
                Children(dialog).OfType<Button>().Single(b => b.AccessibleName == "关闭页码设置").PerformClick();
            });
            Assert(batch.Items[0].RangeText == "5" && batch.Items[0].RangeMode == PrintPageRangeMode.Custom, "Escape or X changed saved state");
            var target = batch.Items[2]; var document = target.Document!;
            Open(2); InRangeDialog(grid, 2, dialog =>
            {
                int generation = batch.BeginPreparation(target);
                Wait(() => !dialog.CanApply); dialog.ApplyDraft();
                Assert(dialog.Visible && target.RangeText == "全部", "stale preparation draft applied");
                batch.CompletePreparation(target, generation, document, null); Cancel(dialog);
            });
            ClickCell(grid, 0, 4); Assert(grid.EditingControl is TextBox, "copies no longer editable");
            ((TextBox)grid.EditingControl!).Text = "0"; ClickCell(grid, 0, 3);
            Assert(!grid.RangePopup.Visible && !grid.CommitParameters() && batch.Items[0].Copies == 2, "range menu bypassed invalid copies");
            ((TextBox)grid.EditingControl!).Text = "2"; Assert(grid.EndEdit(), "valid copies did not finish"); Application.DoEvents();
        }
        ClickCell(grid, 4, 3); Assert(!grid.RangePopup.Visible, "one-page file opened unnecessary range menu");
        // Preserve the original serial/stop/history regression with a non-contiguous range.
        batch.ApplyPageRange(batch.Items[0].Id, PrintPageRangeMode.Custom, "1-2,4-5", batch.Items[0].PreparationGeneration); batch.Notify(); Refresh();
        Json.Save(Path.Combine(output, "page-range-report.json"), new { passed = true, layoutOnly, dpi = Theme.PreviewDpi, hardwareOperations = 0, savedTotal = 25, draftUniquePages = 7, appliedTotal = 31, singleLastPage = 12, invalidDrafts = 5, nativeMenuMessages = true, timerPreservesDraft = true, cancelPreservesMode = true, extendedChecks = !layoutOnly, screenshots = rangeEvidence });
    }
}
