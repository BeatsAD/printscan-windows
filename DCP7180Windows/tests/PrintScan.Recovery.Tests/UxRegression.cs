using System.ComponentModel;
using System.Drawing.Imaging;
using System.Reflection;
using PrintScan.Core;

internal static partial class Program
{
    static void CheckUx(string output)
    {
        Directory.CreateDirectory(output);
        Json.Save(Path.Combine(output, "settings.json"), new Settings { PrinterIp = "127.0.0.1", OutputFolder = output });
        var type = App.GetType("PrintScan.App.MainForm", true)!;
        using var form = (Form)Activator.CreateInstance(type, Instance, null, [false, output], null)!;
        // Keep the actual controls, but never run the Shown startup or hardware services.
        var shown = typeof(Form).GetFields(BindingFlags.Static | BindingFlags.NonPublic).Single(f => f.Name.Equals("s_shownEvent", StringComparison.OrdinalIgnoreCase));
        var events = (EventHandlerList)typeof(Component).GetProperty("Events", Instance)!.GetValue(form)!;
        var key = shown.GetValue(null)!; events.RemoveHandler(key, events[key]);
        form.ShowInTaskbar = false; form.Size = new Size(920, 620); form.Show(); Application.DoEvents();
        var settings = (Settings)type.GetField("settings", Instance)!.GetValue(form)!;
        var panel = type.GetField("panel", Instance)!.GetValue(form)!;
        var navigation = type.GetField("navigation", Instance)!.GetValue(form)!;
        Control Page(int index)
        {
            navigation.GetType().GetProperty("SelectedIndex", Instance)!.SetValue(navigation, index);
            Invoke(form, "RefreshViews"); form.PerformLayout(); Application.DoEvents();
            return ((System.Collections.IDictionary)type.GetField("pages", Instance)!.GetValue(form)!)[index] as Control ?? throw new Exception("missing page");
        }
        void Capture(string name) { using var bitmap = new Bitmap(form.ClientSize.Width, form.ClientSize.Height); form.DrawToBitmap(bitmap, form.ClientRectangle); bitmap.Save(Path.Combine(output, name), ImageFormat.Png); }
        try
        {
            settings.ScannerId = settings.ScannerBoundIp = settings.ScannerName = settings.PrinterIp = "";
            var scan = Page(2); var bind = Descendants(scan).Single(c => c.Text == "选择扫描仪…");
            Assert(bind.Visible && bind.Enabled, "unbound scan page has no direct binding action");
            Capture("01-bind-scanner.png");
            Exception? dialogError = null; bool opened = false;
            using (var timer = new System.Windows.Forms.Timer { Interval = 100 })
            {
                timer.Tick += (_, _) =>
                {
                    var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.Text == "选择扫描仪");
                    if (dialog == null) return;
                    timer.Stop(); opened = true;
                    try
                    {
                        Assert(Descendants(dialog).Any(c => c.Text == "Windows 设备设置" && c.Visible), "generic scanner chooser has no Windows device settings action");
                        Assert(!Descendants(dialog).Single(c => c.Text == "使用此扫描仪").Enabled, "chooser must not auto-bind an unknown scanner");
                    }
                    catch (Exception ex) { dialogError = ex; }
                    finally { dialog.DialogResult = DialogResult.Cancel; }
                };
                timer.Start(); Set(form, "preview", false);
                // The binding entry invokes the original chooser; do not click discovery or confirmation.
                try { bind.GetType().GetMethod("OnClick", Instance)!.Invoke(bind, [EventArgs.Empty]); }
                finally { Set(form, "preview", true); }
            }
            Assert(opened, "binding action did not open the existing chooser");
            if (dialogError != null) throw dialogError;
            Assert(settings.ScannerId.Length == 0 && settings.DesktopScannerId == null, "merely opening the chooser bound a scanner");
            Console.WriteLine("PASS unbound desktop scan entry opens the Windows WIA chooser without an IP or automatic binding");

            settings.DesktopScannerId = "generic-usb"; settings.DesktopScannerName = "USB WIA Test";
            var files = Enumerable.Range(1, 3).Select(i => Path.Combine(output, $"page_{i:D3}.jpg")).ToList();
            File.WriteAllText(files[0], "fixture"); File.WriteAllText(files[2], "fixture");
            Set(form, "scanRecords", new List<ScanRecord> { new() { Id = "three-jpeg", Pages = 3, Status = "succeeded", Files = files, Parameters = new ScanParameters(Format: "jpeg") } }); Set(form, "recordsRevision", 1L);
            void CheckMenu(Control page)
            {
                var button = Descendants(page).Single(c => c.Text == "查看文件…");
                Assert(button.Enabled, "multi-file action unavailable");
                Assert(button.Width >= button.GetPreferredSize(Size.Empty).Width, "multi-file action text is clipped after changing from single-file preview");
                type.GetMethod("PreviewScanFiles", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [files, button]);
                var menu = (ContextMenuStrip)button.Tag!;
                Assert(button.ContextMenuStrip == null, "right-click can reopen a stale file list after selecting another task");
                Assert(menu.Items.Count == 3 && menu.Items.Cast<ToolStripItem>().Select(i => (string)i.Tag!).SequenceEqual(files), "file menu dropped or reordered JPEG pages");
                Assert(menu.Items[0].Enabled && !menu.Items[1].Enabled && menu.Items[1].Text!.Contains("文件不存在") && menu.Items[2].Enabled, "missing middle page hides or disables other files");
                menu.Close();
            }
            scan = Page(2); CheckMenu(scan);
            Assert(Descendants(scan).OfType<Label>().Any(c => c.Text.Contains("3 个文件")), "multi-file result has no file count");
            Assert(bind.Visible && bind.Enabled, "scanner selection is unavailable after choosing a scanner");
            Capture("02-jpeg-results.png");
            var history = Page(5); CheckMenu(history); Capture("03-jpeg-history.png");
            Set(form, "scanRecords", new List<ScanRecord> { new() { Id = "one-pdf", Pages = 3, Status = "succeeded", Files = [files[0]], Parameters = new ScanParameters() } }); Set(form, "recordsRevision", 2L);
            Assert(Descendants(Page(2)).Any(c => c.Text == "预览" && c.Enabled), "single PDF lost direct preview");
            Console.WriteLine("PASS scan/history expose all JPEGs, identify missing files and keep single-file preview");

            Set(form, "scanRecords", new List<ScanRecord> { new() { Id = "saved-in-cache", Pages = 1, Status = "partial", Files = [files[0]],
                FailureCode = ScanFailureCode.OutputSaveFailed, Message = "已保留 1 页，未能保存到所选位置。" } }); Set(form, "recordsRevision", 3L);
            scan = Page(2);
            Assert(Descendants(scan).Any(c => c.Text == "更改后续保存位置…" && c.Visible) &&
                Descendants(scan).Any(c => c.Text == "打开保留文件的位置" && c.Enabled), "partial scan lost recovery actions");
            Assert(Descendants(Page(5)).Any(c => c.Text == "打开保留文件的位置" && c.Enabled), "history lost preserved-page action");
            var remote = type.GetField("remote", Instance)!.GetValue(form)!;
            Set(remote, "<LastError>k__BackingField", "模拟固定网址连接中断");
            var phone = Page(3);
            Assert(Descendants(phone).Any(c => c.Text == "模拟固定网址连接中断" && c.Visible) &&
                Descendants(phone).Any(c => c.Text == "重新开启" && c.Visible), "phone disconnection has no visible reason or recovery action");
            Set(remote, "<LastError>k__BackingField", null!);

            using var receiver = new CancellationTokenSource(); Set(panel, "lifetime", receiver);
            Set(panel, "<LastError>k__BackingField", "模拟打印机离线"); settings.PanelEnabled = true;
            form.Size = new Size(800, 620); var reception = Page(4);
            var auto = Descendants(reception).OfType<Label>().Single(c => c.Text.Contains("将自动重试"));
            Assert(Descendants(reception).Any(c => c.Text == "立即重试" && c.Visible), "automatic recovery has no immediate retry action");
            Assert(Descendants(reception).Any(c => c.Text == "模拟打印机离线" && c.Visible), "panel registration reason remains hidden");
            Assert(TextRenderer.MeasureText(auto.Text, auto.Font, Size.Empty, TextFormatFlags.NoPadding).Width <= auto.Width, "automatic retry explanation is truncated at minimum width");
            Capture("04-panel-auto-retry.png");
            Set(form, "panelNeedsPermission", true); Invoke(reception, "RefreshView");
            Assert(Descendants(reception).OfType<Label>().Any(c => c.Text == "首次开启需要配置网络权限"), "permission failure promises automatic retry");
            Set(form, "panelNeedsPermission", false); Set(panel, "lifetime", null!); settings.PanelEnabled = false;
            Set(form, "panelError", "模拟端口占用"); Invoke(reception, "RefreshView");
            Assert(Descendants(reception).OfType<Label>().Any(c => c.Text == "未能添加到打印机"), "stopped service promises automatic retry");
            Set(form, "panelError", null!); Invoke(reception, "RefreshView");
            Assert(Descendants(reception).OfType<Label>().Any(c => c.Text == "未开启"), "explicit off state is unclear");
            Console.WriteLine("PASS automatic retry, permission failure, stopped failure and explicit off remain distinct");
        }
        finally
        {
            Set(form, "preview", true); Set(panel, "lifetime", null!);
            ((Task)Invoke(form, "Quit")!).GetAwaiter().GetResult();
        }
    }
}
