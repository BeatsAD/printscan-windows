using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using PrintScan.Core;

namespace PrintScan.App;
public sealed record ScannerInfo(string Id, string Name, string Details)
{
    internal bool IsDcp7180Dn => (Name + Details).Contains("DCP-7180DN", StringComparison.OrdinalIgnoreCase);
    public override string ToString() => Name + " · " + Details;
}
public sealed record WorkerRequest(string ScannerId, ScanParameters Parameters, string PagesDirectory, bool RequireDcp7180Dn = true);
public sealed record WorkerOutcome(string? Error = null, bool Empty = false, ScanFailureCode? FailureCode = null);

// All WIA COM objects live in a dedicated STA process. A blocked vendor driver
// cannot block the UI, phone cancellation or the next-command polling loop.
internal static class WiaWorker
{
    const string BmpFormat = "{B96B3CAB-0728-11D3-9D7B-0000F81EF32E}";
    static dynamic Manager() => Activator.CreateInstance(Type.GetTypeFromProgID("WIA.DeviceManager", true)!)!;
    static object? Get(dynamic owner, int id)
    {
        foreach (dynamic property in owner.Properties) if ((int)property.PropertyID == id) return property.Value;
        return null;
    }
    static IEnumerable<object> Items(object owner)
    { foreach (object item in ((dynamic)owner).Items) yield return item; }
    static bool Set(dynamic owner, int id, int value, bool required = false)
    {
        foreach (dynamic property in owner.Properties)
        {
            if ((int)property.PropertyID != id) continue;
            property.Value = value;
            int actual = Convert.ToInt32(property.Value);
            int mask = id == 6146 ? 0x0f : id == 3088 && value is 1 or 2 ? 3 : -1;
            if ((actual & mask) != (value & mask)) throw new ScanFailureException(ScanFailureCode.Driver, "扫描驱动未接受所选设置。请核对扫描来源、颜色和分辨率。", new IOException($"WIA 属性 {id}：期望 {value}，实际 {actual}。"));
            return true;
        }
        if (required) throw new ScanFailureException(ScanFailureCode.Driver, "扫描驱动缺少所需设置。请检查设备的 WIA 驱动或尝试该设备支持的扫描参数。", new IOException($"WIA 属性 {id} 不可用。"));
        return false;
    }
    static string Description(dynamic info)
    {
        var fields = new List<string>();
        foreach (dynamic property in info.Properties)
        {
            try { fields.Add($"{property.Name}: {property.Value}"); } catch (COMException) { }
        }
        return string.Join(" | ", fields);
    }
    static ScannerInfo ReadScanner(object entry)
    {
        dynamic info = entry;
        string name = Convert.ToString(Get(info, 7)) ?? "扫描仪";
        return new ScannerInfo((string)info.DeviceID, name, Description(info));
    }
    public static int List(string file)
    {
        try
        {
            dynamic manager = Manager(); var list = new List<ScannerInfo>();
            foreach (dynamic info in manager.DeviceInfos)
            {
                if ((int)info.Type != 1) continue;
                try { list.Add(ReadScanner((object)info)); }
                catch (COMException ex) { CrashHandling.Record(ex, "WIA.List.Device"); }
            }
            Json.Save(file, list); return 0;
        }
        catch (Exception ex)
        {
            CrashHandling.Record(ex, "WIA.List");
            string message = ex is COMException com ? WiaSourceSelection.DescribeError(com.HResult, null)
                : "无法查找扫描仪。请检查设备的 WIA 驱动，或在电脑上查看诊断。";
            Json.Save(file + ".error", new WorkerOutcome(message)); return 1;
        }
    }
    public static int Scan(string requestFile)
    {
        var request = Json.Read<WorkerRequest>(requestFile); var output = Path.Combine(request.PagesDirectory, "outcome.json");
        Directory.CreateDirectory(request.PagesDirectory);
        try
        {
            request.Parameters.Validate(); dynamic manager = Manager(); object? info = null;
            foreach (dynamic entry in manager.DeviceInfos) if ((string)entry.DeviceID == request.ScannerId && (int)entry.Type == 1) { info = entry; break; }
            if (info is null || (request.RequireDcp7180Dn && !ReadScanner(info).IsDcp7180Dn))
                throw new ScanFailureException(ScanFailureCode.ScannerBinding, request.RequireDcp7180Dn
                    ? "绑定的 DCP-7180DN 扫描仪不可用，请重新查找并绑定。"
                    : "所选 WIA 扫描仪不可用，请检查设备连接或重新选择。");
            dynamic device = ((dynamic)info).Connect();
            bool feeder = request.Parameters.Source == "feeder";
            var selected = WiaSourceSelection.Select<object>((object)device, request.Parameters.Source, Items, Get, Set, allowFixedFlatbed: !request.RequireDcp7180Dn);
            dynamic item = selected.Item;
            if (feeder && !Set(item, 3096, 1)) Set(device, 3096, 1);
            Set(item, 6146, request.Parameters.Color == "color" ? 1 : 2, true);
            int dpi = request.Parameters.Resolution;
            Set(item, 6147, dpi, true); Set(item, 6148, dpi, true);
            if (request.RequireDcp7180Dn || request.Parameters.PaperSize == "A4")
            {
                Set(item, 6149, 0); Set(item, 6150, 0);
                Set(item, 6151, (int)Math.Round(210.0 / 25.4 * dpi), true);
                Set(item, 6152, (int)Math.Round(297.0 / 25.4 * dpi), true);
            }
            WiaSourceSelection.Verify<object>(selected, (object)device, Get);
            Json.Save(Path.Combine(request.PagesDirectory, "source-selection.json"), new
            { requestedSource = request.Parameters.Source, selected.Source, selected.Method, selected.Category, selected.RootSelection });
            int page = 0;
            do
            {
                dynamic image;
                try { image = item.Transfer(BmpFormat); }
                catch (COMException ex) when (WiaSourceSelection.IsEndOfFeeder(request.Parameters.Source, page, ex.HResult))
                { break; }
                string bmp = Path.Combine(request.PagesDirectory, $"page-{page + 1:D4}.bmp"); image.SaveFile(bmp);
                using (var original = Image.FromFile(bmp))
                using (var rgb = new Bitmap(original.Width, original.Height, PixelFormat.Format24bppRgb))
                {
                    rgb.SetResolution(dpi, dpi);
                    using (var graphics = Graphics.FromImage(rgb)) graphics.DrawImage(original, 0, 0, original.Width, original.Height);
                    rgb.Save(Path.Combine(request.PagesDirectory, $"page-{page + 1:D4}.jpg"), ImageFormat.Jpeg);
                }
                page++; Console.WriteLine("PAGE " + page); Console.Out.Flush();
                if (Marshal.IsComObject(image)) Marshal.FinalReleaseComObject(image);
                if (page >= 500) throw new ScanFailureException(ScanFailureCode.Driver, "本次已接收 500 页，达到单次限制。请核对文件后继续下一批。");
            } while (feeder);
            Json.Save(output, new WorkerOutcome()); return 0;
        }
        catch (Exception ex)
        {
            CrashHandling.Record(ex, "WIA.Scan");
            string message = ex is COMException com ? WiaSourceSelection.DescribeError(com.HResult, request.Parameters.Source)
                : ex is ScanFailureException ? ex.Message : "扫描组件未能完成。请核对设备和已收到的页面，并在电脑上查看诊断。";
            Json.Save(output, new WorkerOutcome(message, FailureCode: (ex as ScanFailureException)?.Code ?? ScanFailureCode.Driver)); return 1;
        }
    }
}

internal sealed class WiaBackend(Func<(string Id, bool RequireDcp7180Dn)> scannerTarget, string dataDirectory) : IScanBackend
{
    internal static void CheckOutputFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            using var probe = new FileStream(Path.Combine(folder, ".printscan-write-check"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
            probe.Flush(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            string reason = ex.HResult is unchecked((int)0x80070070) or unchecked((int)0x80070027) ? "目标磁盘空间不足。"
                : ex is UnauthorizedAccessException ? "当前保存位置没有写入权限。" : "当前保存位置无法写入。";
            throw new ScanFailureException(ScanFailureCode.OutputUnavailable, reason + "请在电脑上更改保存位置后再开始扫描。", ex);
        }
    }
    public async Task<ScanResult> ScanAsync(string id, ScanParameters options, string outputFolder, Action<int> pageReceived, CancellationToken token)
    {
        var folder = Path.Combine(dataDirectory, "ScanPages", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        var target = scannerTarget();
        var request = Path.Combine(folder, "request.json");
        Json.Save(request, new WorkerRequest(target.Id, options, folder, target.RequireDcp7180Dn));
        var start = Processes.StartInfo(Environment.ProcessPath!, "--wia-scan", request);
        string? error = null; bool cancelled = false; ScanFailureCode? failureCode = null;
        using (var process = System.Diagnostics.Process.Start(start) ?? throw new IOException("无法启动扫描组件。"))
        using (var job = new ChildJob(process))
        {
            var lastPage = DateTimeOffset.UtcNow; var stderr = process.StandardError.ReadToEndAsync();
            var read = Task.Run(async () =>
            {
                while (await process.StandardOutput.ReadLineAsync() is { } line)
                    if (line.StartsWith("PAGE ") && int.TryParse(line[5..], out int count)) { lastPage = DateTimeOffset.UtcNow; pageReceived(count); }
            });
            try
            {
                while (!process.HasExited)
                {
                    token.ThrowIfCancellationRequested();
                    if (DateTimeOffset.UtcNow - lastPage > TimeSpan.FromMinutes(3)) throw new TimeoutException("扫描连续 3 分钟没有收到页面，已停止等待。请检查设备。");
                    await Task.Delay(150, token);
                }
                await read;
            }
            catch (Exception ex)
            {
                cancelled = ex is OperationCanceledException;
                if (!cancelled)
                {
                    CrashHandling.Record(ex, "scan-wait:" + id);
                    error = ex is TimeoutException ? "连续 3 分钟没有收到页面。请检查扫描仪连接和面板，核对已扫页面。"
                        : "扫描传输中断。请在电脑上查看诊断并核对已收页面。";
                }
                if (!process.HasExited) process.Kill(true);
                await process.WaitForExitAsync(); try { await read; } catch { }
            }
            await stderr;
            var outcome = Path.Combine(folder, "outcome.json");
            if (File.Exists(outcome))
            {
                var result = Json.Read<WorkerOutcome>(outcome);
                if (error == null && !cancelled) { error = result.Error; failureCode = result.FailureCode; }
            }
            else if (!cancelled) error ??= "扫描组件中断。请核对已收到的页面。";
        }
        // Recover a page if cancellation happened after WIA wrote the BMP but before JPEG conversion.
        foreach (var bmp in Directory.GetFiles(folder, "page-*.bmp"))
        {
            var jpeg = Path.ChangeExtension(bmp, ".jpg"); if (File.Exists(jpeg)) continue;
            try
            {
                using var original = Image.FromFile(bmp); using var rgb = new Bitmap(original.Width, original.Height, PixelFormat.Format24bppRgb);
                using (var graphics = Graphics.FromImage(rgb)) graphics.DrawImage(original, 0, 0, original.Width, original.Height);
                rgb.Save(jpeg, ImageFormat.Jpeg);
            }
            catch { error ??= "有页面未完成传输，已保留原始数据，请核对扫描结果。"; }
        }
        var images = Directory.GetFiles(folder, "page-*.jpg").OrderBy(x => x, StringComparer.Ordinal).ToList();
        var saved = SavePages(id, options, outputFolder, images, error, cancelled, failureCode);
        if (saved.Cancelled || saved.Error != null) await Task.Delay(2000); // Give the vendor driver time to release its session.
        return saved;
    }
    internal static ScanResult SavePages(string id, ScanParameters options, string outputFolder, List<string> images,
        string? error = null, bool cancelled = false, ScanFailureCode? failureCode = null)
    {
        if (images.Count == 0) return new([], 0, error, cancelled, failureCode);
        var files = new List<string>();
        try
        {
            Directory.CreateDirectory(outputFolder);
            var stem = "扫描_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N")[..6];
            if (options.Format == "pdf")
            {
                var pages = images.Select(path => { using var image = Image.FromFile(path); return new JpegPage(File.ReadAllBytes(path), image.Width, image.Height); }).ToList();
                var path = Path.Combine(outputFolder, stem + ".pdf"); JpegPdf.Save(path, pages); files.Add(path);
            }
            else for (int i = 0; i < images.Count; i++) { var path = Path.Combine(outputFolder, $"{stem}_{i + 1:D3}.jpg"); File.Copy(images[i], path, false); files.Add(path); }
        }
        catch (Exception ex)
        {
            CrashHandling.Record(ex, "scan-save:" + id);
            failureCode = ScanFailureCode.OutputSaveFailed;
            error = $"已保留 {images.Count} 页，未能完整保存到所选位置。请在电脑上打开保留文件并核对已扫页面。";
            files = images;
        }
        return new(files, images.Count, error, cancelled, failureCode);
    }
    public static async Task<List<ScannerInfo>> DiscoverAsync(string dataDirectory)
    {
        var output = Path.Combine(dataDirectory, "scanner-list-" + Guid.NewGuid().ToString("N") + ".json");
        var result = await Processes.RunAsync(Processes.StartInfo(Environment.ProcessPath!, "--wia-list", output), TimeSpan.FromSeconds(30));
        if (result.Exit != 0) throw new ScanFailureException(ScanFailureCode.Driver,
            (File.Exists(output + ".error") ? Json.Read<WorkerOutcome>(output + ".error").Error : null) ?? "无法读取扫描仪。请检查设备的 WIA 驱动，再点击“查找”。");
        return Json.Read<List<ScannerInfo>>(output);
    }
}
