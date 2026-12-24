using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System.Diagnostics;
using System.Text.Json;

namespace CafferoTurboFox;

public sealed partial class MainForm : Form
{
    private readonly HeaderlessTabs tabs = new() { Dock = DockStyle.Fill };
    private readonly TextBox address = new() { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 10) };
    private readonly Label status = new() { AutoSize = true, ForeColor = Color.DimGray, Text = "Ready" };
    private readonly string appDir = Program.DataFolder;
    private readonly string normalData;
    private readonly string bookmarksFile;
    private readonly string historyFile;
    private List<string> bookmarks = new();
    private List<HistoryEntry> history = new();
    private readonly ToolStripMenuItem bookmarksMenu = new("Bookmarks");
    private int tabNumber = 0;
    private Task<CoreWebView2Environment>? environmentTask;
    private readonly Stack<string> closedTabs = new();
    private readonly string settingsFile;
    private bool strictTracking = true;
    private ToolStripMenuItem strictItem = null!;

    private sealed record TabInfo(string? PrivateProfile)
    {
        public string? Group { get; set; }
        public string Title { get; set; } = "New tab";
        public string? PendingUrl { get; set; }          // set while the tab is sleeping or still loading
        public List<string> Filters { get; } = new();    // request filters on this tab's engine
        public string? PreloadScriptId { get; set; }
        public bool Loading { get; set; }
    }
    private sealed record AppSettings(bool StrictTracking, bool AdBlock = true, List<string>? AllowedSites = null,
        bool Preload = true, int CacheLimitMb = 0);
    private sealed record HistoryEntry(string Title, string Url, DateTime VisitedAt);

    public MainForm()
    {
        normalData = Path.Combine(appDir, "Profile");
        bookmarksFile = Path.Combine(appDir, "bookmarks.json");
        historyFile = Path.Combine(appDir, "history.json");
        settingsFile = Path.Combine(appDir, "settings.json");
        Directory.CreateDirectory(appDir);
        _ = Task.Run(DeleteOldPrivateFolders);
        LoadData();
        LoadBlocklist();
        LoadDownloads();
        LoadSecurity();
        LoadLook();

        Text = "caffero TurboFox" + (Program.Profile.Length > 0 ? " — " + Program.Profile : "");
        MinimumSize = new Size(900, 600);
        Size = new Size(1360, 850);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(22, 25, 34);
        ForeColor = Color.White;
        KeyPreview = true;

        addressHost.Controls.Add(address);
        address.BorderStyle = BorderStyle.None;
        address.AccessibleName = "Address and search";
        address.PlaceholderText = "Search or type an address";
        address.KeyDown += (_, e) => { if (!HandleSuggestionKey(e) && e.KeyCode == Keys.Enter) { Navigate(address.Text); e.SuppressKeyPress = true; } };

        var menu = new MenuStrip { Dock = DockStyle.Top };
        var file = new ToolStripMenuItem("File");
        file.DropDownItems.Add("New tab", null, (_, _) => _ = CreateTabAsync(Ui.StartUrl));
        file.DropDownItems.Add("New private tab", null, (_, _) => _ = CreateTabAsync(Ui.StartUrl, NewPrivateProfile()));
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add("Exit", null, (_, _) => Close());
        var view = new ToolStripMenuItem("View");
        view.DropDownItems.Add("Switch dark/light theme", null, (_, _) => CycleTheme());
        view.DropDownItems.Add("Appearance and toolbar…", null, (_, _) => ShowAppearance());
        view.DropDownItems.Add("Zoom in", null, (_, _) => ChangeZoom(0.1));
        view.DropDownItems.Add("Zoom out", null, (_, _) => ChangeZoom(-0.1));
        view.DropDownItems.Add("Reset zoom", null, (_, _) => { if (Current != null) Current.ZoomFactor = 1; });
        file.DropDownItems.Insert(2, new ToolStripMenuItem("Reopen closed tab (Ctrl+Shift+T)", null, (_, _) => ReopenClosedTab()));
        strictItem = new ToolStripMenuItem("Strict tracking protection") { Checked = strictTracking, CheckOnClick = true };
        strictItem.CheckedChanged += (_, _) => SetStrictTracking(strictItem.Checked);
        view.DropDownItems.Add(strictItem);
        view.DropDownItems.Add("Ad blocking on/off for this site", null, (_, _) => ToggleSiteException());
        view.DropDownItems.Add("Check for updates…", null, (_, _) => _ = CheckForUpdatesAsync());
        var autoUpdate = new ToolStripMenuItem("Check for updates daily") { CheckOnClick = true, Checked = look.AutoUpdate };
        autoUpdate.CheckedChanged += (_, _) => { look.AutoUpdate = autoUpdate.Checked; SaveLook(); };
        view.DropDownItems.Add(autoUpdate);
        view.DropDownItems.Add("Extensions…", null, (_, _) => ShowExtensions());
        view.DropDownItems.Add("Downloads", null, (_, _) => ShowDownloads());
        view.DropDownItems.Add("Passwords…", null, (_, _) => ShowVault());
        view.DropDownItems.Add("Security…", null, (_, _) => ShowSecurity());
        view.DropDownItems.Add("Settings…", null, (_, _) => ShowSettings());
        menu.Items.Add(file); menu.Items.Add(view); menu.Items.Add(bookmarksMenu); menu.Items.Add(BuildManageMenu()); menu.Items.Add(BuildSmartMenu());
        MainMenuStrip = menu;

        Controls.Add(tabs);
        Controls.Add(loadBar);
        Controls.Add(toolbar);
        Controls.Add(new TabStrip(tabs, CloseTab, () => _ = CreateTabAsync(Ui.StartUrl)));
        Controls.Add(menu);
        Controls.Add(new StatusStrip { Dock = DockStyle.Bottom, Items = { new ToolStripControlHost(status) } });
        tabs.SelectedIndexChanged += (_, _) => { address.Clear(); SyncAddress(); SyncLoadBar(); };
        KeyDown += HandleShortcuts;
        FormClosing += (_, e) =>
        {
            if (!ConfirmStopDownloads(null)) { e.Cancel = true; return; }
            SaveData();
            SaveDownloads();
            SaveSession(clean: true);
            FlushWrites();
            writeChain.Wait(TimeSpan.FromSeconds(5));
        };
        StartStabilityServices();
        RebuildBookmarksMenu();
        StartSmartFeatures();
        BuildToolbar();
        Load += (_, _) => ApplyLook();
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        Shown += (_, _) => ScheduleUpdateCheck();
        Shown += async (_, _) => await StartSessionAsync();
    }

    private WebView2? Current => tabs.SelectedTab?.Controls.OfType<WebView2>().FirstOrDefault();

    private static string NewPrivateProfile() => "private-" + Guid.NewGuid().ToString("N");

    // One shared engine environment for all tabs. No extra Chromium flags: SmartScreen and isolation stay on.
    private async Task<CoreWebView2Environment> GetEnvironmentAsync()
    {
        environmentTask ??= CoreWebView2Environment.CreateAsync(null, normalData,
            new CoreWebView2EnvironmentOptions { AreBrowserExtensionsEnabled = true });
        try { return await environmentTask; }
        catch { environmentTask = null; throw; }
    }

    // url == null: the tab is the target of a popup and must not be navigated here.
    private Task<WebView2?> CreateTabAsync(string? url, string? privateProfile = null)
    {
        var page = AddTabPage(privateProfile);
        tabs.SelectedTab = page;
        return LoadBrowserAsync(page, url);
    }

    private TabPage AddTabPage(string? privateProfile)
    {
        tabNumber++;
        var page = new TabPage(privateProfile != null ? $"Private {tabNumber}" : $"Tab {tabNumber}")
            { BackColor = Theme.Back, ForeColor = Theme.Ink, Tag = new TabInfo(privateProfile) };
        tabs.TabPages.Add(page);
        return page;
    }

    private async Task<WebView2?> LoadBrowserAsync(TabPage page, string? url)
    {
        var info = (TabInfo)page.Tag!;
        var privateProfile = info.PrivateProfile;
        var browser = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Theme.Surface };
        page.Controls.Add(browser);
        try
        {
            var env = await GetEnvironmentAsync();
            if (page.IsDisposed) return null;
            CoreWebView2ControllerOptions? options = null;
            if (privateProfile != null)
            {
                options = env.CreateCoreWebView2ControllerOptions();
                options.ProfileName = privateProfile;
                options.IsInPrivateModeEnabled = true;
            }
            await browser.EnsureCoreWebView2Async(env, options);
            if (page.IsDisposed) return null;
            ConfigureBrowser(page, browser, privateProfile);
            await ApplyPreloadAsync(page, browser.CoreWebView2); // before the first navigation
            if (page.IsDisposed) return null;
            if (url != null) browser.Source = new Uri(NormalizeUrl(url));
            info.PendingUrl = null;
            if (Ui.IsStart(url) && tabs.SelectedTab == page) address.Focus();
            return browser;
        }
        catch (Exception ex)
        {
            if (page.IsDisposed) return null;
            status.Text = "WebView2 initialization failed";
            MessageBox.Show("TurboFox could not start its browser engine.\n\nInstall or update the Microsoft Edge WebView2 Runtime and try again.\n\n" + ex.Message,
                "caffero TurboFox", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return null;
        }
    }

    private void ConfigureBrowser(TabPage page, WebView2 browser, string? privateProfile)
    {
        var isPrivate = privateProfile != null;
        var core = browser.CoreWebView2;
        core.Settings.IsPasswordAutosaveEnabled = !isPrivate;
        core.Settings.IsGeneralAutofillEnabled = !isPrivate;
        core.Settings.IsReputationCheckingRequired = true; // Microsoft Defender SmartScreen
        core.Profile.PreferredTrackingPreventionLevel = TrackingLevel;

        core.NavigationStarting += (_, e) => { if (tabs.SelectedTab == page) { address.Text = AddressText(e.Uri); status.Text = "Connecting…"; } ((TabInfo)page.Tag!).Loading = true; SyncLoadBar(); };
        core.SourceChanged += (_, _) => { if (tabs.SelectedTab == page) address.Text = AddressText(core.Source); SaveSession(); };
        core.ProcessFailed += (_, e) => HandleProcessFailed(page, browser, e);
        lastActive[page] = DateTime.UtcNow;
        core.DocumentTitleChanged += (_, _) =>
        {
            SetTitle(page, core.DocumentTitle);
        };
        core.NavigationCompleted += (_, e) =>
        {
            var source = browser.Source;
            ((TabInfo)page.Tag!).Loading = false;
            SyncLoadBar();
            if (tabs.SelectedTab == page)
                status.Text = !e.IsSuccess ? "Page load issue" : source?.Scheme == "https" ? "HTTPS connection" : "Not secure";
            if (e.IsSuccess && !isPrivate && source != null && source.Scheme is "http" or "https" && !Ui.IsStart(source.ToString()))
            {
                history.Insert(0, new HistoryEntry(core.DocumentTitle, source.ToString(), DateTime.Now));
                if (history.Count > 1500) history.RemoveRange(1500, history.Count - 1500);
                SaveHistory(); // bookmarks and settings did not change
            }
        };
        AttachStartPage(core, isPrivate);
        AttachAdBlocker(page, core);
        AttachSecurity(core, isPrivate);
        AttachPrivacy(core);
        core.NewWindowRequested += async (_, e) =>
        {
            e.Handled = true;
            if (!e.IsUserInitiated) { status.Text = "Pop-up blocked"; return; }
            var deferral = e.GetDeferral();
            try
            {
                var child = await CreateTabAsync(null, privateProfile);
                if (child != null) e.NewWindow = child.CoreWebView2;
            }
            finally { deferral.Complete(); }
        };
        core.WindowCloseRequested += (_, _) => BeginInvoke(() => CloseTab(page));
        core.DownloadStarting += (_, e) => TrackDownload(e, page, isPrivate);
    }

    private CoreWebView2TrackingPreventionLevel TrackingLevel =>
        strictTracking ? CoreWebView2TrackingPreventionLevel.Strict : CoreWebView2TrackingPreventionLevel.Balanced;

    private void SetStrictTracking(bool value)
    {
        strictTracking = value;
        foreach (TabPage page in tabs.TabPages)
        {
            var core = page.Controls.OfType<WebView2>().FirstOrDefault()?.CoreWebView2;
            if (core != null) core.Profile.PreferredTrackingPreventionLevel = TrackingLevel;
        }
        UpdateRequestFilters();
        SaveData();
        status.Text = "Reload the page to apply tracking protection";
    }

    private static string NormalizeUrl(string input)
    {
        input = input.Trim();
        if (string.IsNullOrWhiteSpace(input)) return Ui.StartUrl;
        if (Uri.TryCreate(input, UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https")) return uri.ToString();
        if (input.Contains('.') && !input.Contains(' ') && Uri.TryCreate("https://" + input, UriKind.Absolute, out var web)) return web.ToString();
        return Smart.SearchUrl(input, searchEngine);
    }

    private void Navigate(string text) { if (Current != null) Current.Source = new Uri(NormalizeUrl(text)); }
    private void SyncAddress() { if (tabs.SelectedTab is { } page && TabUrl(page) is { } url) address.Text = AddressText(url.ToString()); }
    private void AddBookmark()
    {
        if (Current?.Source == null) return;
        var url = Current.Source.ToString();
        if (Ui.IsStart(url)) return;
        if (!bookmarks.Contains(url)) { bookmarks.Insert(0, url); SaveData(); RebuildBookmarksMenu(); status.Text = "Bookmark saved"; }
    }
    private void RebuildBookmarksMenu()
    {
        bookmarksMenu.DropDownItems.Clear();
        bookmarksMenu.DropDownItems.Add("Open bookmarks", null, (_, _) => ShowBookmarks());
        bookmarksMenu.DropDownItems.Add(new ToolStripSeparator());
        foreach (var item in bookmarks.Take(25))
            bookmarksMenu.DropDownItems.Add(item, null, (_, _) => Navigate(item));
    }
    private void ShowBookmarks()
    {
        using var dlg = new ListDialog("Bookmarks", bookmarks);
        if (dlg.ShowDialog(this) == DialogResult.OK && dlg.SelectedValue != null) Navigate(dlg.SelectedValue);
    }
    private void ShowHistory()
    {
        var items = history.Select(h => $"{h.VisitedAt:g}  |  {h.Title}  |  {h.Url}").ToList();
        using var dlg = new ListDialog("History", items);
        if (dlg.ShowDialog(this) == DialogResult.OK && dlg.SelectedValue != null)
        {
            var url = dlg.SelectedValue.Split("  |  ").LastOrDefault();
            if (!string.IsNullOrWhiteSpace(url)) Navigate(url);
        }
    }
    private void ChangeZoom(double delta) { if (Current != null) Current.ZoomFactor = Math.Clamp(Current.ZoomFactor + delta, 0.5, 2.5); }
    private void HandleShortcuts(object? sender, KeyEventArgs e)
    {
        if (e.Control && e.KeyCode == Keys.L) { address.Focus(); address.SelectAll(); e.SuppressKeyPress = true; }
        else if (e.Control && e.Shift && e.KeyCode == Keys.A) { SearchTabs(); e.SuppressKeyPress = true; }
        else if (e.Control && e.Shift && e.KeyCode == Keys.T) { ReopenClosedTab(); e.SuppressKeyPress = true; }
        else if (e.Control && e.KeyCode == Keys.T) { _ = CreateTabAsync(Ui.StartUrl); e.SuppressKeyPress = true; }
        else if (e.Control && e.Shift && e.KeyCode == Keys.P) { _ = CreateTabAsync(Ui.StartUrl, NewPrivateProfile()); e.SuppressKeyPress = true; }
        else if (e.Control && e.KeyCode == Keys.W) { CloseCurrentTab(); e.SuppressKeyPress = true; }
        else if (e.Control && e.KeyCode == Keys.J) { ShowDownloads(); e.SuppressKeyPress = true; }
        else if (e.KeyCode == Keys.F9) { RunSmart(ShowReaderAsync); e.SuppressKeyPress = true; }
        else if (e.KeyCode == Keys.F5) { Current?.Reload(); }
        else if (e.Alt && e.KeyCode == Keys.Left) Current?.GoBack();
        else if (e.Alt && e.KeyCode == Keys.Right) Current?.GoForward();
    }
    private void CloseCurrentTab() { if (tabs.SelectedTab != null) CloseTab(tabs.SelectedTab); }

    private void CloseTab(TabPage page)
    {
        if (page.IsDisposed || !ConfirmStopDownloads(page)) return;
        var view = page.Controls.OfType<WebView2>().FirstOrDefault();
        // Private tabs are never remembered.
        if (page.Tag is TabInfo { PrivateProfile: null } && TabUrl(page) is { } source && !Ui.IsStart(source.ToString()))
            closedTabs.Push(source.ToString());
        tabs.TabPages.Remove(page);
        lastActive.Remove(page);
        view?.Dispose();
        page.Dispose();
        SaveSession();
        if (tabs.TabPages.Count == 0) _ = CreateTabAsync(Ui.StartUrl);
        else _ = WakeSelectedTabAsync(); // removing a tab does not always raise SelectedIndexChanged
    }

    private void ReopenClosedTab()
    {
        if (closedTabs.Count > 0) _ = CreateTabAsync(closedTabs.Pop());
        else status.Text = "No closed tab to reopen";
    }

    // Removes private-tab folders left behind by version 0.1.
    private static void DeleteOldPrivateFolders()
    {
        try
        {
            foreach (var dir in Directory.GetDirectories(Path.GetTempPath(), "caffero-TurboFox-private-*"))
                try { Directory.Delete(dir, true); } catch { }
        }
        catch { }
    }
    private void LoadData()
    {
        bookmarks = ReadJson<List<string>>(bookmarksFile) ?? new();
        history = ReadJson<List<HistoryEntry>>(historyFile) ?? new();
        if (ReadJson<AppSettings>(settingsFile) is { } s)
        {
            strictTracking = s.StrictTracking;
            adBlock = s.AdBlock;
            allowedSites = new(s.AllowedSites ?? new(), StringComparer.OrdinalIgnoreCase);
            preload = s.Preload;
            cacheLimitMb = s.CacheLimitMb;
        }
    }

    private void SaveData()
    {
        QueueWrite(bookmarksFile, () => JsonSerializer.Serialize(bookmarks));
        SaveHistory();
        QueueWrite(settingsFile, () => JsonSerializer.Serialize(
            new AppSettings(strictTracking, adBlock, allowedSites.ToList(), preload, cacheLimitMb)));
    }

    private void SaveHistory() => QueueWrite(historyFile, () => JsonSerializer.Serialize(history));

    private sealed class ListDialog : Form
    {
        private readonly ListBox list = new() { Dock = DockStyle.Fill, IntegralHeight = false };
        public string? SelectedValue => list.SelectedItem?.ToString();
        public ListDialog(string title, IEnumerable<string> values)
        {
            Text = title; Size = new Size(850, 500); StartPosition = FormStartPosition.CenterParent;
            list.Items.AddRange(values.Cast<object>().ToArray());
            var open = new Button { Text = "Open", Dock = DockStyle.Bottom, Height = 38, DialogResult = DialogResult.OK };
            Controls.Add(list); Controls.Add(open); AcceptButton = open;
            list.DoubleClick += (_, _) => { DialogResult = DialogResult.OK; Close(); };
            Theme.Attach(this);
        }
    }
}
