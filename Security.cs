using Microsoft.Web.WebView2.Core;
using System.Diagnostics;
using System.Text.Json;

namespace CafferoTurboFox;

// Site permissions, HTTPS-only mode, a user-supplied dangerous-domain list and secure DNS setup.
public sealed partial class MainForm
{
    private sealed class SecuritySettings
    {
        public bool HttpsOnly { get; set; } = true;
        public Dictionary<string, bool> Permissions { get; set; } = new(); // "origin|kind" -> allowed
    }

    private SecuritySettings security = new();
    private readonly HashSet<string> dangerousHosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> httpAllowed = new(StringComparer.OrdinalIgnoreCase); // this session only
    private string SecurityFile => Path.Combine(appDir, "security.json");
    private string DangerousFile => Path.Combine(appDir, "dangerous.txt");

    private void LoadSecurity()
    {
        security = ReadJson<SecuritySettings>(SecurityFile) ?? new();
        LoadDangerousList();
    }

    private void SaveSecurity() => QueueWrite(SecurityFile, () => JsonSerializer.Serialize(security));

    private void LoadDangerousList()
    {
        dangerousHosts.Clear();
        try
        {
            if (!File.Exists(DangerousFile)) return;
            foreach (var raw in File.ReadLines(DangerousFile))
            {
                var parts = raw.Split('#')[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) continue;
                var host = parts.Length > 1 ? parts[1] : parts[0];
                if (host.Contains('.') && host != "0.0.0.0" && Uri.CheckHostName(host) == UriHostNameType.Dns) dangerousHosts.Add(host);
            }
        }
        catch (Exception ex) { status.Text = "Could not read the dangerous-site list: " + ex.Message; }
    }

    private bool IsDangerous(string host)
    {
        for (var h = host.TrimEnd('.'); ; h = h[(h.IndexOf('.') + 1)..])
        {
            if (dangerousHosts.Contains(h)) return true;
            if (!h.Contains('.')) return false;
        }
    }

    private void AttachSecurity(CoreWebView2 core, bool isPrivate)
    {
        void CheckNavigation(CoreWebView2NavigationStartingEventArgs e, bool topLevel)
        {
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
            if (IsDangerous(uri.Host))
            {
                e.Cancel = true;
                status.Text = "Blocked dangerous site: " + uri.Host;
                if (topLevel) BeginInvoke(() => MessageBox.Show(this, uri.Host + " is on your dangerous-site list and was blocked.", "caffero TurboFox"));
                return;
            }
            if (!topLevel || !security.HttpsOnly || uri.Scheme != "http" || uri.IsLoopback || httpAllowed.Contains(uri.Host)) return;
            e.Cancel = true;
            BeginInvoke(() =>
            {
                var answer = MessageBox.Show(this, uri.Host + " is being opened without encryption (HTTP). Others on the network can read or change it. Continue?",
                    "Not secure", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (answer != DialogResult.Yes) return;
                httpAllowed.Add(uri.Host);
                try { core.Navigate(uri.AbsoluteUri); } catch { } // the tab may have been closed
            });
        }
        core.NavigationStarting += (_, e) => CheckNavigation(e, true);
        core.FrameNavigationStarting += (_, e) => CheckNavigation(e, false);

        core.PermissionRequested += (_, e) =>
        {
            if (e.PermissionKind is not (CoreWebView2PermissionKind.Camera or CoreWebView2PermissionKind.Microphone or CoreWebView2PermissionKind.Geolocation)) return;
            e.Handled = true;
            e.SavesInProfile = false; // TurboFox keeps the decision itself
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri)) { e.State = CoreWebView2PermissionState.Deny; return; }
            var origin = uri.GetLeftPart(UriPartial.Authority);
            var key = origin + "|" + e.PermissionKind;
            if (!isPrivate && security.Permissions.TryGetValue(key, out var saved))
            {
                e.State = saved ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
                return;
            }
            var deferral = e.GetDeferral();
            BeginInvoke(() =>
            {
                try
                {
                    var allow = MessageBox.Show(this, $"{origin}\nwants to use: {e.PermissionKind}\n\nAllow?", "Permission",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
                    e.State = allow ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
                    if (!isPrivate) { security.Permissions[key] = allow; SaveSecurity(); }
                }
                finally { deferral.Complete(); }
            });
        };
    }

    // Also clears choices that WebView2 itself saved in earlier versions.
    private async Task ResetPermissionsAsync()
    {
        var profile = NormalProfile() ?? throw new InvalidOperationException("Open a normal tab first.");
        foreach (var p in await profile.GetNonDefaultPermissionSettingsAsync())
            await profile.SetPermissionStateAsync(p.PermissionKind, p.PermissionOrigin, CoreWebView2PermissionState.Default);
        security.Permissions.Clear();
        SaveSecurity();
    }

    private void ShowSecurity()
    {
        using var dlg = new Form { Text = "Security", Size = new Size(660, 540), StartPosition = FormStartPosition.CenterParent, ForeColor = Color.Black };
        Theme.Attach(dlg);
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(14), AutoScroll = true };
        dlg.Controls.Add(panel);

        var https = new CheckBox { Text = "HTTPS-only mode (ask before opening HTTP pages)", AutoSize = true, Checked = security.HttpsOnly };
        https.CheckedChanged += (_, _) => { security.HttpsOnly = https.Checked; SaveSecurity(); };
        panel.Controls.Add(https);
        panel.Controls.Add(new Label { Text = "Camera, microphone and location choices", AutoSize = true, Margin = new Padding(3, 12, 3, 3) });
        var list = new ListBox { Width = 580, Height = 200, HorizontalScrollbar = true };
        panel.Controls.Add(list);
        var keys = new List<string>();
        void Render()
        {
            keys = security.Permissions.Keys.OrderBy(k => k).ToList();
            list.Items.Clear();
            foreach (var k in keys) list.Items.Add((security.Permissions[k] ? "Allowed   " : "Blocked   ") + k.Replace("|", "   "));
        }

        void Add(string text, Func<Task> action)
        {
            var b = new Button { Text = text, AutoSize = true };
            b.Click += async (_, _) =>
            {
                try { await action(); Render(); }
                catch (Exception ex) { MessageBox.Show(dlg, ex.Message, "caffero TurboFox"); }
            };
            panel.Controls.Add(b);
        }

        Add("Forget selected choice (ask again)", () =>
        {
            if (list.SelectedIndex >= 0) { security.Permissions.Remove(keys[list.SelectedIndex]); SaveSecurity(); }
            return Task.CompletedTask;
        });
        Add("Reset all permissions", ResetPermissionsAsync);
        Add("Import dangerous-site list…", () =>
        {
            using var pick = new OpenFileDialog { Filter = "Hosts list (*.txt)|*.txt|All files|*.*" };
            if (pick.ShowDialog(dlg) == DialogResult.OK)
            {
                File.Copy(pick.FileName, DangerousFile, true);
                LoadDangerousList();
                MessageBox.Show(dlg, $"{dangerousHosts.Count} domains loaded.", "caffero TurboFox");
            }
            return Task.CompletedTask;
        });
        Add("Secure DNS setup…", () => { ShowSecureDnsHelp(); return Task.CompletedTask; });

        Render();
        dlg.ShowDialog(this);
    }
}
