using Microsoft.Web.WebView2.Core;

namespace CafferoTurboFox;

// Extra tracker blocking, tracking-parameter removal and selective data clearing.
public sealed partial class MainForm
{
    private static readonly string[] TrackerHosts =
    {
        "google-analytics.com", "connect.facebook.net", "hotjar.com", "mixpanel.com",
        "segment.io", "fullstory.com", "clarity.ms", "scorecardresearch.com"
    };
    private static readonly string[] TrackingKeys = { "fbclid", "gclid", "dclid", "msclkid", "mc_eid", "igshid" };

    // Third-party only, so visiting one of these companies' own sites still works.
    private static bool IsThirdPartyTracker(string host, string topHost)
    {
        static bool Under(string h, string domain) => h.Equals(domain, StringComparison.OrdinalIgnoreCase) || h.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
        return TrackerHosts.Any(t => Under(host, t) && !Under(topHost, t));
    }

    private static string RemoveTrackingParameters(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Query.Length < 2) return url;
        var parts = uri.Query[1..].Split('&');
        var kept = parts.Where(p =>
        {
            var key = p.Split('=')[0].ToLowerInvariant();
            return !key.StartsWith("utm_") && !TrackingKeys.Contains(key);
        }).ToArray();
        if (kept.Length == parts.Length) return url;
        return uri.GetLeftPart(UriPartial.Path) + (kept.Length > 0 ? "?" + string.Join("&", kept) : "") + uri.Fragment;
    }

    private void AttachPrivacy(CoreWebView2 core)
    {
        core.NavigationStarting += (_, e) =>
        {
            // HTTPS only; redirects are left alone.
            if (!strictTracking || e.Cancel || e.IsRedirected || !e.Uri.StartsWith("https://")) return;
            var clean = RemoveTrackingParameters(e.Uri);
            if (clean == e.Uri) return;
            e.Cancel = true;
            BeginInvoke(() => { try { core.Navigate(clean); } catch { } });
        };
    }

    private async Task ShowClearDataAsync(IWin32Window owner)
    {
        using var dlg = new Form { Text = "Clear browsing data", Size = new Size(440, 360), StartPosition = FormStartPosition.CenterParent, ForeColor = Color.Black };
        Theme.Attach(dlg);
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, Padding = new Padding(14) };
        dlg.Controls.Add(panel);
        CheckBox Box(string text, bool on)
        {
            var box = new CheckBox { Text = text, Checked = on, AutoSize = true };
            panel.Controls.Add(box);
            return box;
        }
        var hist = Box("Browsing history", true);
        var cookies = Box("Cookies and site data (signs you out)", false);
        var cache = Box("Cached files", true);
        var autofill = Box("WebView2 saved passwords and autofill", false);
        var list = Box("Download list (files stay on disk)", false);
        var perms = Box("Camera, microphone and location choices", false);
        panel.Controls.Add(new Button { Text = "Clear", AutoSize = true, DialogResult = DialogResult.OK });
        if (dlg.ShowDialog(owner) != DialogResult.OK) return;

        var profile = NormalProfile() ?? throw new InvalidOperationException("Open a normal tab first.");
        CoreWebView2BrowsingDataKinds kinds = 0;
        if (hist.Checked) kinds |= CoreWebView2BrowsingDataKinds.BrowsingHistory | CoreWebView2BrowsingDataKinds.DownloadHistory;
        if (cookies.Checked) kinds |= CoreWebView2BrowsingDataKinds.AllSite;
        if (cache.Checked) kinds |= CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage;
        if (autofill.Checked) kinds |= CoreWebView2BrowsingDataKinds.PasswordAutosave | CoreWebView2BrowsingDataKinds.GeneralAutofill;
        if (kinds != 0) await profile.ClearBrowsingDataAsync(kinds);
        if (hist.Checked) { history.Clear(); closedTabs.Clear(); }
        if (list.Checked) downloads.RemoveAll(d => !d.Active);
        if (perms.Checked) await ResetPermissionsAsync();
        SaveData();
        SaveDownloads();
        SaveSession();
        FlushWrites();
        await writeChain;

        // Old copies would otherwise keep what was just cleared.
        var stale = new List<string>();
        if (hist.Checked) stale.AddRange(new[] { "history.json", "session.json" });
        if (list.Checked) stale.Add("downloads.json");
        if (perms.Checked) stale.Add("security.json");
        foreach (var name in stale)
            foreach (var file in Directory.GetFiles(appDir, name + ".*"))
                if (!Path.GetFileName(file).Equals(name, StringComparison.OrdinalIgnoreCase)) File.Delete(file);
        if (hist.Checked) File.Delete(Path.Combine(appDir, "errors.log"));
        MessageBox.Show(owner, "Selected data was cleared.", "caffero TurboFox");
    }
}
