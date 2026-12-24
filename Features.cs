using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CafferoTurboFox;

// Ad blocking, extensions and the settings window.
public sealed partial class MainForm
{
    private bool adBlock = true;
    private int blockedCount = 0;
    private HashSet<string> allowedSites = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> blockedHosts = new(StringComparer.OrdinalIgnoreCase);

    // Small starter list. A larger hosts-format list can be imported in Settings.
    private static readonly string[] DefaultBlockedHosts =
    {
        "doubleclick.net", "googlesyndication.com", "googleadservices.com", "adservice.google.com",
        "adnxs.com", "adsrvr.org", "amazon-adsystem.com", "taboola.com", "outbrain.com",
        "criteo.com", "criteo.net", "pubmatic.com", "rubiconproject.com", "openx.net",
        "scorecardresearch.com", "popads.net", "propellerads.com"
    };

    private string BlocklistFile => Path.Combine(appDir, "blocklist.txt");

    private void LoadBlocklist()
    {
        blockedHosts.Clear();
        blockedHosts.UnionWith(DefaultBlockedHosts);
        try
        {
            if (!File.Exists(BlocklistFile)) return;
            foreach (var raw in File.ReadLines(BlocklistFile))
            {
                var parts = raw.Split('#')[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) continue;
                var host = parts.Length > 1 ? parts[1] : parts[0]; // "0.0.0.0 host" or "host"
                if (host.Contains('.') && host != "0.0.0.0" && Uri.CheckHostName(host) == UriHostNameType.Dns) blockedHosts.Add(host);
            }
        }
        catch (Exception ex) { status.Text = "Could not read block list: " + ex.Message; }
    }

    private bool IsBlockedHost(string host)
    {
        while (true)
        {
            if (blockedHosts.Contains(host)) return true;
            var dot = host.IndexOf('.');
            if (dot < 0) return false;
            host = host[(dot + 1)..];
        }
    }

    private void AttachAdBlocker(TabPage page, CoreWebView2 core)
    {
        var topUrl = "";
        var topHost = "";
        core.NavigationStarting += (_, e) =>
        {
            topUrl = e.Uri;
            topHost = Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) ? u.Host : "";
        };
        ApplyRequestFilters((TabInfo)page.Tag!, core);
        core.WebResourceRequested += (_, e) =>
        {
            if (allowedSites.Contains(topHost)) return;
            // Never block the page the user is opening.
            if (e.ResourceContext == CoreWebView2WebResourceContext.Document && e.Request.Uri == topUrl) return;
            if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri)) return;
            if (!(adBlock && IsBlockedHost(uri.Host)) && !(strictTracking && IsThirdPartyTracker(uri.Host, topHost))) return;
            e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Blocked", "");
            status.Text = $"Blocked requests: {++blockedCount}";
        };
    }

    private void ToggleSiteException()
    {
        var host = Current?.Source?.Host;
        if (string.IsNullOrEmpty(host)) return;
        var added = allowedSites.Add(host);
        if (!added) allowedSites.Remove(host);
        SaveData();
        Current?.Reload();
        status.Text = added ? "Ad blocking off for " + host : "Ad blocking on for " + host;
    }

    // Extensions and browsing data belong to the normal profile, never a private one.
    private CoreWebView2Profile? NormalProfile() => tabs.TabPages.Cast<TabPage>()
        .Where(p => p.Tag is TabInfo { PrivateProfile: null })
        .Select(p => p.Controls.OfType<WebView2>().FirstOrDefault()?.CoreWebView2?.Profile)
        .FirstOrDefault(p => p != null);

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true);
        foreach (var dir in Directory.GetDirectories(from))
            if (Path.GetFileName(dir) != "_metadata") CopyFolder(dir, Path.Combine(to, Path.GetFileName(dir)));
    }

    private void ShowSettings()
    {
        using var dlg = new Form { Text = "Settings", Size = new Size(620, 520), StartPosition = FormStartPosition.CenterParent, ForeColor = Color.Black };
        Theme.Attach(dlg);
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(14), AutoScroll = true };
        dlg.Controls.Add(panel);

        var strict = new CheckBox { Text = "Strict tracking protection", AutoSize = true, Checked = strictTracking };
        strict.CheckedChanged += (_, _) => strictItem.Checked = strict.Checked;
        var ads = new CheckBox { Text = "Block ads", AutoSize = true, Checked = adBlock };
        ads.CheckedChanged += (_, _) => { adBlock = ads.Checked; UpdateRequestFilters(); SaveData(); };
        panel.Controls.Add(strict);
        panel.Controls.Add(ads);

        Button Add(string text, Func<Task> action)
        {
            var b = new Button { Text = text, AutoSize = true };
            b.Click += async (_, _) =>
            {
                try { await action(); }
                catch (Exception ex) { MessageBox.Show(dlg, ex.Message, "caffero TurboFox"); }
            };
            panel.Controls.Add(b);
            return b;
        }

        Add("Import block list…", () =>
        {
            using var pick = new OpenFileDialog { Filter = "Hosts list (*.txt)|*.txt|All files|*.*" };
            if (pick.ShowDialog(dlg) == DialogResult.OK)
            {
                File.Copy(pick.FileName, BlocklistFile, true);
                LoadBlocklist();
                UpdateRequestFilters();
                MessageBox.Show(dlg, $"{blockedHosts.Count} blocked domains loaded.", "caffero TurboFox");
            }
            return Task.CompletedTask;
        });

        Add("Manage extensions…", () => { ShowExtensions(); return Task.CompletedTask; });
        Add("Clear browsing data…", () => ShowClearDataAsync(dlg));
        AddPerformanceSettings(dlg, panel);

        dlg.ShowDialog(this);
    }
}
