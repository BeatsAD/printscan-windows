using System.Runtime.InteropServices;
using PrintScan.Core;

namespace PrintScan.App;
internal sealed partial class MainForm
{
    delegate bool EnumWindow(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumThreadWindows(uint threadId, EnumWindow callback, IntPtr data);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

    static void ClickControl(Control control, Point point)
    {
        var position = (IntPtr)((point.Y << 16) | (point.X & 0xffff));
        SendMessage(control.Handle, 0x200, IntPtr.Zero, position);
        SendMessage(control.Handle, 0x201, (IntPtr)1, position);
        SendMessage(control.Handle, 0x202, IntPtr.Zero, position);
    }
    static ContextMenuStrip? ChoicePopup(ChoiceField choice)
    {
        ContextMenuStrip? result = null;
        EnumThreadWindows(GetCurrentThreadId(), (window, _) =>
        {
            if (Control.FromHandle(window) is ContextMenuStrip { Visible: true } menu && menu.SourceControl == choice) result = menu;
            return true;
        }, IntPtr.Zero);
        return result;
    }
    static ContextMenuStrip OpenChoice(ChoiceField choice)
    {
        // Synthetic client mouse messages do not send WM_MOUSEACTIVATE.
        // Establish the same active window as a real user click first.
        choice.FindForm()?.Activate();
        choice.Focus(); ClickControl(choice, new Point(choice.Width / 2, choice.Height / 2));
        return ChoicePopup(choice) ?? throw new InvalidOperationException("下拉菜单未展开：" + choice.AccessibleName);
    }
    void CheckSavedChoice(int pageIndex, ChoiceField choice)
    {
        if (pageIndex == 1)
        {
            if (selectedSides != choice.SelectedIndex) throw new InvalidOperationException("打印方式未更新");
            return;
        }
        var saved = Json.Read<Settings>(settingsPath);
        var options = pageIndex == 2 ? saved.Scan : saved.PanelScan;
        bool valid = choice.AccessibleName switch
        {
            "来源" => options.Source == (choice.SelectedIndex == 1 ? "feeder" : "flatbed"),
            "颜色" => options.Color == (choice.SelectedIndex == 1 ? "gray" : "color"),
            "分辨率" => options.Resolution == new[] { 150, 300, 600 }[choice.SelectedIndex],
            "格式" => options.Format == (choice.SelectedIndex == 1 ? "jpeg" : "pdf"),
            _ => false
        };
        if (!valid || notice.Text.Length > 0) throw new InvalidOperationException("下拉选项未保存：" + choice.AccessibleName + " " + notice.Text);
    }
    static async Task<object> CheckChoice(ChoiceField choice, string location, Action verify)
    {
        int original = choice.SelectedIndex, clicks = 0;
        ContextMenuStrip? firstMenu = null;
        int count = OpenChoice(choice).Items.Count;
        ChoicePopup(choice)!.Close();
        for (int pass = 0; pass < 2; pass++)
        {
            for (int index = 0; index < count; index++)
            {
                var menu = OpenChoice(choice); firstMenu ??= menu;
                if (menu != firstMenu || !((ToolStripMenuItem)menu.Items[choice.SelectedIndex]).Checked) throw new InvalidOperationException("下拉菜单复用或选中标记失败：" + location);
                var bounds = menu.Items[index].Bounds;
                ClickControl(menu, new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2));
                await Task.Delay(15);
                if (choice.SelectedIndex != index || menu.Visible || menu.IsDisposed) throw new InvalidOperationException("鼠标选择失败：" + location);
                if (!choice.Focused) throw new InvalidOperationException("选择后未恢复键盘焦点：" + location);
                verify(); clicks++;
            }
        }
        foreach (var reason in new[] { ToolStripDropDownCloseReason.Keyboard, ToolStripDropDownCloseReason.AppClicked, ToolStripDropDownCloseReason.AppFocusChange })
        {
            int before = choice.SelectedIndex; var menu = OpenChoice(choice); menu.Close(reason); await Task.Delay(15);
            if (choice.SelectedIndex != before || menu.Visible || menu.IsDisposed) throw new InvalidOperationException("取消下拉菜单失败：" + location);
            verify();
        }
        choice.FindForm()?.Activate(); choice.Focus();
        SendMessage(choice.Handle, 0x100, (IntPtr)Keys.F4, IntPtr.Zero);
        var keyboardMenu = ChoicePopup(choice) ?? throw new InvalidOperationException("键盘未展开菜单：" + location);
        keyboardMenu.Close(ToolStripDropDownCloseReason.Keyboard);
        await Task.Delay(15);
        if (!choice.Focused) throw new InvalidOperationException("关闭菜单后未恢复键盘焦点：" + location);
        SendMessage(choice.Handle, 0x100, (IntPtr)Keys.Home, IntPtr.Zero);
        SendMessage(choice.Handle, 0x100, (IntPtr)Keys.Down, IntPtr.Zero);
        if (choice.SelectedIndex != Math.Min(1, count - 1)) throw new InvalidOperationException("方向键选择失败：" + location);
        verify();
        choice.Enabled = false; ClickControl(choice, new Point(8, 8));
        if (ChoicePopup(choice) != null) throw new InvalidOperationException("禁用的下拉框仍可展开：" + location);
        choice.Enabled = true; choice.SelectedIndex = original; verify();
        return new { location, control = nameof(ChoiceField), options = count, mouseSelections = clicks, cancelReasons = 3, keyboardSelection = "passed", disabled = "passed", result = "passed" };
    }
    async Task<List<object>> CheckDropdowns()
    {
        var results = new List<object>();
        foreach (int index in new[] { 1, 2, 4 })
        {
            navigation.SelectedIndex = index; RefreshViews(); await Task.Delay(30);
            var choices = Descendants(pages[index]).OfType<ChoiceField>().ToArray();
            if (choices.Length != (index == 1 ? 1 : 4)) throw new InvalidOperationException("下拉框数量与页面不符：" + PageNames[index]);
            foreach (var choice in choices)
            {
                results.Add(await CheckChoice(choice, PageNames[index] + "/" + choice.AccessibleName, () => CheckSavedChoice(index, choice)));
                int selected = choice.SelectedIndex; navigation.SelectedIndex = 0; navigation.SelectedIndex = index;
                if (choice.SelectedIndex != selected) throw new InvalidOperationException("切页后下拉选项丢失");
            }
        }
        // Queue names and scanner records are isolated fixtures, never OS discovery/binding.
        using (var dialog = new Form { Text = "离线设备选择检查", ClientSize = new Size(420, 160), ShowInTaskbar = false })
        {
            var queue = Ui.Combo(["Brother 测试队列一", "Brother 测试队列二"]); queue.AccessibleName = "打印队列";
            queue.Location = new Point(20, 20); int bound = queue.SelectedIndex;
            queue.SelectedIndexChanged += (_, _) => bound = queue.SelectedIndex; dialog.Controls.Add(queue);
            var scanner = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(20, 75), Width = 300 };
            scanner.Items.AddRange([new ScannerInfo("fixture-1", "扫描仪一", "离线"), new ScannerInfo("fixture-2", "扫描仪二", "离线")]);
            scanner.DisplayMember = "Name"; scanner.SelectedIndex = 0; dialog.Controls.Add(scanner); dialog.Show(this);
            results.Add(await CheckChoice(queue, "设置/打印队列（离线同型控件）", () =>
            { if (bound != queue.SelectedIndex) throw new InvalidOperationException("打印队列选择未更新"); }));
            scanner.DroppedDown = true; scanner.SelectedIndex = 1; scanner.DroppedDown = false;
            if (scanner.SelectedItem is not ScannerInfo { Id: "fixture-2" } || scanner.ContextMenuStrip != null) throw new InvalidOperationException("系统扫描仪下拉框检查失败");
            results.Add(new { location = "设置/扫描仪（离线同型控件）", control = nameof(ComboBox), selection = "passed", customMenu = false, result = "passed" });
            var ownedMenu = OpenChoice(queue); ownedMenu.Close(); queue.Dispose();
            if (!ownedMenu.IsDisposed) throw new InvalidOperationException("控件销毁后未释放下拉菜单");
            dialog.Close();
        }
        using (var owner = new Form { ShowInTaskbar = false })
        {
            var choice = Ui.Combo(["一", "二"]); owner.Controls.Add(choice); owner.Show(this);
            var menu = OpenChoice(choice); owner.Dispose();
            if (!menu.IsDisposed) throw new InvalidOperationException("窗口关闭后未释放展开的菜单");
            results.Add(new { location = "下拉菜单生命周期", openMenuOwnerDisposal = "passed", result = "passed" });
        }
        Activate(); return results;
    }
}
