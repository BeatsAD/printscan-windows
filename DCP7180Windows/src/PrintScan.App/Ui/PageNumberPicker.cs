using System.Globalization;

namespace PrintScan.App;

// Keep invalid draft text intact; NumericUpDown's implicit clamping can change a page selection.
internal sealed class PageNumberPicker : UserControl
{
    readonly TextBox input = new() { BorderStyle = BorderStyle.None };
    readonly StepButton up = new(true), down = new(false);
    readonly int maximum;
    bool invalid;
    internal event Action? DraftChanged;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal string DraftText { get => input.Text; set => input.Text = value; }
    internal PageNumberPicker(int maximum, int value, string name)
    {
        this.maximum = maximum; AutoScaleMode = AutoScaleMode.None; BackColor = Theme.Card; Font = Theme.Font(11);
        SetName(name);
        Controls.AddRange([input, up, down]); input.Text = value.ToString(CultureInfo.InvariantCulture);
        input.TextChanged += (_, _) => DraftChanged?.Invoke();
        input.Enter += (_, _) => Invalidate(); input.Leave += (_, _) => Invalidate();
        input.KeyDown += (_, e) => { if (e.KeyCode is Keys.Up or Keys.Down) { Step(e.KeyCode == Keys.Up ? 1 : -1); e.SuppressKeyPress = true; } };
        up.Click += (_, _) => Step(1); down.Click += (_, _) => Step(-1);
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
    internal bool TryGetPage(out int page) => int.TryParse(input.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out page) && page >= 1 && page <= maximum;
    internal void MarkInvalid(bool value) { if (invalid == value) return; invalid = value; Invalidate(); }
    internal void FocusInput() { input.Focus(); input.SelectAll(); }
    internal void SetName(string name) { AccessibleName = input.AccessibleName = name; up.AccessibleName = name + "增加"; down.AccessibleName = name + "减少"; }
    void Step(int delta)
    {
        if (TryGetPage(out int page)) input.Text = Math.Clamp((long)page + delta, 1, maximum).ToString(CultureInfo.InvariantCulture);
        FocusInput();
    }
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e); if (input == null) return;
        int arrow = Theme.Px(this, 25), inset = Theme.Px(this, 10);
        input.SetBounds(inset, Math.Max(0, (Height - input.PreferredHeight) / 2), Math.Max(1, Width - arrow - inset - 2), input.PreferredHeight);
        up.SetBounds(Width - arrow + 1, 1, arrow - 2, Math.Max(1, Height / 2 - 1));
        down.SetBounds(Width - arrow + 1, Height / 2 + 1, arrow - 2, Math.Max(1, Height - Height / 2 - 2));
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Theme.Outline(e.Graphics, new(0, 0, Width - 1, Height - 1), Theme.Card, invalid ? Theme.Warning : ContainsFocus ? Theme.Accent : Theme.Border, Theme.Px(this, 4));
        using var pen = new Pen(Theme.Border); int x = Width - Theme.Px(this, 25);
        e.Graphics.DrawLine(pen, x, 1, x, Height - 2); e.Graphics.DrawLine(pen, x, Height / 2, Width - 2, Height / 2);
    }
    sealed class StepButton(bool increase) : Button
    {
        public StepButton() : this(true) { }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Card); using var pen = new Pen(Theme.Text, Math.Max(1, Theme.Px(this, 1)));
            int x = Width / 2, y = Height / 2, r = Theme.Px(this, 4), sign = increase ? 1 : -1;
            e.Graphics.DrawLines(pen, [new(x - r, y + sign * 2), new(x, y - sign * 2), new(x + r, y + sign * 2)]);
        }
        protected override bool ShowFocusCues => false;
        protected override void OnCreateControl() { base.OnCreateControl(); TabStop = false; Cursor = Cursors.Hand; }
    }
}
