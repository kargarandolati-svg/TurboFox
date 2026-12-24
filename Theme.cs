using System.Runtime.InteropServices;

namespace CafferoTurboFox;

// Colours for the window, menus and dialogs, and the two drawn controls.
internal static class Theme
{
    internal static bool Dark { get; private set; } = true;
    internal static bool Animate { get; private set; } = true;

    internal static Color Back => Dark ? Color.FromArgb(22, 25, 41) : Color.FromArgb(231, 234, 242);
    internal static Color Surface => Dark ? Color.FromArgb(34, 38, 59) : Color.FromArgb(246, 247, 250);
    internal static Color Field => Dark ? Color.FromArgb(48, 53, 80) : Color.White;
    internal static Color Ink => Dark ? Color.FromArgb(238, 240, 247) : Color.FromArgb(27, 31, 48);
    internal static Color Soft => Dark ? Color.FromArgb(168, 174, 198) : Color.FromArgb(91, 97, 120);
    internal static Color Fox => Dark ? Color.FromArgb(242, 140, 40) : Color.FromArgb(199, 95, 10);

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [DllImport("user32.dll")] private static extern bool SystemParametersInfo(int action, int param, out bool value, int flags);

    // mode: System, Light or Dark.
    internal static void Set(string mode, bool animations)
    {
        var appsLight = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
        Dark = mode == "Dark" || mode == "System" && appsLight is 0;
        // Windows "animation effects" turned off always wins.
        Animate = animations && (!SystemParametersInfo(0x1042, 0, out var windows, 0) || windows);
        ToolStripManager.Renderer = new MenuRenderer();
    }

    internal static void Attach(Form form) => form.Load += (_, _) =>
    {
        // Dialog layouts are written for 100% display scaling.
        if (form.DeviceDpi != 96) form.Scale(new SizeF(form.DeviceDpi / 96f, form.DeviceDpi / 96f));
        Apply(form);
    };

    internal static void Apply(Control control)
    {
        switch (control)
        {
            case Form form:
                var dark = Dark ? 1 : 0;
                _ = DwmSetWindowAttribute(form.Handle, 20, ref dark, sizeof(int)); // dark title bar
                form.BackColor = Surface; form.ForeColor = Ink; break;
            case Button button:
                button.FlatStyle = FlatStyle.Flat; button.FlatAppearance.BorderColor = Soft;
                button.BackColor = Field; button.ForeColor = Ink; break;
            case TextBoxBase or ListBox or ListView or ComboBox:
                control.BackColor = Field; control.ForeColor = Ink; break;
            case Label or CheckBox:
                control.ForeColor = Ink; break;
            case Panel:
                control.BackColor = Surface; control.ForeColor = Ink; break;
        }
        foreach (Control child in control.Controls) Apply(child);
    }

    private sealed class MenuColors : ProfessionalColorTable
    {
        public override Color MenuStripGradientBegin => Back;
        public override Color MenuStripGradientEnd => Back;
        public override Color ToolStripDropDownBackground => Surface;
        public override Color ImageMarginGradientBegin => Surface;
        public override Color ImageMarginGradientMiddle => Surface;
        public override Color ImageMarginGradientEnd => Surface;
        public override Color MenuItemSelected => Field;
        public override Color MenuItemSelectedGradientBegin => Field;
        public override Color MenuItemSelectedGradientEnd => Field;
        public override Color MenuItemPressedGradientBegin => Surface;
        public override Color MenuItemPressedGradientMiddle => Surface;
        public override Color MenuItemPressedGradientEnd => Surface;
        public override Color MenuItemBorder => Fox;
        public override Color MenuBorder => Field;
        public override Color SeparatorDark => Field;
        public override Color StatusStripGradientBegin => Back;
        public override Color StatusStripGradientEnd => Back;
    }

    private sealed class MenuRenderer : ToolStripProfessionalRenderer
    {
        public MenuRenderer() : base(new MenuColors()) { RoundedEdges = false; }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) { e.TextColor = Ink; base.OnRenderItemText(e); }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { e.ArrowColor = Ink; base.OnRenderArrow(e); }
    }
}

// A TabControl without its own header; TabStrip draws the tabs instead.
internal sealed class HeaderlessTabs : TabControl
{
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x1328) { m.Result = 1; return; } // TCM_ADJUSTRECT: pages fill the whole control
        base.WndProc(ref m);
    }
}

internal sealed class TabStrip : Control
{
    private readonly TabControl tabs;
    private readonly Action<TabPage> close;
    private readonly Action add;
    private readonly System.Windows.Forms.Timer fade = new() { Interval = 25 };
    private readonly ToolTip tip = new();
    private int hover = -1;
    private int alpha;

    public TabStrip(TabControl tabs, Action<TabPage> close, Action add)
    {
        this.tabs = tabs; this.close = close; this.add = add;
        Dock = DockStyle.Top; Height = S(36); DoubleBuffered = true; ResizeRedraw = true;
        AccessibleName = "Tabs (Ctrl+Tab switches)";
        tabs.SelectedIndexChanged += (_, _) => Invalidate();
        tabs.ControlAdded += (_, e) => { e.Control!.TextChanged += Changed; Invalidate(); };
        tabs.ControlRemoved += (_, e) => { e.Control!.TextChanged -= Changed; Invalidate(); };
        fade.Tick += (_, _) => { alpha = Math.Min(255, alpha + 40); if (alpha == 255) fade.Stop(); Invalidate(); };
    }

    private void Changed(object? sender, EventArgs e) => Invalidate();
    private int S(int pixels) => LogicalToDeviceUnits(pixels);
    private int Room => Math.Max(1, Width - S(44));
    private int TabWidth => Math.Clamp(Room / Math.Max(1, tabs.TabCount), S(36), S(220));
    private int Shown => Math.Min(tabs.TabCount, Math.Max(1, Room / TabWidth));
    // With more tabs than fit, the row scrolls to keep the selected one in view.
    private int First => Math.Clamp(tabs.SelectedIndex - Shown / 2, 0, Math.Max(0, tabs.TabCount - Shown));
    private Rectangle Area(int i) => new(S(6) + (i - First) * TabWidth, S(4), TabWidth - S(2), Height - S(4));
    private Rectangle CloseArea(int i) => new(Area(i).Right - S(24), S(9), S(20), S(20));
    private Rectangle AddArea => new(S(8) + Shown * TabWidth, S(6), S(28), S(26));
    private bool CanClose(int i) => TabWidth >= S(80) || i == tabs.SelectedIndex;
    private int At(Point p) { for (var i = First; i < First + Shown; i++) if (Area(i).Contains(p)) return i; return -1; }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.Back);
        using var icons = new Font("Segoe MDL2 Assets", 8);
        for (var i = First; i < First + Shown; i++)
        {
            var page = tabs.TabPages[i];
            var area = Area(i);
            var selected = i == tabs.SelectedIndex;
            if (selected || i == hover)
            {
                using var fill = new SolidBrush(selected ? Theme.Surface : Color.FromArgb(Theme.Animate ? alpha / 2 : 128, Theme.Field));
                e.Graphics.FillRectangle(fill, area);
            }
            if (selected) { using var line = new SolidBrush(Theme.Fox); e.Graphics.FillRectangle(line, area.X, area.Y, area.Width, S(3)); }
            var sleeping = page.Controls.Count == 0;
            var room = area.Width - S(CanClose(i) ? 30 : 8);
            TextRenderer.DrawText(e.Graphics, page.Text, Font, new Rectangle(area.X + S(8), area.Y, room - S(4), area.Height),
                selected ? Theme.Ink : sleeping ? Color.FromArgb(128, Theme.Soft) : Theme.Soft,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (CanClose(i)) TextRenderer.DrawText(e.Graphics, "\uE8BB", icons, CloseArea(i), Theme.Soft);
        }
        TextRenderer.DrawText(e.Graphics, "\uE710", icons, AddArea, Theme.Ink);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var i = At(e.Location);
        if (i == hover) return;
        hover = i; alpha = 0;
        tip.SetToolTip(this, i >= 0 ? tabs.TabPages[i].ToolTipText : AddArea.Contains(e.Location) ? "New tab" : "");
        if (Theme.Animate && i >= 0) fade.Start();
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e) { hover = -1; fade.Stop(); Invalidate(); }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        var i = At(e.Location);
        if (i < 0) { if (e.Button == MouseButtons.Left && AddArea.Contains(e.Location)) add(); return; }
        if (e.Button == MouseButtons.Middle || e.Button == MouseButtons.Left && CanClose(i) && CloseArea(i).Contains(e.Location)) close(tabs.TabPages[i]);
        else if (e.Button == MouseButtons.Left) tabs.SelectedIndex = i;
        hover = -1;
    }

    protected override void Dispose(bool disposing) { if (disposing) { fade.Dispose(); tip.Dispose(); } base.Dispose(disposing); }
}

// A thin moving line while the current page loads. The timer runs only then.
internal sealed class LoadBar : Control
{
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 30 };
    private int position;
    private bool active;

    public LoadBar()
    {
        Dock = DockStyle.Top; Height = 3; DoubleBuffered = true;
        timer.Tick += (_, _) => { position = (position + 3) % 130; Invalidate(); };
    }

    public void Set(bool value)
    {
        if (active == value) return;
        active = value; position = 0;
        timer.Enabled = value && Theme.Animate;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.Surface);
        if (!active) return;
        using var brush = new SolidBrush(Theme.Fox);
        if (timer.Enabled) e.Graphics.FillRectangle(brush, Width * (position - 30) / 100, 0, Width * 30 / 100, Height);
        else e.Graphics.FillRectangle(brush, 0, 0, Width, Height);
    }

    protected override void Dispose(bool disposing) { if (disposing) timer.Dispose(); base.Dispose(disposing); }
}
