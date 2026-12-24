using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System.Text.Json;

namespace CafferoTurboFox;

// The window frame: toolbar, theme, start page and appearance settings.
public sealed partial class MainForm
{
    private sealed class UiSettings
    {
        public string Theme { get; set; } = "System";
        public bool Animations { get; set; } = true;
        public List<string>? Toolbar { get; set; }
        public List<Ui.Tile>? Tiles { get; set; }
        public bool ShowRecent { get; set; } = true;
        public bool Dusk { get; set; } = true;
        public string Name { get; set; } = "";
        public bool AutoUpdate { get; set; } = true;
        public DateTime LastUpdateCheck { get; set; }
    }

    private UiSettings look = new();
    private readonly TableLayoutPanel toolbar = new() { Dock = DockStyle.Top, Height = 44, Padding = new Padding(6, 4, 6, 4), RowCount = 1 };
    private readonly Panel addressHost = new() { Dock = DockStyle.Fill, Margin = new Padding(6, 2, 6, 2), Padding = new Padding(10, 7, 10, 0) };
    private readonly LoadBar loadBar = new();
    private readonly ToolTip toolTips = new();
    private string UiFile => Path.Combine(appDir, "ui.json");

    private void LoadLook()
    {
        look = ReadJson<UiSettings>(UiFile) ?? new();
        Theme.Set(look.Theme, look.Animations);
    }

    private void SaveLook() => QueueWrite(UiFile, () => JsonSerializer.Serialize(look));

    private void BuildToolbar()
    {
        var old = toolbar.Controls.OfType<Button>().ToList();
        toolbar.SuspendLayout();
        toolbar.Controls.Clear();
        toolbar.Height = LogicalToDeviceUnits(44);
        toolbar.ColumnStyles.Clear();
        foreach (var button in old) button.Dispose();
        var ids = Ui.CleanToolbar(look.Toolbar);
        toolbar.ColumnCount = ids.Count;
        foreach (var id in ids)
        {
            if (id == "address")
            {
                toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                toolbar.Controls.Add(addressHost);
                continue;
            }
            var tool = Ui.Tools.First(t => t.Id == id);
            var button = new Button { Text = tool.Icon, Font = new Font("Segoe MDL2 Assets", 11), Size = LogicalToDeviceUnits(new Size(36, 34)), Margin = new Padding(1),
                FlatStyle = FlatStyle.Flat, AccessibleName = tool.Name };
            button.FlatAppearance.BorderSize = 0;
            toolTips.SetToolTip(button, tool.Name);
            button.Click += (_, _) => RunTool(id);
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            toolbar.Controls.Add(button);
        }
        toolbar.ResumeLayout();
        ApplyLook();
    }

    private void RunTool(string id)
    {
        switch (id)
        {
            case "back": Current?.GoBack(); break;
            case "forward": Current?.GoForward(); break;
            case "reload": Current?.Reload(); break;
            case "home": Navigate(Ui.StartUrl); break;
            case "bookmark": AddBookmark(); break;
            case "newtab": _ = CreateTabAsync(Ui.StartUrl); break;
            case "private": _ = CreateTabAsync(Ui.StartUrl, NewPrivateProfile()); break;
            case "bookmarks": ShowBookmarks(); break;
            case "history": ShowHistory(); break;
            case "downloads": ShowDownloads(); break;
            case "reader": RunSmart(ShowReaderAsync); break;
            case "theme": CycleTheme(); break;
        }
    }

    private void ApplyLook()
    {
        if (IsHandleCreated) Theme.Apply(this); // general colours first, specific ones below
        BackColor = Theme.Back; ForeColor = Theme.Ink;
        toolbar.BackColor = Theme.Surface;
        foreach (var button in toolbar.Controls.OfType<Button>())
        {
            button.BackColor = Theme.Surface; button.ForeColor = Theme.Ink;
            button.FlatAppearance.MouseOverBackColor = Theme.Field;
        }
        addressHost.BackColor = address.BackColor = suggestions.BackColor = Theme.Field;
        address.ForeColor = suggestions.ForeColor = Theme.Ink;
        status.ForeColor = Theme.Soft;
        foreach (var strip in Controls.OfType<ToolStrip>()) { strip.BackColor = Theme.Back; strip.ForeColor = Theme.Ink; strip.Invalidate(); }
        foreach (TabPage page in tabs.TabPages)
        {
            page.BackColor = Theme.Back;
            var view = page.Controls.OfType<WebView2>().FirstOrDefault();
            if (view?.CoreWebView2 is { } core) core.Profile.PreferredColorScheme = ColorScheme;
        }
        Invalidate(true);
    }

    private CoreWebView2PreferredColorScheme ColorScheme =>
        look.Theme == "System" ? CoreWebView2PreferredColorScheme.Auto
        : Theme.Dark ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;

    private void CycleTheme()
    {
        look.Theme = Theme.Dark ? "Light" : "Dark";
        Theme.Set(look.Theme, look.Animations);
        ApplyLook(); SaveLook();
        status.Text = look.Theme + " theme";
    }

    // Follow Windows when it changes between light and dark.
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != 0x001A || look.Theme != "System") return; // WM_SETTINGCHANGE
        var was = Theme.Dark;
        Theme.Set(look.Theme, look.Animations);
        if (was != Theme.Dark) ApplyLook();
    }

    private void SyncLoadBar() => loadBar.Set(tabs.SelectedTab?.Tag is TabInfo { Loading: true });

    private static string AddressText(string url) => Ui.IsStart(url) ? "" : url;

    // ---- Start page ----
    private string StartHtml(bool isPrivate)
    {
        var hour = DateTime.Now.Hour;
        var greeting = isPrivate ? "Private tab" : (hour is >= 5 and < 12 ? "Good morning" : hour is >= 12 and < 18 ? "Good afternoon" : "Good evening")
            + (look.Name.Length > 0 ? ", " + look.Name : "");
        // Private tabs never show history.
        var recent = isPrivate || !look.ShowRecent ? Enumerable.Empty<Ui.Tile>()
            : history.DistinctBy(h => h.Url).Take(5).Select(h => new Ui.Tile(h.Title.Length > 0 ? h.Title : h.Url, h.Url));
        return Ui.StartPage(greeting, look.Tiles ?? Ui.DefaultTiles(), recent, look.Dusk, Theme.Animate);
    }

    // The page is generated here and never requested from the network.
    private void AttachStartPage(CoreWebView2 core, bool isPrivate)
    {
        core.Profile.PreferredColorScheme = ColorScheme;
        core.AddWebResourceRequestedFilter(Ui.StartUrl + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (!Ui.IsStart(e.Request.Uri)) return;
            var body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(StartHtml(isPrivate)));
            e.Response = core.Environment.CreateWebResourceResponse(body, 200, "OK", "Content-Type: text/html; charset=utf-8\nCache-Control: no-store");
        };
        core.NavigationStarting += (_, e) =>
        {
            if (!Ui.IsStart(e.Uri) || !Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri)) return;
            if (uri.AbsolutePath == "/go")
            {
                e.Cancel = true;
                var query = uri.Query.Split('&')[0].Replace("?q=", "").Replace('+', ' ');
                var target = NormalizeUrl(Uri.UnescapeDataString(query));
                BeginInvoke(() => { try { core.Navigate(target); } catch { } });
            }
            else if (uri.AbsolutePath == "/customize")
            {
                e.Cancel = true;
                if (Ui.IsStart(core.Source)) BeginInvoke(ShowAppearance); // other sites cannot open the window
            }
        };
    }

    private void ShowAppearance()
    {
        using var dlg = new Form { Text = "Appearance and toolbar", ClientSize = new Size(520, 640), StartPosition = FormStartPosition.CenterParent };
        Theme.Attach(dlg);
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(14), AutoScroll = true };
        dlg.Controls.Add(panel);
        T Field<T>(string label, T control) where T : Control
        {
            panel.Controls.Add(new Label { Text = label, AutoSize = true });
            control.Width = 470;
            panel.Controls.Add(control);
            return control;
        }
        CheckBox Box(string text, bool on)
        {
            var box = new CheckBox { Text = text, Checked = on, AutoSize = true };
            panel.Controls.Add(box);
            return box;
        }
        var theme = Field("Theme", new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList });
        theme.Items.AddRange(new object[] { "System", "Light", "Dark" });
        theme.SelectedItem = look.Theme;
        var animations = Box("Animations", look.Animations);
        var name = Field("Your name on the start page (optional)", new TextBox { Text = look.Name, MaxLength = 30 });
        var dusk = Box("Sky gradient on the start page", look.Dusk);
        var recent = Box("Show recently visited pages (never in private tabs)", look.ShowRecent);
        var tiles = Field("Shortcuts, one per line: Title | address", new TextBox { Multiline = true, Height = 110, ScrollBars = ScrollBars.Vertical,
            Text = string.Join(Environment.NewLine, (look.Tiles ?? Ui.DefaultTiles()).Select(t => t.Title + " | " + t.Url)) });
        var items = Field("Toolbar: tick to show, move to reorder", new CheckedListBox { Height = 170, CheckOnClick = true, IntegralHeight = false });
        var shown = Ui.CleanToolbar(look.Toolbar);
        var order = shown.Concat(Ui.Tools.Select(t => t.Id).Except(shown)).ToList();
        foreach (var id in order) items.Items.Add(Ui.Tools.First(t => t.Id == id).Name, shown.Contains(id));
        void Move(int step)
        {
            var from = items.SelectedIndex;
            var to = from + step;
            if (from < 0 || to < 0 || to >= order.Count) return;
            var (id, item, on) = (order[from], items.Items[from], items.GetItemChecked(from));
            order.RemoveAt(from); items.Items.RemoveAt(from);
            order.Insert(to, id); items.Items.Insert(to, item);
            items.SetItemChecked(to, on); items.SelectedIndex = to;
        }
        void Add(string text, Action action)
        {
            var b = new Button { Text = text, AutoSize = true };
            b.Click += (_, _) => action();
            panel.Controls.Add(b);
        }
        Add("Move up", () => Move(-1));
        Add("Move down", () => Move(1));
        panel.Controls.Add(new Button { Text = "Save", AutoSize = true, DialogResult = DialogResult.OK });
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        look.Theme = theme.SelectedItem?.ToString() ?? "System";
        look.Animations = animations.Checked;
        look.Name = name.Text.Trim();
        look.Dusk = dusk.Checked;
        look.ShowRecent = recent.Checked;
        look.Tiles = Ui.ParseTiles(tiles.Text);
        look.Toolbar = Ui.CleanToolbar(order.Where((_, i) => items.GetItemChecked(i)));
        Theme.Set(look.Theme, look.Animations);
        BuildToolbar();
        SaveLook();
        foreach (TabPage page in tabs.TabPages)
            if (page.Controls.OfType<WebView2>().FirstOrDefault() is { CoreWebView2: not null } view && Ui.IsStart(view.Source?.ToString())) view.Reload();
    }
}
