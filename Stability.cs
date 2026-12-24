using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System.Text.Json;

namespace CafferoTurboFox;

// Safe storage, session recovery, engine failure recovery and suspending idle tabs.
public sealed partial class MainForm
{
    private sealed record Session(bool Clean, List<string> Urls, int Selected, List<string?>? Groups = null);

    private readonly Dictionary<string, Func<string>> pendingWrites = new();
    private readonly HashSet<string> readOnlyFiles = new(); // could not be read, so never overwrite
    private readonly System.Windows.Forms.Timer saveTimer = new() { Interval = 1500 };
    private readonly System.Windows.Forms.Timer idleTimer = new() { Interval = 30000 };
    private readonly Dictionary<TabPage, DateTime> lastActive = new();
    private readonly Queue<DateTime> recentFailures = new();
    private Task writeChain = Task.CompletedTask;
    private TabPage? activePage;
    private bool restoring;
    private string SessionFile => Path.Combine(appDir, "session.json");

    // ---- Storage ----
    private T? ReadJson<T>(string path) where T : class
    {
        foreach (var candidate in new[] { path, path + ".bak" })
        {
            if (!File.Exists(candidate)) continue;
            try { return JsonSerializer.Deserialize<T>(File.ReadAllText(candidate)); }
            catch (JsonException)
            {
                // Keep the damaged file for recovery, then try the backup.
                try { File.Move(candidate, candidate + ".corrupt-" + DateTime.Now.ToString("yyyyMMddHHmmssfff")); }
                catch { readOnlyFiles.Add(path); }
                status.Text = "A damaged data file was set aside: " + Path.GetFileName(candidate);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                readOnlyFiles.Add(path);
                status.Text = "Cannot read " + Path.GetFileName(path) + "; it will not be changed.";
                return null;
            }
        }
        return null;
    }

    private static void WriteAtomic(string path, string text)
    {
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(text);
            stream.Write(bytes);
            stream.Flush(true);
        }
        if (File.Exists(path)) File.Replace(temp, path, path + ".bak");
        else File.Move(temp, path);
    }

    // Collects changes and writes them off the UI thread, in order.
    // The text is built only when the file is written, so repeated changes cost one serialization.
    private void QueueWrite(string path, Func<string> content)
    {
        if (readOnlyFiles.Contains(path)) return;
        pendingWrites[path] = content;
        if (!saveTimer.Enabled) saveTimer.Start();
    }

    private void FlushWrites()
    {
        saveTimer.Stop();
        foreach (var (path, content) in pendingWrites.ToList())
        {
            var text = content(); // on the UI thread, which owns the lists
            writeChain = writeChain.ContinueWith(_ =>
            {
                for (var attempt = 1; ; attempt++)
                {
                    try { WriteAtomic(path, text); return; }
                    catch (Exception ex)
                    {
                        if (attempt < 3) { Thread.Sleep(200 * attempt); continue; }
                        Program.Log(ex);
                        if (IsHandleCreated && !IsDisposed)
                            try { BeginInvoke(() => status.Text = "Could not save " + Path.GetFileName(path)); } catch (InvalidOperationException) { }
                        return;
                    }
                }
            }, TaskScheduler.Default);
        }
        pendingWrites.Clear();
    }

    // ---- Session ----
    private void SaveSession(bool clean = false)
    {
        if (!restoring) QueueWrite(SessionFile, () => SessionJson(clean));
    }

    private string SessionJson(bool clean)
    {
        var urls = new List<string>();
        var groups = new List<string?>();
        var selected = 0;
        foreach (TabPage page in tabs.TabPages)
        {
            if (page.Tag is not TabInfo { PrivateProfile: null } info) continue;
            var source = TabUrl(page);
            if (source == null) continue;
            if (page == tabs.SelectedTab) selected = urls.Count;
            urls.Add(source.ToString());
            groups.Add(info.Group);
        }
        return JsonSerializer.Serialize(new Session(clean, urls, selected, groups));
    }

    private async Task StartSessionAsync()
    {
        var last = ReadJson<Session>(SessionFile);
        if (last is { Clean: false, Urls.Count: > 0 })
        {
            // Only the selected tab loads now; the others load when first opened.
            restoring = true;
            try
            {
                for (var i = 0; i < Math.Min(30, last.Urls.Count); i++)
                    AddSleepingTab(new SavedTab(last.Urls[i], last.Groups?.ElementAtOrDefault(i)));
                if (last.Selected >= 0 && last.Selected < tabs.TabPages.Count) tabs.SelectedIndex = last.Selected;
            }
            finally { restoring = false; }
            await WakeSelectedTabAsync();
            status.Text = "Tabs restored after an unexpected close";
        }
        foreach (var url in Program.StartUrls) await CreateTabAsync(url);
        if (tabs.TabPages.Count == 0) await CreateTabAsync(Ui.StartUrl);
        SaveSession();
        await TrimCacheAsync();
    }

    // ---- Engine failures ----
    private void HandleProcessFailed(TabPage page, WebView2 browser, CoreWebView2ProcessFailedEventArgs e)
    {
        var kind = e.ProcessFailedKind;
        if (kind is not (CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited
            or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)) return; // other processes restart by themselves
        BeginInvoke(() =>
        {
            if (page.IsDisposed) return;
            var now = DateTime.UtcNow;
            while (recentFailures.Count > 0 && now - recentFailures.Peek() > TimeSpan.FromMinutes(1)) recentFailures.Dequeue();
            recentFailures.Enqueue(now);
            if (recentFailures.Count > 5) { status.Text = "The engine keeps failing. Restart TurboFox."; return; }

            if (kind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
                status.Text = "A page is not responding. Press F5 to reload or Ctrl+W to close it.";
            else if (kind == CoreWebView2ProcessFailedKind.RenderProcessExited)
            {
                browser.CoreWebView2.Reload();
                status.Text = "A page crashed and was reloaded";
            }
            else
            {
                // The whole engine exited: replace this tab with a new one.
                var info = (TabInfo)page.Tag!;
                var url = browser.Source?.ToString() ?? Ui.StartUrl;
                environmentTask = null;
                tabs.TabPages.Remove(page);
                lastActive.Remove(page);
                page.Dispose();
                _ = CreateTabAsync(url, info.PrivateProfile);
            }
        });
    }

    // ---- Memory ----
    private void TrackActiveTab()
    {
        if (activePage is { IsDisposed: false }) lastActive[activePage] = DateTime.UtcNow;
        activePage = tabs.SelectedTab;
        try
        {
            var core = Current?.CoreWebView2;
            if (core == null) return;
            if (core.IsSuspended) core.Resume();
            core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
        }
        catch (Exception ex) { Program.Log(ex); } // the engine may have just failed
    }

    private async void SuspendIdleTabs(object? sender, EventArgs args)
    {
        foreach (var page in tabs.TabPages.Cast<TabPage>().ToList())
        {
            try
            {
                if (page.IsDisposed || page == tabs.SelectedTab) continue;
                if (!lastActive.TryGetValue(page, out var seen) || DateTime.UtcNow - seen < TimeSpan.FromMinutes(5)) continue;
                var browser = page.Controls.OfType<WebView2>().FirstOrDefault();
                var core = browser?.CoreWebView2;
                if (browser == null || browser.Visible || core == null || core.IsSuspended || core.IsDocumentPlayingAudio) continue;
                if (downloads.Any(d => d.Active && d.Owner == page)) continue;
                core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                await core.TrySuspendAsync();
            }
            catch (Exception ex) { Program.Log(ex); }
        }
    }

    private void StartStabilityServices()
    {
        saveTimer.Tick += (_, _) => FlushWrites();
        idleTimer.Tick += SuspendIdleTabs;
        idleTimer.Start();
        tabs.SelectedIndexChanged += (_, _) => { TrackActiveTab(); _ = WakeSelectedTabAsync(); SaveSession(); };
        Resize += (_, _) => TrimMemoryWhileMinimized();
    }
}
