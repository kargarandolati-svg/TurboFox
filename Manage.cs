using Microsoft.Web.WebView2.WinForms;
using System.Diagnostics;
using System.Text.Json;

namespace CafferoTurboFox;

// Tab groups, tab search, named sessions, profiles and settings/bookmarks transfer.
public sealed partial class MainForm
{
    private sealed record SavedTab(string Url, string? Group);
    private sealed record Transfer(List<string> Bookmarks, bool StrictTracking, bool AdBlock, List<string> AllowedSites);
    private string SessionsFile => Path.Combine(appDir, "sessions.json");

    private string? Ask(string title, string initial = "")
    {
        using var dlg = new Form { Text = title, ClientSize = new Size(360, 80), StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, ForeColor = Color.Black };
        Theme.Attach(dlg);
        var box = new TextBox { Left = 12, Top = 12, Width = 336, Text = initial };
        var ok = new Button { Text = "OK", Left = 273, Top = 44, DialogResult = DialogResult.OK };
        dlg.Controls.Add(box); dlg.Controls.Add(ok); dlg.AcceptButton = ok;
        return dlg.ShowDialog(this) == DialogResult.OK ? box.Text.Trim() : null;
    }

    private static void SetTitle(TabPage page, string title)
    {
        var info = (TabInfo)page.Tag!;
        info.Title = string.IsNullOrWhiteSpace(title) ? "New tab" : title;
        page.ToolTipText = info.Title;
        page.Text = (info.PrivateProfile != null ? "Private · " : "") + (info.Group != null ? "[" + info.Group + "] " : "")
            + info.Title[..Math.Min(18, info.Title.Length)];
    }

    private void GroupCurrentTab()
    {
        var page = tabs.SelectedTab;
        if (page == null) return;
        var info = (TabInfo)page.Tag!;
        var name = Ask("Group name (empty removes the group)", info.Group ?? "");
        if (name == null || page.IsDisposed) return;
        info.Group = name.Length == 0 ? null : name[..Math.Min(20, name.Length)];
        SetTitle(page, info.Title);
        var last = tabs.TabPages.Cast<TabPage>().LastOrDefault(p => p != page && ((TabInfo)p.Tag!).Group == info.Group);
        if (info.Group != null && last != null)
        {
            restoring = true; // moving a tab must not wake a sleeping neighbour
            tabs.TabPages.Remove(page);
            tabs.TabPages.Insert(tabs.TabPages.IndexOf(last) + 1, page);
            tabs.SelectedTab = page;
            restoring = false;
        }
        SaveSession();
    }

    private void CloseCurrentGroup()
    {
        var group = (tabs.SelectedTab?.Tag as TabInfo)?.Group;
        if (group == null) { status.Text = "This tab is not in a group"; return; }
        if (MessageBox.Show(this, "Close all tabs in group " + group + "?", "Tab group", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        // The selected tab goes last, so sleeping tabs of the group are not woken just to be closed.
        foreach (var page in tabs.TabPages.Cast<TabPage>().Where(p => ((TabInfo)p.Tag!).Group == group)
                     .OrderBy(p => p == tabs.SelectedTab).ToList()) CloseTab(page);
    }

    private void SearchTabs()
    {
        using var dlg = new Form { Text = "Search open tabs", Size = new Size(720, 420), StartPosition = FormStartPosition.CenterParent, ForeColor = Color.Black };
        Theme.Attach(dlg);
        var list = new ListBox { Dock = DockStyle.Fill };
        var query = new TextBox { Dock = DockStyle.Top };
        var open = new Button { Text = "Go to tab", Dock = DockStyle.Bottom, Height = 34, DialogResult = DialogResult.OK };
        dlg.Controls.Add(list); dlg.Controls.Add(query); dlg.Controls.Add(open); dlg.AcceptButton = open;
        var shown = new List<TabPage>();
        void Filter()
        {
            list.Items.Clear(); shown.Clear();
            foreach (TabPage page in tabs.TabPages)
            {
                var info = (TabInfo)page.Tag!;
                var line = $"{info.Group}  {info.Title}  {TabUrl(page)}";
                if (!line.Contains(query.Text, StringComparison.CurrentCultureIgnoreCase)) continue;
                shown.Add(page); list.Items.Add(line);
            }
            if (list.Items.Count > 0) list.SelectedIndex = 0;
        }
        query.TextChanged += (_, _) => Filter();
        list.DoubleClick += (_, _) => dlg.DialogResult = DialogResult.OK;
        dlg.Shown += (_, _) => query.Focus();
        Filter();
        if (dlg.ShowDialog(this) == DialogResult.OK && list.SelectedIndex >= 0) tabs.SelectedTab = shown[list.SelectedIndex];
    }

    private Dictionary<string, List<SavedTab>> LoadSessions() => ReadJson<Dictionary<string, List<SavedTab>>>(SessionsFile) ?? new();

    private async Task OpenSavedTabsAsync(IEnumerable<SavedTab> saved)
    {
        var pages = saved.Select(AddSleepingTab).ToList();
        if (pages.Count == 0) return;
        tabs.SelectedTab = pages[0];
        await WakeSelectedTabAsync();
        SaveSession();
    }

    private void SaveNamedSession()
    {
        var name = Ask("Session name");
        if (string.IsNullOrEmpty(name)) return;
        var saved = tabs.TabPages.Cast<TabPage>()
            .Where(p => ((TabInfo)p.Tag!).PrivateProfile == null)
            .Select(p => (Url: TabUrl(p), ((TabInfo)p.Tag!).Group))
            .Where(x => x.Url != null)
            .Select(x => new SavedTab(x.Url!.ToString(), x.Group)).ToList();
        if (saved.Count == 0 || readOnlyFiles.Contains(SessionsFile)) { status.Text = "Session was not saved"; return; }
        var all = LoadSessions();
        if (all.ContainsKey(name) && MessageBox.Show(this, "Replace the session " + name + "?", "Sessions", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        all[name] = saved;
        WriteAtomic(SessionsFile, JsonSerializer.Serialize(all));
        status.Text = "Session saved";
    }

    private async Task OpenNamedSessionAsync()
    {
        var all = LoadSessions();
        using var dlg = new ListDialog("Saved sessions", all.Keys.OrderBy(k => k));
        if (dlg.ShowDialog(this) == DialogResult.OK && dlg.SelectedValue != null) await OpenSavedTabsAsync(all[dlg.SelectedValue]);
    }

    // Each profile is a separate copy of the app with its own data folder.
    private void OpenProfile()
    {
        var name = Ask("Profile name (letters and digits)");
        if (string.IsNullOrEmpty(name)) return;
        if (Program.CleanProfileName(name) != name) { MessageBox.Show(this, "Use up to 30 letters, digits, - or _.", "Profiles"); return; }
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        start.ArgumentList.Add("--profile");
        start.ArgumentList.Add(name);
        Process.Start(start);
    }

    private void ExportData()
    {
        using var pick = new SaveFileDialog { Filter = "TurboFox data (*.json)|*.json", FileName = "turbofox-data.json" };
        if (pick.ShowDialog(this) != DialogResult.OK) return;
        WriteAtomic(pick.FileName, JsonSerializer.Serialize(new Transfer(bookmarks, strictTracking, adBlock, allowedSites.ToList())));
        status.Text = "Bookmarks and settings exported";
    }

    private void ImportData()
    {
        using var pick = new OpenFileDialog { Filter = "TurboFox data (*.json)|*.json" };
        if (pick.ShowDialog(this) != DialogResult.OK) return;
        var data = JsonSerializer.Deserialize<Transfer>(File.ReadAllText(pick.FileName));
        if (data?.Bookmarks == null || data.AllowedSites == null) throw new InvalidOperationException("This is not a TurboFox data file.");
        if (MessageBox.Show(this, "Bookmarks will be merged. Protection settings and site exceptions will be replaced. Continue?",
                "Import", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        bookmarks = bookmarks.Union(data.Bookmarks.Where(u => Uri.TryCreate(u, UriKind.Absolute, out var x) && x.Scheme is "http" or "https")).ToList();
        adBlock = data.AdBlock;
        allowedSites = new(data.AllowedSites, StringComparer.OrdinalIgnoreCase);
        strictItem.Checked = data.StrictTracking;
        UpdateRequestFilters();
        SaveData();
        RebuildBookmarksMenu();
    }

    private ToolStripMenuItem BuildManageMenu()
    {
        var menu = new ToolStripMenuItem("Manage");
        void Add(string text, Action action) => menu.DropDownItems.Add(text, null, (_, _) => action());
        Add("Search tabs (Ctrl+Shift+A)", SearchTabs);
        Add("Group this tab…", GroupCurrentTab);
        Add("Unload other tabs (free memory)", UnloadOtherTabs);
        Add("Close this group", CloseCurrentGroup);
        Add("Save session…", SaveNamedSession);
        Add("Open session…", () => _ = OpenNamedSessionAsync());
        Add("Open another profile…", OpenProfile);
        Add("Export bookmarks and settings…", ExportData);
        Add("Import bookmarks and settings…", ImportData);
        return menu;
    }
}
