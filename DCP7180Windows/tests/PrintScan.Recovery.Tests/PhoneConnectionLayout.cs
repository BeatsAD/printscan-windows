using System.Collections;
using System.ComponentModel;
using System.Drawing.Imaging;
using PrintScan.Core;

internal static partial class Program
{
    static void CheckPhoneConnectionLayout(string output)
    {
        Directory.CreateDirectory(output);
        var type = App.GetType("PrintScan.App.MainForm", true)!;
        using var form = (Form)Activator.CreateInstance(type, Instance, null, [false, output], null)!;
        var shown = typeof(Form).GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).Single(f => f.Name.Equals("s_shownEvent", StringComparison.OrdinalIgnoreCase));
        var events = (EventHandlerList)typeof(Component).GetProperty("Events", Instance)!.GetValue(form)!;
        var key = shown.GetValue(null)!; events.RemoveHandler(key, events[key]);
        form.ShowInTaskbar = false; form.Size = new Size(800, 700); form.Show(); Application.DoEvents();
        var navigation = type.GetField("navigation", Instance)!.GetValue(form)!;
        navigation.GetType().GetProperty("SelectedIndex", Instance)!.SetValue(navigation, 3);
        var page = (Control)((IDictionary)type.GetField("pages", Instance)!.GetValue(form)!)[3]!;
        var results = new List<object>();
        void VerifyButton(string caption)
        {
            var button = Descendants(page).Single(c => c.Visible && c.Text == caption);
            Assert(button.Width > 0 && button.Height > 0, "phone button has empty bounds: " + caption);
            for (Control child = button; child.Parent != null && child.Parent != page; child = child.Parent)
                Assert(child.Parent.ClientRectangle.Contains(child.Bounds), "phone button clipped: " + caption);
        }
        try
        {
            foreach (var state in new[] { "login", "funnel", "qr", "paired" })
            {
                Set(form, "previewPhoneReady", state is "qr" or "paired");
                Set(form, "previewPairingCode", state == "qr");
                Set(form, "previewConnectionStage", state is "login" or "funnel" ? state : null!);
                Invoke(form, "RefreshViews"); Application.DoEvents(); form.PerformLayout(); page.PerformLayout();
                if (state is "login" or "funnel")
                { VerifyButton(state == "login" ? "登录" : "启用固定网址"); VerifyButton("取消"); }
                else { VerifyButton("刷新二维码"); VerifyButton("复制链接"); }
                using var bitmap = new Bitmap(form.ClientSize.Width, form.ClientSize.Height);
                form.DrawToBitmap(bitmap, form.ClientRectangle); bitmap.Save(Path.Combine(output, state + ".png"), ImageFormat.Png);
                results.Add(new { state, width = form.Width, height = form.Height, dpi = form.DeviceDpi, passed = true });
            }
            Json.Save(Path.Combine(output, "phone-layout-report.json"), results);
            Console.WriteLine("PASS phone login, Funnel consent, QR and paired actions remain visible at one window size");
        }
        finally { ((Task)Invoke(form, "Quit")!).GetAwaiter().GetResult(); }
    }
}
