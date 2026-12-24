using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CafferoTurboFox;

// Speed and memory: sleeping tabs, narrow request filters, link preloading and cache control.
public sealed partial class MainForm
{
    private bool preload = true;
    private int cacheLimitMb; // 0 = no automatic clearing
    private bool wasMinimized;

    // ---- Sleeping tabs ----
    private static Uri? TabUrl(TabPage page)
    {
        var source = page.Controls.OfType<WebView2>().FirstOrDefault()?.Source;
        if (source?.Scheme is "http" or "https") return source;
        return Uri.TryCreate((page.Tag as TabInfo)?.PendingUrl, UriKind.Absolute, out var pending)
            && pending.Scheme is "http" or "https" ? pending : null;
    }

    // A tab with a title and an address but no engine, so it uses almost no memory.
    private TabPage AddSleepingTab(SavedTab saved)
    {
        var page = AddTabPage(null);
        var info = (TabInfo)page.Tag!;
        info.PendingUrl = saved.Url;
        info.Group = saved.Group;
        SetTitle(page, Ui.IsStart(saved.Url) ? "New tab" : Uri.TryCreate(saved.Url, UriKind.Absolute, out var u) ? u.Host : saved.Url);
        return page;
    }

    private async Task WakeSelectedTabAsync()
    {
        if (restoring || tabs.SelectedTab is not { IsDisposed: false } page) return;
        if (page.Tag is not TabInfo { PendingUrl: { } url } || page.Controls.OfType<WebView2>().Any()) return;
        await LoadBrowserAsync(page, url);
    }

    private void UnloadOtherTabs()
    {
        if (MessageBox.Show(this, "Unload all other normal tabs? They load again when opened. Unsaved form text and each tab's Back history are lost.",
                "Free memory", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        var count = 0;
        foreach (var page in tabs.TabPages.Cast<TabPage>().ToList())
        {
            if (page == tabs.SelectedTab || page.Tag is not TabInfo { PrivateProfile: null } info) continue;
            var view = page.Controls.OfType<WebView2>().FirstOrDefault();
            var core = view?.CoreWebView2;
            var url = TabUrl(page);
            if (view == null || core == null || url == null || core.IsDocumentPlayingAudio) continue;
            if (downloads.Any(d => d.Active && d.Owner == page)) continue;
            info.PendingUrl = url.ToString();
            info.Filters.Clear();
            info.PreloadScriptId = null;
            info.Loading = false;
            page.Controls.Remove(view);
            view.Dispose();
            lastActive.Remove(page);
            count++;
        }
        status.Text = $"Unloaded tabs: {count}";
    }

    private void TrimMemoryWhileMinimized()
    {
        var minimized = WindowState == FormWindowState.Minimized;
        if (minimized == wasMinimized) return;
        wasMinimized = minimized;
        try
        {
            if (Current?.CoreWebView2 is { } core)
                core.MemoryUsageTargetLevel = minimized ? CoreWebView2MemoryUsageTargetLevel.Low : CoreWebView2MemoryUsageTargetLevel.Normal;
        }
        catch (Exception ex) { Program.Log(ex); }
    }

    // ---- Request filters ----
    // Each filtered request has to wait for the UI thread. Ask only for addresses that could be blocked.
    private const int MaxHostFilters = 200;

    private List<string> RequestFilters()
    {
        var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (adBlock) hosts.UnionWith(blockedHosts);
        if (strictTracking) hosts.UnionWith(TrackerHosts);
        // A large imported list is cheaper to check in code than as thousands of engine filters.
        if (hosts.Count > MaxHostFilters) return new() { "*" };
        // A loose match is enough: the event handler checks the real host name.
        return hosts.Select(h => "*" + h.ToLowerInvariant() + "*").ToList();
    }

    private void ApplyRequestFilters(TabInfo info, CoreWebView2 core)
    {
        var wanted = RequestFilters();
        foreach (var old in info.Filters) core.RemoveWebResourceRequestedFilter(old, CoreWebView2WebResourceContext.All);
        info.Filters.Clear();
        foreach (var filter in wanted)
        {
            core.AddWebResourceRequestedFilter(filter, CoreWebView2WebResourceContext.All);
            info.Filters.Add(filter);
        }
    }

    private void UpdateRequestFilters()
    {
        foreach (TabPage page in tabs.TabPages)
            if (page.Controls.OfType<WebView2>().FirstOrDefault()?.CoreWebView2 is { } core)
                ApplyRequestFilters((TabInfo)page.Tag!, core);
    }

    // ---- Preloading ----
    // Uses Chromium's Speculation Rules: the HTML of a same-site link is fetched when the pointer rests on it.
    // Links with a query string, or that look like they change something, are left alone.
    private const string PreloadScript = """
        (() => {
          if (window !== top || location.protocol !== 'https:') return;
          addEventListener('DOMContentLoaded', () => {
            try {
              if (!HTMLScriptElement.supports?.('speculationrules')) return;
              const risky = ['logout', 'log-out', 'log_out', 'signout', 'sign-out', 'sign_out',
                             'delete', 'remove', 'unsubscribe', 'cart', 'checkout'];
              const rules = document.createElement('script');
              rules.type = 'speculationrules';
              rules.textContent = JSON.stringify({ prefetch: [{ source: 'document', eagerness: 'moderate', where: { and: [
                { href_matches: '/*' },
                { not: { href_matches: '/*\\?(.+)' } },
                { not: { selector_matches: '[download], [rel~="nofollow"], [data-method]' } },
                { not: { selector_matches: risky.map(w => `[href*="${w}" i]`).join(', ') } }
              ] } }] });
              document.head.appendChild(rules);
            } catch { /* the page's security policy may refuse it */ }
          }, { once: true });
        })();
        """;

    // Private tabs never preload. A change applies from the next page load.
    private async Task ApplyPreloadAsync(TabPage page, CoreWebView2 core)
    {
        var info = (TabInfo)page.Tag!;
        try
        {
            if (preload && info.PrivateProfile == null)
                info.PreloadScriptId ??= await core.AddScriptToExecuteOnDocumentCreatedAsync(PreloadScript);
            else if (info.PreloadScriptId != null)
            {
                core.RemoveScriptToExecuteOnDocumentCreated(info.PreloadScriptId);
                info.PreloadScriptId = null;
            }
        }
        catch (Exception ex) { Program.Log(ex); } // preloading is optional
    }

    // ---- Cache ----
    private static long FolderSize(string folder)
    {
        long total = 0;
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", options))
                try { total += file.Length; } catch (IOException) { } // the engine deleted it meanwhile
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return total;
    }

    private Task<long> CacheSizeAsync()
    {
        var root = Path.Combine(normalData, "EBWebView", "Default");
        return Task.Run(() => FolderSize(Path.Combine(root, "Cache")) + FolderSize(Path.Combine(root, "Code Cache")));
    }

    // Removes cached files only. Cookies, sign-ins and site storage stay.
    private async Task ClearCacheAsync()
    {
        var profile = NormalProfile() ?? throw new InvalidOperationException("Open a normal tab first.");
        await profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache);
    }

    private async Task TrimCacheAsync()
    {
        if (cacheLimitMb <= 0) return;
        try
        {
            if (await CacheSizeAsync() <= cacheLimitMb * (1L << 20) || NormalProfile() == null) return;
            await ClearCacheAsync();
            status.Text = "The cache was over its limit and was cleared";
        }
        catch (Exception ex) { Program.Log(ex); }
    }

    private void AddPerformanceSettings(Form dlg, FlowLayoutPanel panel)
    {
        panel.Controls.Add(new Label { Text = "Performance", AutoSize = true, Margin = new Padding(3, 14, 3, 3), Font = new Font("Segoe UI Semibold", 10) });
        var box = new CheckBox { Text = "Preload same-site links on hover (not in private tabs)", AutoSize = true, Checked = preload };
        box.CheckedChanged += async (_, _) =>
        {
            preload = box.Checked;
            SaveData();
            foreach (var page in tabs.TabPages.Cast<TabPage>().ToList())
                if (!page.IsDisposed && page.Controls.OfType<WebView2>().FirstOrDefault()?.CoreWebView2 is { } core)
                    await ApplyPreloadAsync(page, core);
        };
        panel.Controls.Add(box);

        int[] limits = { 0, 250, 500, 1000, 2000 };
        panel.Controls.Add(new Label { Text = "Clear the cache at startup when it is larger than:", AutoSize = true });
        var limit = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 };
        foreach (var mb in limits) limit.Items.Add(mb == 0 ? "Never" : mb + " MB");
        limit.SelectedIndex = Math.Max(0, Array.IndexOf(limits, cacheLimitMb));
        limit.SelectedIndexChanged += (_, _) => { cacheLimitMb = limits[limit.SelectedIndex]; SaveData(); };
        panel.Controls.Add(limit);

        var size = new Label { Text = "Cache size: measuring…", AutoSize = true };
        panel.Controls.Add(size);
        async Task ShowSize()
        {
            var bytes = await CacheSizeAsync();
            if (!size.IsDisposed) size.Text = "Cache size: " + FormatSize(bytes);
        }
        var clear = new Button { Text = "Clear cache now", AutoSize = true };
        clear.Click += async (_, _) =>
        {
            try { await ClearCacheAsync(); await ShowSize(); }
            catch (Exception ex) { MessageBox.Show(dlg, ex.Message, "caffero TurboFox"); }
        };
        panel.Controls.Add(clear);
        dlg.Height = 640;
        dlg.Shown += async (_, _) => await ShowSize();
    }
}
