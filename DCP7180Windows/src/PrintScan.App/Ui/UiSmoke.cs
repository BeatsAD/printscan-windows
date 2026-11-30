using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using PrintScan.Core;

namespace PrintScan.App;
internal sealed partial class MainForm
{
    string? previewPanelState;
    bool previewPhoneReady;
    bool previewPairingCode = true;
    string? previewConnectionStage;
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window, int message, IntPtr parameter, IntPtr data);
    static IEnumerable<Control> Descendants(Control root)
    { foreach (Control child in root.Controls) { yield return child; foreach (var item in Descendants(child)) yield return item; } }
    async Task ExportPreview(string output)
    {
        try
        {
            ticker.Stop();
            printerStatus = new("Brother DCP-7180DN", "准备就绪", 0, 62, true); deviceChecked = true; previewPhoneReady = true;
            var files = Path.Combine(output, "fixtures"); Directory.CreateDirectory(files); string jpeg = Path.Combine(files, "test-page.jpg"), pdf = Path.Combine(files, "扫描文稿.pdf");
            using (var bitmap = new Bitmap(200, 300, PixelFormat.Format24bppRgb))
            { using var g = Graphics.FromImage(bitmap); g.Clear(Color.White); g.DrawString("Offline UI fixture", Font, Brushes.Black, 10, 30); bitmap.Save(jpeg, ImageFormat.Jpeg); }
            if (!File.Exists(pdf)) JpegPdf.Save(pdf, [new(File.ReadAllBytes(jpeg), 200, 300)]);
            AddPrintFiles([pdf]); selectedCopies = 2; selectedSides = 1;
            scanRecords = Enumerable.Range(0, 4).Select(i => new ScanRecord { Id = "preview-" + i, CreatedAt = new DateTimeOffset(2026, 11, 16, 16, 26 - i * 6, 0, TimeSpan.FromHours(8)), Origin = i == 1 ? "phone" : i == 2 ? "panel" : "local", Pages = i == 2 ? 0 : 3 - i / 2, Status = i == 2 ? "interrupted" : "succeeded", Message = i == 2 ? "任务已中断" : "扫描完成", Files = i == 2 ? [] : [pdf] }).ToList(); recordsRevision++;
            navigation.SelectedIndex = 2; RefreshViews();
            var sourceChoice = Descendants(pages[2]).OfType<ChoiceField>().First(c => c.AccessibleName == "来源"); sourceChoice.SelectedIndex = 0;
            SendMessage(sourceChoice.Handle, 0x100, (IntPtr)Keys.Down, IntPtr.Zero);
            if (sourceChoice.SelectedIndex != 1 || Json.Read<Settings>(settingsPath).Scan.Source != "feeder") throw new InvalidOperationException("下拉框键盘操作或即时保存失败");
            navigation.SelectedIndex = 0; navigation.SelectedIndex = 2;
            if (sourceChoice.SelectedIndex != 1) throw new InvalidOperationException("切换页面后参数丢失"); sourceChoice.SelectedIndex = 0;
            var dropdownChecks = await CheckDropdowns();
            await CheckScanSourceStatus(output);
            Json.Save(Path.Combine(output, "dropdown-report.json"), dropdownChecks);
            Json.Save(Path.Combine(output, "interaction-report.json"), new { keyboardChoice = "passed", immediateSave = "passed", pageCache = "passed", popupChoices = "passed", dropdownChecks = dropdownChecks.Count, hardwareOperations = 0 });
            var results = new List<object>();
            foreach (var width in new[] { 920, 800, 1366 })
            {
                MinimumSize = Size.Empty; Size = width == 1366 ? new Size(Math.Min(Theme.Px(this, 920), 1318), Math.Min(Theme.Px(this, 620), 700)) : new Size(Theme.Px(this, width), Theme.Px(this, width == 920 ? 620 : 520));
                for (int i = 0; i < PageNames.Length; i++)
                {
                    navigation.SelectedIndex = i; if (i == 4) previewPanelState = "on";
                    RefreshViews(); await Task.Delay(80); PerformLayout(); pages[i].PerformLayout();
                    string name = $"{width}-dpi{Theme.Dpi(this)}-{i + 1}-{PageNames[i]}.png";
                    using (var bitmap = new Bitmap(ClientSize.Width, ClientSize.Height)) { DrawToBitmap(bitmap, ClientRectangle); bitmap.Save(Path.Combine(output, name), ImageFormat.Png); }
                    var violations = InspectLayout(pages[i]);
                    int longestMenu = PageNames.Max(n => TextRenderer.MeasureText(n, Font).Width);
                    if (longestMenu > navigation.ClientSize.Width - Theme.Px(navigation, 48)) violations.Add("导航名称被截断");
                    results.Add(new { page = PageNames[i], width, dpi = Theme.Dpi(this), actualMonitorDpi = DeviceDpi, simulatedDpi = Theme.PreviewDpi > 0, image = name, layoutViolations = violations });
                    if (i == 3)
                    {
                        previewPairingCode = false; RefreshViews(); await Task.Delay(60); pages[i].PerformLayout();
                        string pairedName = $"{width}-dpi{Theme.Dpi(this)}-手机扫描-已完成配对.png";
                        using (var bitmap = new Bitmap(ClientSize.Width, ClientSize.Height)) { DrawToBitmap(bitmap, ClientRectangle); bitmap.Save(Path.Combine(output, pairedName), ImageFormat.Png); }
                        results.Add(new { page = "手机扫描-已完成配对", width, dpi = Theme.Dpi(this), image = pairedName, layoutViolations = InspectLayout(pages[i]) });
                        foreach (string stage in new[] { "login", "funnel" })
                        {
                            previewPhoneReady = false; previewConnectionStage = stage; RefreshViews(); await Task.Delay(60); pages[i].PerformLayout();
                            string connectionName = $"{width}-dpi{Theme.Dpi(this)}-手机扫描-{stage}.png";
                            using (var bitmap = new Bitmap(ClientSize.Width, ClientSize.Height)) { DrawToBitmap(bitmap, ClientRectangle); bitmap.Save(Path.Combine(output, connectionName), ImageFormat.Png); }
                            results.Add(new { page = "手机扫描-" + stage, width, dpi = Theme.Dpi(this), image = connectionName, layoutViolations = InspectLayout(pages[i]) });
                        }
                        previewConnectionStage = null; previewPhoneReady = true; previewPairingCode = true; RefreshViews();
                    }
                }
                navigation.SelectedIndex = 4;
                foreach (string state in new[] { "off", "starting", "on", "error" })
                {
                    previewPanelState = state; RefreshViews(); await Task.Delay(60);
                    using var bitmap = new Bitmap(ClientSize.Width, ClientSize.Height); DrawToBitmap(bitmap, ClientRectangle); bitmap.Save(Path.Combine(output, $"{width}-panel-{state}.png"), ImageFormat.Png);
                    results.Add(new { page = "面板扫描-" + state, width, dpi = Theme.Dpi(this), layoutViolations = InspectLayout(pages[4]) });
                }
            }
            Size = new Size(Theme.Px(this, 800), Theme.Px(this, 520));
            foreach (int index in new[] { 4, 6 })
            {
                navigation.SelectedIndex = index; RefreshViews();
                var disclosure = Descendants(pages[index]).OfType<UtilityButton>().First(b => b.Text == (index == 4 ? "连接详情" : "驱动与诊断")); disclosure.PerformClick(); pages[index].RefreshView();
                using var bitmap = new Bitmap(ClientSize.Width, ClientSize.Height); DrawToBitmap(bitmap, ClientRectangle); string name = $"800-expanded-{index}.png"; bitmap.Save(Path.Combine(output, name), ImageFormat.Png);
                results.Add(new { page = PageNames[index] + "-展开", width = 800, dpi = Theme.Dpi(this), image = name, layoutViolations = InspectLayout(pages[index]) }); disclosure.PerformClick();
            }
            settings.ScannerName = settings.PrinterQueue = "Brother DCP-7180DN 示例工作组办公室网络设备（长名称布局检查）";
            settings.OutputFolder = @"C:\Users\LayoutTest\Documents\扫描文件与会议资料归档长文件夹名称检查";
            printBatch.Remove(printBatch.Items.Select(x => x.Path).ToArray()); AddPrintFiles([Path.Combine(files, "示例工作组办公室会议资料与打印测试长文件名称.pdf")]);
            foreach (int index in new[] { 0, 1, 6 })
            {
                navigation.SelectedIndex = index; RefreshViews();
                using var bitmap = new Bitmap(ClientSize.Width, ClientSize.Height); DrawToBitmap(bitmap, ClientRectangle); string name = $"800-long-content-{index}.png"; bitmap.Save(Path.Combine(output, name), ImageFormat.Png);
                results.Add(new { page = PageNames[index] + "-长内容", width = 800, dpi = Theme.Dpi(this), image = name, layoutViolations = InspectLayout(pages[index]) });
            }
            await CheckBatchLayout(output, files, results);
            Json.Save(Path.Combine(output, "ui-report.json"), results);
            using var report = JsonDocument.Parse(JsonSerializer.Serialize(results));
            if (report.RootElement.EnumerateArray().Any(item => item.GetProperty("layoutViolations").GetArrayLength() > 0)) Json.Save(Path.Combine(output, "ui-error.json"), new { error = "界面布局检查未通过，请查看 ui-report.json 和截图。" });
        }
        catch (Exception ex) { CrashHandling.Record(ex, "ui-smoke-export", terminating: true); Json.Save(Path.Combine(output, "ui-error.json"), new { error = ex.ToString() }); }
        finally { exiting = true; ticker.Stop(); tray.Visible = false; Close(); }
    }
    async Task CheckBatchLayout(string output, string folder, List<object> results)
    {
        settings.PrinterQueue = "Brother DCP-7180DN";
        var paths = new[] { "会议资料.pdf", "签到表.pdf", "发票.jpg", "附件.png", "说明.pdf" }.Select(name => Path.Combine(folder, name)).ToArray();
        foreach (var path in paths) File.WriteAllText(path, "offline UI admission fixture");
        foreach (int width in new[] { 920, 800, 1366 })
        {
            Size = new Size(Theme.Px(this, width == 1366 ? 1080 : width), Theme.Px(this, width == 800 ? 520 : 760));
            printBatch.Remove(printBatch.Items.Select(x => x.Path).ToArray()); AddPrintFiles(paths); navigation.SelectedIndex = 1;
            async Task Capture(string state)
            {
                RefreshViews(); await Task.Delay(60); PerformLayout(); pages[1].PerformLayout();
                var violations = InspectLayout(pages[1]);
                var action = Descendants(pages[1]).OfType<UtilityButton>().Single(b => b.Visible && (b.Text == "停止后续提交" || b.Text.StartsWith("打印 ") || b.Text.StartsWith("提交剩余 ")));
                var position = pages[1].PointToClient(action.PointToScreen(Point.Empty));
                if (!pages[1].ClientRectangle.Contains(new Rectangle(position, action.Size))) violations.Add("批量打印底部操作超出页面");
                string name = $"batch-{width}-dpi{Theme.Dpi(this)}-{state}.png";
                using var bitmap = new Bitmap(ClientSize.Width, ClientSize.Height); DrawToBitmap(bitmap, ClientRectangle); bitmap.Save(Path.Combine(output, name), ImageFormat.Png);
                results.Add(new { page = "批量打印-" + state, width, dpi = Theme.Dpi(this), image = name, layoutViolations = violations });
            }
            await Capture("ready"); int submitted = 0;
            await printBatch.RunAsync(async _ => { if (++submitted == 2) { await Capture("submitting"); printBatch.Stop(); } });
            if (submitted != 2 || printBatch.PendingCount != 3) throw new InvalidOperationException("批量打印 UI 停止测试未通过");
            await Capture("stopped");
        }
    }
    static List<string> InspectLayout(Control root)
    {
        var violations = new List<string>();
        void Inspect(Control control)
        {
            if (!control.Visible) return;
            if (control is ScrollableControl scroll && scroll.AutoScroll && scroll.HorizontalScroll.Visible) violations.Add("出现横向滚动条");
            if (control is UtilityPage or FormRow or FileCard or PairingCard or StatusLine or ActionStrip or InputField or NumberField)
            {
                var visible = control.Controls.Cast<Control>().Where(c => c.Visible).ToArray();
                foreach (Control child in visible)
                {
                    if (child.Left < -1 || child.Top < -1 || child.Right > control.ClientSize.Width + 1 || child.Bottom > control.ClientSize.Height + 1) violations.Add(control.GetType().Name + ": 控件越界 " + child.AccessibleName + " " + child.Bounds);
                    if (child is Label label && !label.AutoEllipsis && label.Text.Length > 0 && !label.Text.Contains('\n') && Theme.TextSize(label, label.Text).Width > label.Width) violations.Add("固定文字被截断：" + label.Text);
                }
                for (int a = 0; a < visible.Length; a++) for (int b = a + 1; b < visible.Length; b++)
                    if (Rectangle.Intersect(visible[a].Bounds, visible[b].Bounds) is { Width: > 1, Height: > 1 }) violations.Add("控件重叠：" + control.GetType().Name + "/" + visible[a].GetType().Name + "/" + visible[b].GetType().Name);
            }
            foreach (Control child in control.Controls) Inspect(child);
        }
        Inspect(root); return violations;
    }
}
