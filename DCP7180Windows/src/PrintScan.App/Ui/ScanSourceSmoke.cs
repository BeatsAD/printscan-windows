using PrintScan.Core;

namespace PrintScan.App;
internal sealed partial class MainForm
{
    async Task CheckScanSourceStatus(string output)
    {
        var originalScan = settings.Scan; string originalDismissed = settings.ScanDismissedResultId;
        var originalRecords = scanRecords; var originalActive = activeRecord; string originalNotice = notice.Text;
        var reports = new List<object>();
        navigation.SelectedIndex = 2;
        var page = pages[2];
        var source = Descendants(page).OfType<ChoiceField>().Single(c => c.AccessibleName == "来源");
        var status = Descendants(page).OfType<StatusLine>().Single(c => c.AccessibleName == "扫描状态");
        string Text() => status.Controls.OfType<Label>().Single().Text;
        void Check(string scenario, Func<bool> assertion)
        {
            if (!assertion()) throw new InvalidOperationException("扫描来源状态检查失败：" + scenario + "：" + Text());
            reports.Add(new { scenario, message = Text(), result = "passed" });
        }
        async Task Choose(int index)
        {
            var menu = OpenChoice(source); var bounds = menu.Items[index].Bounds;
            ClickControl(menu, new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2));
            Check("鼠标切换立即更新来源", () => source.SelectedIndex == index && settings.Scan.Source == (index == 1 ? "feeder" : "flatbed"));
            await Task.Delay(25);
        }
        try
        {
            activeRecord = null; source.SelectedIndex = 1; settings.ScanDismissedResultId = "";
            var old = new ScanRecord { Id = "source-fixture-old", Parameters = new(Source: "feeder"), Status = "failed", Message = WiaSourceSelection.DescribeError(WiaSourceSelection.PaperEmpty, "feeder") };
            scanRecords = [old]; recordsRevision++; SetNotice(old.Message); RefreshViews();
            Check("展示当前来源最近一次失败", () => Text() == old.Message);
            await Choose(0);
            Check("切回平板立即清除旧缺纸与关联通知", () => Text().Contains("已选择平板玻璃") && !Text().Contains("缺纸") && !Text().Contains("没有原稿") && notice.Text.Length == 0 && status.BackColor == Color.Transparent);
            var saved = Json.Read<Settings>(settingsPath);
            Check("来源与旧错误消隐标记一起保存", () => saved.Scan.Source == "flatbed" && saved.ScanDismissedResultId == old.Id);
            for (int i = 0; i < 3; i++) RefreshViews();
            navigation.SelectedIndex = 0; navigation.SelectedIndex = 2;
            Check("定时刷新与切页不恢复旧错误", () => Text().Contains("已选择平板玻璃"));
            await Choose(1);
            Check("切回原来源也不恢复旧错误", () => Text().Contains("已选择自动进稿器") && Text() != old.Message);
            settings.Scan = saved.Scan; settings.ScanDismissedResultId = saved.ScanDismissedResultId; source.SelectedIndex = 0; RefreshViews();
            Check("重新读取已保存设置仍隐藏旧错误", () => Text().Contains("已选择平板玻璃") && settings.ScanDismissedResultId == old.Id);
            settings.ScanDismissedResultId = ""; RefreshViews();
            Check("不同来源的历史失败不冒充当前错误", () => Text().Contains("已选择平板玻璃"));
            await Choose(1);
            var next = new ScanRecord { Id = "source-fixture-new", Parameters = new(Source: "feeder"), Status = "failed", Message = old.Message };
            scanRecords.Add(next); recordsRevision++; RefreshViews();
            Check("再次扫描的真实新错误正常显示", () => Text() == next.Message);
            await Choose(0);
            var flatbed = new ScanRecord { Id = "source-fixture-flatbed", Parameters = new(), Status = "failed", Message = WiaSourceSelection.DescribeError(WiaSourceSelection.PaperEmpty, "flatbed") };
            scanRecords.Add(flatbed); recordsRevision++; RefreshViews();
            Check("平板异常使用平板来源文案", () => Text().StartsWith("平板玻璃扫描失败") && Text().Contains("0x80210003"));
            activeRecord = new ScanRecord { Id = "source-fixture-active", Parameters = new(Source: "feeder"), Status = "scanning", Message = "自动进稿器正在扫描（离线夹具）" }; RefreshViews();
            Check("活动任务状态不被历史消隐影响", () => Text() == activeRecord.Message);
            Check("原任务记录与错误仍保留供历史查看", () => scanRecords.Contains(old) && old.Status == "failed" && old.Message == next.Message);
            Json.Save(Path.Combine(output, "scan-source-status-report.json"), new { hardwareOperations = 0, checks = reports.Count, reports });
        }
        finally
        {
            scanRecords = originalRecords; activeRecord = originalActive; recordsRevision++;
            source.SelectedIndex = originalScan.Source == "feeder" ? 1 : 0;
            settings.Scan = originalScan; settings.ScanDismissedResultId = originalDismissed; Save(); SetNotice(originalNotice); RefreshViews();
        }
    }
}
