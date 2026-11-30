using System.Drawing.Drawing2D;
using System.Runtime.CompilerServices;

namespace PrintScan.App;

// Every dimension is a 96-DPI logical value. Runtime layout resolves it once,
// including pages created after the form has already moved to another monitor.
internal static class Theme
{
    public static int PreviewDpi { get; set; }
    public static Color Surface => SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(249, 250, 253);
    public static Color Sidebar => SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(239, 242, 248);
    public static Color Card => SystemColors.Window;
    public static Color Text => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(29, 35, 45);
    public static Color Muted => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(99, 109, 125);
    public static Color Border => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(210, 217, 228);
    public static Color Accent => SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(0, 102, 245);
    public static Color Selection => SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(217, 232, 255);
    public static Color Success => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(29, 154, 59);
    public static Color Warning => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(158, 91, 0);
    public static int Dpi(Control control) => PreviewDpi > 0 ? PreviewDpi : control.DeviceDpi;
    public static int Px(Control control, int value) => (int)Math.Round(value * Dpi(control) / 96.0);
    public static Font Font(float size = 10, FontStyle style = FontStyle.Regular)
    {
        float previewScale = PreviewDpi > 0 ? PreviewDpi / (float)DeviceDpi : 1;
        return new Font("Microsoft YaHei UI", size * previewScale, style);
    }
    public static int DeviceDpi { get; set; } = 96;
    public static GraphicsPath Rounded(Rectangle rectangle, int radius)
    {
        var path = new GraphicsPath(); int d = Math.Max(2, radius * 2);
        if (rectangle.Width < d || rectangle.Height < d) { path.AddRectangle(rectangle); return path; }
        path.AddArc(rectangle.X, rectangle.Y, d, d, 180, 90); path.AddArc(rectangle.Right - d, rectangle.Y, d, d, 270, 90);
        path.AddArc(rectangle.Right - d, rectangle.Bottom - d, d, d, 0, 90); path.AddArc(rectangle.X, rectangle.Bottom - d, d, d, 90, 90); path.CloseFigure(); return path;
    }
    public static void Outline(Graphics graphics, Rectangle bounds, Color fill, Color border, int radius)
    {
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Rounded(bounds, radius); using var brush = new SolidBrush(fill); using var pen = new Pen(border);
        graphics.FillPath(brush, path); graphics.DrawPath(pen, path);
    }
    public static Size TextSize(Control control, string text)
    {
        const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
        if (!control.IsHandleCreated) return TextRenderer.MeasureText(text, control.Font, Size.Empty, flags);
        using var graphics = control.CreateGraphics();
        return TextRenderer.MeasureText(graphics, text, control.Font, Size.Empty, flags);
    }
}

internal static class UiIcons
{
    static readonly Dictionary<string, Image> cache = [];
    public static Image? Get(string name, bool accent = false) => Load(name + (accent ? "-accent" : ""));
    static Image? Load(string key)
    {
        if (cache.TryGetValue(key, out var image)) return image;
        var path = Path.Combine(AppContext.BaseDirectory, "Components", "Icons", key + ".png");
        if (!File.Exists(path)) return null;
        using var input = Image.FromFile(path); image = new Bitmap(input); cache[key] = image; return image;
    }
    public static PictureBox View(string name, int size = 18) => new() { Image = Get(name), Size = new(size, size), SizeMode = PictureBoxSizeMode.Zoom, TabStop = false, Margin = Padding.Empty };
    public static Image? Tone(string name, string tone) => Load(name + "-" + tone) ?? Get(name);
}

internal sealed class ToggleSwitch : CheckBox
{
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Pending { get; set; }
    public ToggleSwitch(string name)
    {
        AccessibleName = name; AccessibleRole = AccessibleRole.CheckButton; AutoCheck = false; AutoSize = false; Size = new(44, 28);
        Margin = Padding.Empty; Cursor = Cursors.Hand; BackColor = Color.Transparent;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
    }
    public override Size GetPreferredSize(Size proposedSize) => new(Theme.Px(this, 44), Theme.Px(this, 28));
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaintBackground(e); e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var track = new Rectangle(Theme.Px(this, 1), (Height - Theme.Px(this, 22)) / 2, Width - Theme.Px(this, 2), Theme.Px(this, 22));
        Color color = Checked ? Theme.Accent : SystemInformation.HighContrast ? SystemColors.ControlDark : Color.FromArgb(172, 179, 190);
        if (!Enabled || Pending) color = ControlPaint.Light(color);
        using var brush = new SolidBrush(color); using var path = Theme.Rounded(track, track.Height / 2); e.Graphics.FillPath(brush, path);
        int inset = Theme.Px(this, 2), diameter = track.Height - inset * 2;
        using var thumb = new SolidBrush(SystemColors.Window);
        e.Graphics.FillEllipse(thumb, Checked ? track.Right - diameter - inset : track.Left + inset, track.Top + inset, diameter, diameter);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle, Theme.Text, BackColor);
    }
}

internal sealed class NavigationList : Control
{
    int selectedIndex = -1, firstVisible;
    internal List<object> Items { get; } = [];
    internal event DrawItemEventHandler? DrawItem;
    internal event EventHandler? SelectedIndexChanged;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal int ItemHeight { get; set; } = 40;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal int SelectedIndex
    {
        get => selectedIndex;
        set
        {
            if (value < 0 || value >= Items.Count || value == selectedIndex) return; selectedIndex = value;
            int count = Math.Max(1, Height / ItemHeight); if (value < firstVisible) firstVisible = value; else if (value >= firstVisible + count) firstVisible = value - count + 1;
            Invalidate(); SelectedIndexChanged?.Invoke(this, EventArgs.Empty); AccessibilityNotifyClients(AccessibleEvents.Selection, value + 1);
        }
    }
    public NavigationList() { TabStop = true; AccessibleRole = AccessibleRole.List; Cursor = Cursors.Hand; SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true); }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor); e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        for (int index = firstVisible; index < Items.Count; index++)
        {
            var bounds = new Rectangle(0, (index - firstVisible) * ItemHeight, Width, ItemHeight); if (bounds.Bottom > Height) break;
            var state = index == selectedIndex ? DrawItemState.Selected : DrawItemState.None; if (index == selectedIndex && Focused && ShowFocusCues) state |= DrawItemState.Focus;
            DrawItem?.Invoke(this, new DrawItemEventArgs(e.Graphics, Font, bounds, index, state));
        }
    }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); SelectedIndex = firstVisible + e.Y / ItemHeight; }
    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Up or Keys.Down or Keys.Home or Keys.End || base.IsInputKey(keyData);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Up or Keys.Down) { SelectedIndex = Math.Clamp(selectedIndex + (e.KeyCode == Keys.Down ? 1 : -1), 0, Items.Count - 1); e.Handled = true; }
        else if (e.KeyCode is Keys.Home or Keys.End) { SelectedIndex = e.KeyCode == Keys.Home ? 0 : Items.Count - 1; e.Handled = true; }
        base.OnKeyDown(e);
    }
    protected override void OnMouseWheel(MouseEventArgs e) { firstVisible = Math.Clamp(firstVisible + (e.Delta < 0 ? 1 : -1), 0, Math.Max(0, Items.Count - Math.Max(1, Height / ItemHeight))); Invalidate(); base.OnMouseWheel(e); }
    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); firstVisible = Math.Min(firstVisible, Math.Max(0, Items.Count - Math.Max(1, Height / Math.Max(1, ItemHeight)))); Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override AccessibleObject CreateAccessibilityInstance() => new NavigationAccessibleObject(this);
    sealed class NavigationAccessibleObject(NavigationList owner) : ControlAccessibleObject(owner)
    {
        public override int GetChildCount() => owner.Items.Count;
        public override AccessibleObject? GetChild(int index) => index >= 0 && index < owner.Items.Count ? new NavigationItemAccessibleObject(owner, index) : null;
    }
    sealed class NavigationItemAccessibleObject(NavigationList owner, int index) : AccessibleObject
    {
        public override string? Name { get => owner.Items[index].ToString(); set { } }
        public override AccessibleRole Role => AccessibleRole.ListItem;
        public override AccessibleStates State => AccessibleStates.Focusable | (owner.SelectedIndex == index ? AccessibleStates.Selected : AccessibleStates.None);
        public override string DefaultAction => "切换页面";
        public override Rectangle Bounds => owner.RectangleToScreen(new Rectangle(0, (index - owner.firstVisible) * owner.ItemHeight, owner.Width, owner.ItemHeight));
        public override void DoDefaultAction() => owner.SelectedIndex = index;
    }
}

internal sealed class InputField : UserControl
{
    readonly TextBox input = new() { BorderStyle = BorderStyle.None, Margin = Padding.Empty };
    public InputField(string text, bool readOnly)
    {
        AutoScaleMode = AutoScaleMode.None; Size = new(264, 30); BackColor = Theme.Card; TabStop = false;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        input.Text = text; input.ReadOnly = readOnly; Controls.Add(input);
        input.TextChanged += (_, _) => base.Text = input.Text;
        input.Enter += (_, _) => Invalidate(); input.Leave += (_, _) => Invalidate();
        input.Validated += (_, _) => OnValidated(EventArgs.Empty);
    }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string Text { get => input.Text; set { input.Text = value ?? ""; base.Text = value ?? ""; } }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool ReadOnly { get => input.ReadOnly; set { if (input.ReadOnly == value) return; input.ReadOnly = value; PerformLayout(); Invalidate(); } }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int MaxLength { get => input.MaxLength; set => input.MaxLength = value; }
    public override Size GetPreferredSize(Size proposedSize) => new(Theme.Px(this, 264), Math.Max(Theme.Px(this, 30), input.PreferredHeight + Theme.Px(this, 10)));
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e); input.AccessibleName = AccessibleName; input.BackColor = ReadOnly && !SystemInformation.HighContrast ? Color.FromArgb(241, 243, 247) : Theme.Card;
        input.ForeColor = Theme.Text; input.SetBounds(Theme.Px(this, 10), Math.Max(1, (Height - input.PreferredHeight) / 2), Math.Max(1, Width - Theme.Px(this, 20)), input.PreferredHeight);
    }
    protected override void OnPaint(PaintEventArgs e)
    { base.OnPaint(e); Theme.Outline(e.Graphics, new Rectangle(0, 0, Width - 1, Height - 1), input.BackColor, ContainsFocus ? Theme.Accent : Theme.Border, Theme.Px(this, 4)); }
}

// A keyboard-operable choice control with a native popup menu and a stable,
// rounded field surface. It does not inherit the OS-dependent ComboBox border.
internal sealed class ChoiceField : Control
{
    readonly string[] choices;
    ContextMenuStrip? popup;
    int selectedIndex;
    public event EventHandler? SelectedIndexChanged;
    public ChoiceField(string[] items, int selected)
    {
        choices = items; selectedIndex = Math.Clamp(selected, 0, choices.Length - 1); Size = new(264, 30); TabStop = true;
        AccessibleRole = AccessibleRole.ComboBox; Cursor = Cursors.Hand;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
    }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int SelectedIndex
    {
        get => selectedIndex;
        set { int next = Math.Clamp(value, 0, choices.Length - 1); if (next == selectedIndex) return; selectedIndex = next; Invalidate(); SelectedIndexChanged?.Invoke(this, EventArgs.Empty); AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1); }
    }
    public string SelectedItem => choices[selectedIndex];
    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string Text { get => SelectedItem; set { int index = Array.IndexOf(choices, value); if (index >= 0) SelectedIndex = index; } }
    public override Size GetPreferredSize(Size proposedSize) => new(Theme.Px(this, 264), Math.Max(Theme.Px(this, 30), Font.Height + Theme.Px(this, 10)));
    protected override void OnClick(EventArgs e) { base.OnClick(e); Focus(); OpenChoices(); }
    void OpenChoices()
    {
        if (!Enabled || IsDisposed || Disposing || popup is { Visible: true }) return;
        if (popup == null)
        {
            popup = new ContextMenuStrip { ShowImageMargin = false };
            popup.Closed += (_, e) =>
            {
                if ((e.CloseReason is ToolStripDropDownCloseReason.ItemClicked or ToolStripDropDownCloseReason.Keyboard) && !IsDisposed && !Disposing && IsHandleCreated)
                    BeginInvoke(() => { if (!IsDisposed && !Disposing && CanFocus && popup is { Visible: false }) Focus(); });
            };
            for (int i = 0; i < choices.Length; i++)
            {
                int index = i; var item = new ToolStripMenuItem(choices[i]);
                item.Click += (_, _) => SelectedIndex = index; popup.Items.Add(item);
            }
        }
        // WinForms still uses the menu after Closed, before firing the item Click.
        // Keep it alive for the control lifetime instead of disposing it in Closed.
        popup.Font = Font; popup.MinimumSize = new Size(Width, 0);
        for (int i = 0; i < popup.Items.Count; i++) ((ToolStripMenuItem)popup.Items[i]).Checked = i == SelectedIndex;
        popup.Show(this, new Point(0, Height));
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { var menu = popup; popup = null; menu?.Dispose(); }
        base.Dispose(disposing);
    }
    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Up or Keys.Down or Keys.Home or Keys.End || base.IsInputKey(keyData);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Space or Keys.F4 || e.Alt && e.KeyCode == Keys.Down) { OpenChoices(); e.Handled = true; }
        else if (e.KeyCode is Keys.Up or Keys.Down) { SelectedIndex += e.KeyCode == Keys.Down ? 1 : -1; e.Handled = true; }
        else if (e.KeyCode is Keys.Home or Keys.End) { SelectedIndex = e.KeyCode == Keys.Home ? 0 : choices.Length - 1; e.Handled = true; }
        base.OnKeyDown(e);
    }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var fill = !Enabled && !SystemInformation.HighContrast ? Color.FromArgb(242, 244, 248) : Theme.Card;
        Theme.Outline(e.Graphics, new Rectangle(0, 0, Width - 1, Height - 1), fill, Focused ? Theme.Accent : Theme.Border, Theme.Px(this, 4));
        TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(Theme.Px(this, 10), 0, Math.Max(0, Width - Theme.Px(this, 38)), Height), Enabled ? Theme.Text : Theme.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        int x = Width - Theme.Px(this, 16), y = Height / 2; using var pen = new Pen(Enabled ? Theme.Text : Theme.Muted, Math.Max(1, Theme.Px(this, 1)));
        e.Graphics.DrawLines(pen, [new Point(x - Theme.Px(this, 4), y - Theme.Px(this, 2)), new Point(x, y + Theme.Px(this, 2)), new Point(x + Theme.Px(this, 4), y - Theme.Px(this, 2))]);
    }
}

internal sealed class ValueField : Control
{
    readonly string? icon;
    public ValueField(string text, string? icon = null) { Text = text; this.icon = icon; Size = new(264, 30); TabStop = false; SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); }
    public override Size GetPreferredSize(Size proposedSize) => new(Theme.Px(this, 264), Math.Max(Theme.Px(this, 30), Font.Height + Theme.Px(this, 10)));
    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        Theme.Outline(e.Graphics, new Rectangle(0, 0, Width - 1, Height - 1), SystemInformation.HighContrast ? Theme.Card : Color.FromArgb(241, 243, 248), Theme.Border, Theme.Px(this, 4));
        int left = Theme.Px(this, 10);
        if (icon != null && UiIcons.Get(icon) is { } image) { int size = Theme.Px(this, 18); e.Graphics.DrawImage(image, left, (Height - size) / 2, size, size); left += Theme.Px(this, 26); }
        TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(left, 0, Math.Max(0, Width - left - Theme.Px(this, 8)), Height), Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
    }
}

internal sealed class NumberField : UserControl
{
    readonly NumericUpDown input;
    public event EventHandler? ValueChanged;
    public NumberField(int minimum, int maximum, int value)
    {
        AutoScaleMode = AutoScaleMode.None; BackColor = Theme.Card; TabStop = false;
        input = new NumericUpDown { Minimum = minimum, Maximum = maximum, Value = value, BorderStyle = BorderStyle.None, TextAlign = HorizontalAlignment.Left };
        Controls.Add(input); input.ValueChanged += (_, _) => ValueChanged?.Invoke(this, EventArgs.Empty);
        input.Enter += (_, _) => Invalidate(); input.Leave += (_, _) => Invalidate();
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
    public decimal Value => input.Value;
    public override Size GetPreferredSize(Size proposedSize) => new(Theme.Px(this, 90), Math.Max(Theme.Px(this, 30), Font.Height + Theme.Px(this, 10)));
    protected override void OnLayout(LayoutEventArgs e)
    { base.OnLayout(e); if (input == null) return; input.AccessibleName = AccessibleName; int height = input.PreferredHeight; input.SetBounds(Theme.Px(this, 10), (Height - height) / 2, Math.Max(1, Width - Theme.Px(this, 14)), height); }
    protected override void OnPaint(PaintEventArgs e)
    { base.OnPaint(e); Theme.Outline(e.Graphics, new Rectangle(0, 0, Width - 1, Height - 1), Theme.Card, ContainsFocus ? Theme.Accent : Theme.Border, Theme.Px(this, 4)); }
}

internal sealed class HistoryGrid : DataGridView
{
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal int StatusColumn { get; set; } = 3;
    protected override void OnCellPainting(DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex == -1 && e.ColumnIndex >= 0)
        {
            using var fill = new SolidBrush(Theme.Sidebar); e.Graphics!.FillRectangle(fill, e.CellBounds); using var pen = new Pen(Theme.Border); e.Graphics.DrawLine(pen, e.CellBounds.Left, e.CellBounds.Bottom - 1, e.CellBounds.Right, e.CellBounds.Bottom - 1);
            TextRenderer.DrawText(e.Graphics, e.FormattedValue?.ToString() ?? "", Font, Rectangle.Inflate(e.CellBounds, -Theme.Px(this, 14), 0), Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding); e.Handled = true;
        }
        else if (e.RowIndex >= 0 && (e.ColumnIndex == 0 || e.ColumnIndex == StatusColumn))
        {
            e.PaintBackground(e.CellBounds, true); e.Paint(e.CellBounds, DataGridViewPaintParts.Border);
            string text = e.FormattedValue?.ToString() ?? ""; bool status = e.ColumnIndex == StatusColumn, active = status && text == "正在提交", pending = status && text == "待提交";
            bool warning = status && !active && !pending && text is not ("已完成" or "已提交");
            var icon = !status ? UiIcons.Get("document", true) : pending ? null : active ? UiIcons.Get("refresh", true) : UiIcons.Tone(warning ? "warning" : "check", warning ? "warning" : "success");
            int pad = Theme.Px(this, 14), size = Theme.Px(this, 18);
            if (icon != null) e.Graphics!.DrawImage(icon, e.CellBounds.Left + pad, e.CellBounds.Top + (e.CellBounds.Height - size) / 2, size, size);
            int leading = pad + (icon == null ? 0 : size + Theme.Px(this, 8));
            TextRenderer.DrawText(e.Graphics!, text, e.CellStyle!.Font ?? Font, new Rectangle(e.CellBounds.Left + leading, e.CellBounds.Top, Math.Max(1, e.CellBounds.Width - leading - pad), e.CellBounds.Height), warning ? Theme.Warning : active ? Theme.Accent : Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            e.Handled = true;
        }
        base.OnCellPainting(e);
    }
}

internal class UtilityButton : Button
{
    readonly bool primary, quiet;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal string? LeadingIcon { get; set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool Divider { get; set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool AlignLeft { get; set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool NeutralText { get; set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool Expanded { get; set; }
    bool hovered;
    public UtilityButton(string text, bool primary = false, bool quiet = false)
    {
        Text = text; this.primary = primary; this.quiet = quiet; AutoSize = false; Size = new(88, 32); FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0; Margin = Padding.Empty; Padding = Padding.Empty; UseMnemonic = false; Cursor = Cursors.Hand;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
    public override Size GetPreferredSize(Size proposedSize) => new(Math.Max(Theme.Px(this, quiet ? 48 : 88), Theme.TextSize(this, Text).Width + Theme.Px(this, quiet ? 16 : 28) + (LeadingIcon == null ? 0 : Theme.Px(this, 24))), Math.Max(Theme.Px(this, 32), Font.Height + Theme.Px(this, 12)));
    protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        Color text = !Enabled ? Theme.Muted : primary ? SystemColors.HighlightText : quiet && !NeutralText ? Theme.Accent : Theme.Text;
        Color fill = primary ? Enabled ? Theme.Accent : Theme.Border : hovered && Enabled ? Theme.Selection : BackColor;
        var bounds = new Rectangle(0, Divider ? Theme.Px(this, 22) : 0, Width - 1, Height - 1 - (Divider ? Theme.Px(this, 22) : 0));
        if (!quiet || hovered) Theme.Outline(e.Graphics, bounds, fill, primary ? fill : Theme.Border, Theme.Px(this, 5));
        if (Divider) { using var pen = new Pen(Theme.Border); int dividerY = Theme.Px(this, 14); e.Graphics.DrawLine(pen, 0, dividerY, Width, dividerY); }
        int inset = Theme.Px(this, quiet ? 4 : 12), iconWidth = LeadingIcon == null ? 0 : Theme.Px(this, 24);
        int contentWidth = Theme.TextSize(this, Text).Width + iconWidth;
        int x = AlignLeft ? inset : Math.Max(inset, (Width - contentWidth) / 2), y = bounds.Top;
        if (LeadingIcon == "chevron")
        {
            int centerX = x + Theme.Px(this, 7), centerY = y + bounds.Height / 2, d = Theme.Px(this, 4); using var pen = new Pen(text, Math.Max(1, Theme.Px(this, 1)));
            Point[] points = Expanded ? [new Point(centerX - d, centerY - d / 2), new Point(centerX, centerY + d / 2), new Point(centerX + d, centerY - d / 2)] : [new Point(centerX - d / 2, centerY - d), new Point(centerX + d / 2, centerY), new Point(centerX - d / 2, centerY + d)];
            e.Graphics.DrawLines(pen, points); x += iconWidth;
        }
        else if (LeadingIcon != null && UiIcons.Get(LeadingIcon, quiet && !NeutralText) is { } image)
        { int size = Theme.Px(this, 17); e.Graphics.DrawImage(image, x, y + (bounds.Height - size) / 2, size, size); x += iconWidth; }
        TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(x, y, Math.Max(0, Width - x - inset), bounds.Height), text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        if (Focused && ShowFocusCues) { var focus = bounds; focus.Inflate(-Theme.Px(this, 3), -Theme.Px(this, 3)); ControlPaint.DrawFocusRectangle(e.Graphics, focus, text, fill); }
    }
}

internal sealed class ActionStrip : FlowLayoutPanel
{
    public ActionStrip(params Control[] controls) { AutoSize = false; WrapContents = false; Margin = Padding.Empty; Padding = Padding.Empty; Controls.AddRange(controls); }
    public override Size GetPreferredSize(Size proposedSize)
    {
        var visible = Controls.Cast<Control>().Where(c => c.Visible).ToArray(); int width = 0, height = 0;
        foreach (var c in visible) { var size = c.GetPreferredSize(Size.Empty); width += size.Width; height = Math.Max(height, size.Height); }
        return new Size(width + Math.Max(0, visible.Length - 1) * Theme.Px(this, 10), height);
    }
    protected override void OnLayout(LayoutEventArgs e)
    {
        foreach (Control c in Controls) { c.Size = c.GetPreferredSize(Size.Empty); c.Margin = new Padding(0, 0, Theme.Px(this, 10), 0); }
        base.OnLayout(e);
    }
}

internal sealed class GroupPanel : Panel
{
    bool arranging;
    public GroupPanel() { Margin = Padding.Empty; BackColor = Theme.Card; SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); }
    public void AddRow(Control row) { row.Dock = DockStyle.None; row.Margin = Padding.Empty; Controls.Add(row); row.VisibleChanged += (_, _) => { Parent?.PerformLayout(); PerformLayout(); }; Parent?.PerformLayout(); }
    public void ClearRows() { foreach (Control c in Controls.Cast<Control>().ToArray()) c.Dispose(); Controls.Clear(); }
    public override Size GetPreferredSize(Size proposedSize)
    {
        int width = Math.Max(1, proposedSize.Width), height = Theme.Px(this, 2);
        foreach (Control row in Controls) if (row.Visible) height += Ui.PreferredHeight(row, width - Theme.Px(this, 2));
        return new(width, height);
    }
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e); if (arranging) return; arranging = true;
        try { int inset = Theme.Px(this, 1), y = inset; foreach (Control row in Controls) if (row.Visible) { int height = Ui.PreferredHeight(row, Width - inset * 2); row.SetBounds(inset, y, Math.Max(1, Width - inset * 2), height); y += height; } }
        finally { arranging = false; }
    }
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e); if (Width < 2 || Height < 2) return; using var path = Theme.Rounded(ClientRectangle, Theme.Px(this, 6)); var old = Region; Region = new Region(path); old?.Dispose();
    }
    protected override void OnPaint(PaintEventArgs e) { base.OnPaint(e); Theme.Outline(e.Graphics, new Rectangle(0, 0, Width - 1, Height - 1), Theme.Card, Theme.Border, Theme.Px(this, 6)); }
}

internal sealed class FormRow : Panel
{
    readonly Label caption;
    readonly Control value;
    readonly Control? action;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal int LogicalHeight { get; set; } = 38;
    internal Label Caption => caption;
    public FormRow(string text, Control value, Control? action = null)
    {
        AccessibleName = text; this.value = value; this.action = action; BackColor = Color.Transparent; Margin = Padding.Empty;
        caption = Ui.Label(text); caption.AutoEllipsis = false; caption.TextAlign = ContentAlignment.MiddleLeft;
        if (value is Label label) { label.TextAlign = ContentAlignment.MiddleRight; label.AutoEllipsis = true; }
        Controls.Add(caption); Controls.Add(value); value.Margin = Padding.Empty;
        if (string.IsNullOrEmpty(value.AccessibleName)) value.AccessibleName = text;
        if (action != null) Controls.Add(action); SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
    public override Size GetPreferredSize(Size proposedSize)
    {
        if (proposedSize.Width > 0 && proposedSize.Width < Theme.Px(this, 480) && value is not ToggleSwitch)
        {
            int content = Math.Max(value.GetPreferredSize(new Size(proposedSize.Width, 0)).Height, action?.GetPreferredSize(Size.Empty).Height ?? 0);
            return new(proposedSize.Width, Theme.Px(this, 36) + Math.Max(Theme.Px(this, 30), content));
        }
        int height = Math.Max(Theme.Px(this, LogicalHeight), Math.Max(caption.Font.Height, value.GetPreferredSize(new Size(proposedSize.Width, 0)).Height) + Theme.Px(this, 8));
        if (action != null) height = Math.Max(height, action.GetPreferredSize(Size.Empty).Height + Theme.Px(this, 8));
        return new(proposedSize.Width, height);
    }
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e); int pad = Theme.Px(this, 18), gap = Theme.Px(this, 12), inner = Math.Max(1, Width - pad * 2);
        if (Width < Theme.Px(this, 480) && value is not ToggleSwitch)
        {
            caption.SetBounds(pad, Theme.Px(this, 6), inner, Theme.Px(this, 20));
            int stackActionWidth = action?.GetPreferredSize(Size.Empty).Width ?? 0, stackValueWidth = Math.Max(1, inner - (stackActionWidth > 0 ? stackActionWidth + gap : 0));
            var stackPreferred = value.GetPreferredSize(new Size(stackValueWidth, 0)); int stackTop = Theme.Px(this, 30), stackHeight = Math.Min(Height - stackTop - Theme.Px(this, 6), Math.Max(Theme.Px(this, 28), stackPreferred.Height));
            if (value is Label label) label.TextAlign = ContentAlignment.MiddleLeft;
            value.SetBounds(pad, stackTop, value is NumberField ? Theme.Px(this, 90) : stackValueWidth, stackHeight);
            if (action != null) { var stackSize = action.GetPreferredSize(Size.Empty); action.SetBounds(Width - pad - stackSize.Width, stackTop + (stackHeight - stackSize.Height) / 2, stackSize.Width, stackSize.Height); }
            return;
        }
        if (value is Label normalLabel) normalLabel.TextAlign = ContentAlignment.MiddleRight;
        int captionWidth = Math.Max(Theme.TextSize(caption, caption.Text).Width + Theme.Px(this, 8), (int)Math.Round(inner * .42));
        captionWidth = Math.Min(captionWidth, Math.Max(Theme.Px(this, 104), inner - Theme.Px(this, 120)));
        int actionWidth = action?.GetPreferredSize(Size.Empty).Width ?? 0;
        int x = pad + captionWidth, right = Width - pad - (actionWidth > 0 ? actionWidth + gap : 0);
        caption.SetBounds(pad, 0, Math.Max(1, captionWidth - gap), Height - 1);
        var preferred = value.GetPreferredSize(new Size(Math.Max(1, right - x), 0));
        int height = Math.Min(Height - Theme.Px(this, 8), Math.Max(Theme.Px(this, 28), preferred.Height));
        if (value is ToggleSwitch) { int w = preferred.Width; value.SetBounds(Width - pad - w, (Height - height) / 2, w, height); }
        else { int w = value is NumericUpDown or NumberField ? Theme.Px(this, 90) : value is ChoiceField ? Math.Min(Theme.Px(this, 280), Math.Max(1, right - x)) : Math.Max(1, right - x); value.SetBounds(x, (Height - height) / 2, w, height); }
        if (action != null) { var size = action.GetPreferredSize(Size.Empty); action.SetBounds(Width - pad - actionWidth, (Height - size.Height) / 2, actionWidth, size.Height); }
    }
    protected override void OnPaint(PaintEventArgs e) { base.OnPaint(e); if (Parent is GroupPanel group && group.Controls.Cast<Control>().LastOrDefault(c => c.Visible) == this) return; using var pen = new Pen(Theme.Border); e.Graphics.DrawLine(pen, 0, Height - 1, Width, Height - 1); }
}

internal sealed class StatusLine : Panel
{
    readonly Label message = Ui.Label("");
    Image? icon;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal int LogicalHeight { get; set; } = 38;
    public ActionStrip Actions { get; } = Ui.Actions();
    public StatusLine() { Controls.Add(message); Controls.Add(Actions); BackColor = Theme.Card; Margin = Padding.Empty; message.TextAlign = ContentAlignment.MiddleLeft; message.AutoEllipsis = true; SetStyle(ControlStyles.OptimizedDoubleBuffer, true); }
    public override Size GetPreferredSize(Size proposedSize) => new(proposedSize.Width, Math.Max(Theme.Px(this, LogicalHeight), Math.Max(message.Font.Height, Actions.GetPreferredSize(Size.Empty).Height) + Theme.Px(this, 8)));
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e); int pad = Theme.Px(this, 18), left = pad + Theme.Px(this, 26); var size = Actions.GetPreferredSize(Size.Empty);
        Actions.SetBounds(Math.Max(left, Width - pad - size.Width), (Height - size.Height) / 2, size.Width, size.Height);
        message.SetBounds(left, 0, Math.Max(1, Width - left - pad - (size.Width > 0 ? size.Width + Theme.Px(this, 10) : 0)), Height);
    }
    public void Set(string text, bool warning = false, bool active = false, bool muted = false)
    {
        message.Text = text; message.AccessibleDescription = text;
        icon = warning ? UiIcons.Tone("warning", "warning") : active ? UiIcons.Get("refresh", true) : muted ? UiIcons.Get("circle") : UiIcons.Tone("check", "success");
        message.ForeColor = warning ? Theme.Warning : muted ? Theme.Muted : Theme.Text;
        BackColor = warning && !SystemInformation.HighContrast ? Color.FromArgb(255, 249, 239) : Color.Transparent;
        PerformLayout(); Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e) { base.OnPaint(e); if (icon != null) { int size = Theme.Px(this, 18); e.Graphics.DrawImage(icon, Theme.Px(this, 18), (Height - size) / 2, size, size); } }
}

internal sealed class IdentityCard : Panel
{
    readonly Label title = Ui.Label("Brother DCP-7180DN"), status = Ui.Label("");
    bool warning;
    public IdentityCard() { title.Font = Theme.Font(12, FontStyle.Bold); Controls.Add(title); Controls.Add(status); BackColor = Theme.Surface; SetStyle(ControlStyles.OptimizedDoubleBuffer, true); }
    public override Size GetPreferredSize(Size proposedSize) => new(proposedSize.Width, Theme.Px(this, 62));
    public void Set(string text, bool warning = false, bool active = false) { status.Text = text; this.warning = warning; Invalidate(); }
    protected override void OnLayout(LayoutEventArgs e) { base.OnLayout(e); int left = Theme.Px(this, 72); title.SetBounds(left, Theme.Px(this, 7), Math.Max(1, Width - left), Theme.Px(this, 24)); status.SetBounds(left + Theme.Px(this, 20), Theme.Px(this, 33), Math.Max(1, Width - left - Theme.Px(this, 20)), Theme.Px(this, 22)); }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e); if (UiIcons.Get("print") is { } image) e.Graphics.DrawImage(image, Theme.Px(this, 4), Theme.Px(this, 10), Theme.Px(this, 36), Theme.Px(this, 36));
        using var pen = new Pen(Theme.Border); e.Graphics.DrawLine(pen, Theme.Px(this, 56), Theme.Px(this, 7), Theme.Px(this, 56), Theme.Px(this, 48));
        using var brush = new SolidBrush(warning ? Theme.Warning : Theme.Success); e.Graphics.FillEllipse(brush, Theme.Px(this, 72), Theme.Px(this, 39), Theme.Px(this, 10), Theme.Px(this, 10));
    }
}

internal sealed class SidebarSummary : Label
{
    public SidebarSummary() { AutoSize = false; SetStyle(ControlStyles.OptimizedDoubleBuffer, true); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var lines = Text.Split('\n'); int top = Theme.Px(this, 14), lineHeight = Theme.Px(this, 24);
        TextRenderer.DrawText(e.Graphics, lines[0], Font, new Rectangle(0, top, Width, lineHeight), Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        string state = lines.Length > 1 ? lines[1] : ""; bool connected = state == "已连接";
        using var brush = new SolidBrush(connected ? Theme.Success : Theme.Muted); int diameter = Theme.Px(this, 9);
        e.Graphics.FillEllipse(brush, 0, top + lineHeight + (lineHeight - diameter) / 2, diameter, diameter);
        TextRenderer.DrawText(e.Graphics, state, Font, new Rectangle(Theme.Px(this, 18), top + lineHeight, Width - Theme.Px(this, 18), lineHeight), connected ? Theme.Text : Theme.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
    }
}

internal sealed class TonerGauge : Control
{
    int? amount;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal int? Amount { get => amount; set { amount = value; Invalidate(); } }
    public override Size GetPreferredSize(Size proposedSize) => new(Theme.Px(this, 264), Theme.Px(this, 28));
    protected override void OnPaint(PaintEventArgs e)
    {
        int labelWidth = Theme.Px(this, amount.HasValue ? 46 : 96), width = Math.Max(1, Width - labelWidth - Theme.Px(this, 12)), height = Theme.Px(this, 8); var track = new Rectangle(0, (Height - height) / 2, width, height);
        Theme.Outline(e.Graphics, track, Theme.Border, Theme.Border, height / 2);
        if (amount > 0) { var fill = new Rectangle(track.X, track.Y, Math.Max(height, width * Math.Clamp(amount.Value, 0, 100) / 100), height); Theme.Outline(e.Graphics, fill, Theme.Accent, Theme.Accent, height / 2); }
        TextRenderer.DrawText(e.Graphics, amount.HasValue ? amount + "%" : "设备未提供", Font, new Rectangle(Width - labelWidth, 0, labelWidth, Height), Theme.Text, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
    }
}

internal sealed class FileCard : Panel
{
    readonly string icon;
    internal Label NameLabel { get; } = Ui.Label("");
    internal Label MetadataLabel { get; } = Ui.Label("", true);
    internal ActionStrip Actions { get; }
    public FileCard(string icon, params Control[] actions)
    {
        this.icon = icon; Actions = Ui.Actions(actions); Controls.Add(NameLabel); Controls.Add(MetadataLabel); Controls.Add(Actions);
        NameLabel.AutoEllipsis = true; MetadataLabel.Font = Theme.Font(9); BackColor = Color.Transparent; SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
    public override Size GetPreferredSize(Size proposedSize) => new(proposedSize.Width, Theme.Px(this, 56));
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e); int pad = Theme.Px(this, 18), left = Theme.Px(this, 66); var size = Actions.GetPreferredSize(Size.Empty);
        Actions.SetBounds(Math.Max(left, Width - pad - size.Width), (Height - size.Height) / 2, size.Width, size.Height);
        int width = Math.Max(1, Width - left - pad - size.Width - Theme.Px(this, 12));
        NameLabel.SetBounds(left, Theme.Px(this, 9), width, Theme.Px(this, 23)); MetadataLabel.SetBounds(left, Theme.Px(this, 32), width, Theme.Px(this, 20));
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e); if (Parent is not GroupPanel) Theme.Outline(e.Graphics, new Rectangle(0, 0, Width - 1, Height - 1), Theme.Card, Theme.Border, Theme.Px(this, 6));
        if (UiIcons.Get(icon, true) is { } image) { int size = Theme.Px(this, 30); e.Graphics.DrawImage(image, Theme.Px(this, 20), (Height - size) / 2, size, size); }
    }
}

internal sealed class PairingCard : Panel
{
    internal PictureBox Qr { get; } = new() { SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.White, TabStop = false };
    internal Label Title { get; } = Ui.Label("手机相机扫码配对");
    internal Label Hint { get; } = Ui.Label("扫码后在电脑确认", true);
    internal Label Expiry { get; } = Ui.Label("", true);
    bool showQr = true;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool ShowQr
    {
        get => showQr;
        set { if (showQr != value) { showQr = value; Qr.Visible = value; Invalidate(); } }
    }
    readonly ActionStrip actions;
    public PairingCard(params Control[] buttons)
    { actions = Ui.Actions(buttons); Title.Font = Theme.Font(11, FontStyle.Bold); Hint.AutoEllipsis = Expiry.AutoEllipsis = true; Controls.Add(Qr); Controls.Add(Title); Controls.Add(Hint); Controls.Add(Expiry); Controls.Add(actions); BackColor = Color.Transparent; }
    public override Size GetPreferredSize(Size proposedSize) => new(proposedSize.Width, Theme.Px(this, 156));
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e); int pad = Theme.Px(this, 22), qrSize = Theme.Px(this, 120), left = Theme.Px(this, 200);
        Qr.SetBounds(pad, (Height - qrSize) / 2, qrSize, qrSize);
        var size = actions.GetPreferredSize(Size.Empty); int actionLeft = Math.Max(left, Width - pad - size.Width);
        int width = Math.Max(1, Width - pad - left);
        Title.SetBounds(left, Theme.Px(this, 22), width, Theme.Px(this, 28)); Hint.SetBounds(left, Theme.Px(this, 53), width, Theme.Px(this, 24)); Expiry.SetBounds(left, Theme.Px(this, 79), width, Theme.Px(this, 24));
        actions.SetBounds(actionLeft, Theme.Px(this, 112), size.Width, size.Height);
    }
    protected override void OnPaint(PaintEventArgs e)
    { base.OnPaint(e); if (ShowQr) { using var pen = new Pen(Theme.Border); int x = Theme.Px(this, 172); e.Graphics.DrawLine(pen, x, Theme.Px(this, 22), x, Height - Theme.Px(this, 22)); } }
}

internal static class Ui
{
    sealed class HeightHint { public int Value; }
    static readonly ConditionalWeakTable<Control, HeightHint> heights = new();
    public static void LogicalHeight(Control control, int height) => heights.GetOrCreateValue(control).Value = height;
    public static int PreferredHeight(Control control, int width) => heights.TryGetValue(control, out var hint) ? Theme.Px(control, hint.Value) : control.GetPreferredSize(new Size(width, 0)).Height;
    public static Label Label(string text, bool muted = false) => new() { Text = text, AutoSize = false, Height = 28, ForeColor = muted ? Theme.Muted : Theme.Text, Margin = Padding.Empty, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
    public static ChoiceField Combo(string[] choices, int selected = 0) => new(choices, selected);
    public static InputField Input(string text, bool readOnly = false) => new(text, readOnly);
    public static ValueField Field(string text, string? icon = null) => new(text, icon);
    public static UtilityButton Button(string text, bool primary = false, bool quiet = false) => new(text, primary, quiet);
    public static ActionStrip Actions(params Control[] controls) => new(controls);
}

internal sealed class UtilityPage : UserControl
{
    readonly Panel viewport = new() { TabStop = false }, stack = new();
    readonly VScrollBar scroll = new() { Visible = false };
    readonly Label heading;
    readonly ActionStrip footer = Ui.Actions(), footerLeft = Ui.Actions();
    internal Label FooterSummary { get; } = Ui.Label("");
    public ActionStrip HeaderActions { get; } = Ui.Actions();
    public List<Action> Updates { get; } = [];
    bool layingOut, hasFooter;
    Control? flexibleContent;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool WrapFooter { get; set; }
    public void SetFlexibleContent(Control control)
    {
        flexibleContent = control; viewport.Controls.Add(control); stack.Visible = false; scroll.Visible = false; PerformLayout();
    }
    public UtilityPage(string title)
    {
        AutoScaleMode = AutoScaleMode.None; Dock = DockStyle.Fill; BackColor = Theme.Surface; Margin = Padding.Empty;
        heading = Ui.Label(title); heading.Font = Theme.Font(17, FontStyle.Bold); heading.TextAlign = ContentAlignment.MiddleLeft;
        Controls.Add(heading); Controls.Add(HeaderActions); Controls.Add(viewport); Controls.Add(footer); Controls.Add(footerLeft); Controls.Add(FooterSummary);
        viewport.Controls.Add(stack); viewport.Controls.Add(scroll); viewport.SizeChanged += (_, _) => FitContent();
        scroll.ValueChanged += (_, _) => stack.Top = -scroll.Value;
        viewport.MouseWheel += ScrollContent; stack.MouseWheel += ScrollContent;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
    public void Add(Control control)
    {
        control.Dock = DockStyle.None; control.Margin = Padding.Empty;
        if (control is not GroupPanel and not FormRow and not StatusLine and not FileCard and not IdentityCard and not UtilityButton and not ActionStrip && control is not Label) Ui.LogicalHeight(control, control.Height);
        stack.Controls.Add(control); TrackFocus(control); control.VisibleChanged += (_, _) => FitContent(); FitContent();
    }
    public GroupPanel Section(string title)
    {
        var label = Ui.Label(title); label.Font = Theme.Font(11, FontStyle.Bold); label.TextAlign = ContentAlignment.BottomLeft;
        Ui.LogicalHeight(label, stack.Controls.Count == 0 ? 30 : 36); Add(label);
        var group = new GroupPanel(); group.VisibleChanged += (_, _) => label.Visible = group.Visible; Add(group); return group;
    }
    public void Footer(params Control[] controls) { footer.Controls.AddRange(controls); hasFooter = true; PerformLayout(); }
    public void FooterLeading(params Control[] controls) { footerLeft.Controls.AddRange(controls); hasFooter = true; PerformLayout(); }
    public UtilityButton Disclosure(string title, EventHandler click)
    {
        var button = Ui.Button(title, quiet: true); button.LeadingIcon = "chevron"; button.AlignLeft = true; button.Divider = true; button.NeutralText = true; Ui.LogicalHeight(button, 46); button.Click += (_, e) => { button.Expanded = !button.Expanded; button.Invalidate(); click(button, e); }; Add(button); return button;
    }
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e); if (layingOut || heading == null) return; int x = Theme.Px(this, Width < Theme.Px(this, 640) ? 24 : 34), top = Theme.Px(this, 16), bottom = Theme.Px(this, 12), headerHeight = Theme.Px(this, 44);
        bool wrap = WrapFooter && Width < Theme.Px(this, 760);
        int width = Math.Max(1, Width - x * 2), footerHeight = hasFooter ? Theme.Px(this, wrap ? 84 : 52) : 0;
        var headerSize = HeaderActions.GetPreferredSize(Size.Empty); HeaderActions.SetBounds(Width - x - headerSize.Width, top, headerSize.Width, headerSize.Height);
        heading.SetBounds(x, top, Math.Max(1, width - headerSize.Width - Theme.Px(this, 12)), Theme.Px(this, 32));
        viewport.SetBounds(x, top + headerHeight, width, Math.Max(1, Height - top - headerHeight - bottom - footerHeight));
        var footerSize = footer.GetPreferredSize(Size.Empty); footer.SetBounds(Width - x - footerSize.Width, Height - bottom - footerSize.Height, footerSize.Width, footerSize.Height);
        var leadingSize = footerLeft.GetPreferredSize(Size.Empty); footerLeft.SetBounds(x, Height - bottom - leadingSize.Height, leadingSize.Width, leadingSize.Height);
        FooterSummary.SetBounds(x, Height - bottom - Theme.Px(this, wrap ? 72 : 32), Math.Max(1, wrap ? width : width - footerSize.Width - Theme.Px(this, 16)), Theme.Px(this, 32)); FooterSummary.Visible = hasFooter && FooterSummary.Text.Length > 0;
        FitContent();
    }
    public void FitContent()
    {
        if (layingOut || viewport.ClientSize.Width <= 0) return; layingOut = true;
        try
        {
            if (flexibleContent != null) { flexibleContent.SetBounds(0, 0, viewport.ClientSize.Width, viewport.ClientSize.Height); flexibleContent.PerformLayout(); return; }
            int available = viewport.ClientSize.Width, max = Theme.Px(this, 720), width = Math.Min(max, available);
            int Measure(int w) { int total = 0; foreach (Control c in stack.Controls) if (c.Visible) total += Ui.PreferredHeight(c, w); return total + Theme.Px(this, 4); }
            int height = Measure(width);
            bool needsScroll = height > viewport.ClientSize.Height; int scrollWidth = needsScroll ? Theme.Px(this, 14) : 0;
            width = Math.Min(max, Math.Max(1, available - scrollWidth));
            int y = 0; stack.Size = new Size(width, Measure(width));
            foreach (Control c in stack.Controls) if (c.Visible) { int h = Ui.PreferredHeight(c, width); c.SetBounds(0, y, width, h); c.PerformLayout(); y += h; }
            scroll.Maximum = Math.Max(0, stack.Height - 1); scroll.LargeChange = Math.Max(1, viewport.Height); scroll.SmallChange = Theme.Px(this, 38);
            scroll.Value = Math.Clamp(scroll.Value, 0, Math.Max(0, stack.Height - viewport.Height)); scroll.Visible = needsScroll;
            scroll.SetBounds(available - scrollWidth, 0, scrollWidth, viewport.Height); scroll.BringToFront();
            stack.Location = new Point(Math.Max(0, (available - scrollWidth - width) / 2), -scroll.Value);
        }
        finally { layingOut = false; }
    }
    void ScrollContent(object? sender, MouseEventArgs e)
    { if (!scroll.Visible) return; scroll.Value = Math.Clamp(scroll.Value - Math.Sign(e.Delta) * Theme.Px(this, 76), 0, Math.Max(0, stack.Height - viewport.Height)); if (e is HandledMouseEventArgs handled) handled.Handled = true; }
    protected override void OnMouseWheel(MouseEventArgs e) { ScrollContent(this, e); base.OnMouseWheel(e); }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    { if (scroll.Visible && keyData is Keys.PageDown or Keys.PageUp) { scroll.Value = Math.Clamp(scroll.Value + (keyData == Keys.PageDown ? 1 : -1) * viewport.Height, 0, Math.Max(0, stack.Height - viewport.Height)); return true; } return base.ProcessCmdKey(ref msg, keyData); }
    void TrackFocus(Control control)
    {
        control.Enter += (_, _) =>
        {
            if (!scroll.Visible) return; var point = stack.PointToClient(control.PointToScreen(Point.Empty)); int value = scroll.Value;
            if (point.Y < value) value = point.Y; else if (point.Y + control.Height > value + viewport.Height) value = point.Y + control.Height - viewport.Height;
            scroll.Value = Math.Clamp(value, 0, Math.Max(0, stack.Height - viewport.Height));
        };
        control.ControlAdded += (_, e) => { if (e.Control != null) TrackFocus(e.Control); };
        foreach (Control child in control.Controls) TrackFocus(child);
    }
    protected override void OnPaint(PaintEventArgs e)
    { base.OnPaint(e); if (hasFooter) { using var pen = new Pen(Theme.Border); int x = viewport.Left, y = Height - Theme.Px(this, WrapFooter && Width < Theme.Px(this, 760) ? 94 : 62); e.Graphics.DrawLine(pen, x, y, Width - x, y); } }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); PerformLayout(); FitContent(); }
    public void RefreshView() { foreach (var update in Updates) update(); PerformLayout(); FitContent(); }
}
