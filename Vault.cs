using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace CafferoTurboFox;

// Password vault (encrypted with Windows DPAPI for the current user) and secure DNS help.
public sealed partial class MainForm
{
    private sealed record Login(string Site, string User, string Password);
    private string VaultFile => Path.Combine(appDir, "vault.bin");

    private List<Login> LoadVault()
    {
        // Errors are thrown on purpose: an unreadable vault must never be replaced by an empty one.
        if (!File.Exists(VaultFile)) return new();
        var plain = ProtectedData.Unprotect(File.ReadAllBytes(VaultFile), null, DataProtectionScope.CurrentUser);
        return JsonSerializer.Deserialize<List<Login>>(plain) ?? new();
    }

    private void SaveVault(List<Login> logins)
    {
        var data = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(logins), null, DataProtectionScope.CurrentUser);
        var temp = VaultFile + ".tmp";
        File.WriteAllBytes(temp, data);
        File.Move(temp, VaultFile, true);
    }

    private static string GeneratePassword(int length = 20)
    {
        const string chars = "abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789!@#$%*-_";
        return new string(Enumerable.Range(0, length).Select(_ => chars[RandomNumberGenerator.GetInt32(chars.Length)]).ToArray());
    }

    private static void CopySecret(string secret)
    {
        var data = new DataObject();
        data.SetText(secret);
        // Ask Windows to keep it out of clipboard history and cloud sync.
        data.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[4]));
        Clipboard.SetDataObject(data, true);
        var timer = new System.Windows.Forms.Timer { Interval = 30000 };
        timer.Tick += (_, _) =>
        {
            timer.Dispose();
            try { if (Clipboard.GetText() == secret) Clipboard.Clear(); } catch { }
        };
        timer.Start();
    }

    // Fills only when the open page is HTTPS and its host is exactly the saved one.
    private async Task FillAsync(Login login)
    {
        var source = Current?.Source;
        if (Current?.CoreWebView2 == null || source == null || source.Scheme != "https" ||
            !source.Host.Equals(login.Site, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Open https://" + login.Site + " in the current tab first.");
        var args = JsonSerializer.Serialize(new { host = source.Host, user = login.User, password = login.Password });
        var script = """
            ((a) => {
              if (location.protocol !== 'https:' || location.hostname !== a.host) return false;
              const pass = [...document.querySelectorAll('input[type=password]')].find(i => i.offsetParent !== null);
              if (!pass) return false;
              const set = (el, v) => {
                Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(el, v);
                el.dispatchEvent(new Event('input', { bubbles: true }));
                el.dispatchEvent(new Event('change', { bubbles: true }));
              };
              const inputs = [...(pass.form || document).querySelectorAll('input')];
              const user = inputs.slice(0, inputs.indexOf(pass)).reverse()
                .find(i => ['text', 'email', 'tel'].includes(i.type) && i.offsetParent !== null);
              if (user) set(user, a.user);
              set(pass, a.password);
              return true;
            })
            """ + "(" + args + ")";
        var result = await Current.CoreWebView2.ExecuteScriptAsync(script);
        if (result != "true") throw new InvalidOperationException("No visible password field was found.");
    }

    private void ShowVault()
    {
        List<Login> logins;
        try { logins = LoadVault(); }
        catch (Exception ex) { MessageBox.Show(this, "The vault could not be opened and was left unchanged.\n\n" + ex.Message, "caffero TurboFox"); return; }

        using var dlg = new Form { Text = "Passwords", Size = new Size(640, 520), StartPosition = FormStartPosition.CenterParent, ForeColor = Color.Black };
        Theme.Attach(dlg);
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(14), AutoScroll = true };
        dlg.Controls.Add(panel);

        TextBox Field(string label, string value = "")
        {
            panel.Controls.Add(new Label { Text = label, AutoSize = true });
            var box = new TextBox { Width = 560, Text = value };
            panel.Controls.Add(box);
            return box;
        }

        var list = new ListBox { Width = 560, Height = 150 };
        panel.Controls.Add(list);
        var site = Field("Site (host name)", Current?.Source?.Host ?? "");
        var user = Field("User name");
        var password = Field("Password");
        password.UseSystemPasswordChar = true;

        void Refresh()
        {
            list.Items.Clear();
            foreach (var l in logins) list.Items.Add(l.Site + "  —  " + l.User);
        }
        Login Selected() => list.SelectedIndex >= 0 ? logins[list.SelectedIndex] : throw new InvalidOperationException("Select a login first.");

        list.SelectedIndexChanged += (_, _) =>
        {
            if (list.SelectedIndex < 0) return;
            var l = logins[list.SelectedIndex];
            site.Text = l.Site; user.Text = l.User; password.Text = l.Password;
        };

        void Add(string text, Func<Task> action)
        {
            var b = new Button { Text = text, AutoSize = true };
            b.Click += async (_, _) =>
            {
                try { await action(); }
                catch (Exception ex) { MessageBox.Show(dlg, ex.Message, "caffero TurboFox"); }
            };
            panel.Controls.Add(b);
        }

        Add("Generate strong password", () => { password.Text = GeneratePassword(); return Task.CompletedTask; });
        Add("Save", () =>
        {
            var host = site.Text.Trim().ToLowerInvariant();
            if (Uri.TryCreate(host, UriKind.Absolute, out var u) && u.Host != "") host = u.Host;
            if (host == "" || password.Text == "") throw new InvalidOperationException("Site and password are required.");
            var updated = logins.Where(l => !(l.Site == host && l.User == user.Text)).Append(new Login(host, user.Text, password.Text)).OrderBy(l => l.Site).ToList();
            SaveVault(updated);
            logins = updated;
            Refresh();
            return Task.CompletedTask;
        });
        Add("Fill on current page", async () => { await FillAsync(Selected()); dlg.Close(); });
        Add("Copy password (cleared after 30 s)", () => { CopySecret(Selected().Password); return Task.CompletedTask; });
        Add("Delete", () =>
        {
            var login = Selected();
            if (MessageBox.Show(dlg, "Delete the login for " + login.Site + "?", "Delete", MessageBoxButtons.YesNo) == DialogResult.Yes)
            {
                var updated = logins.Where(l => l != login).ToList();
                SaveVault(updated);
                logins = updated;
                Refresh();
            }
            return Task.CompletedTask;
        });

        Refresh();
        dlg.ShowDialog(this);
    }

    private void ShowSecureDnsHelp()
    {
        const string text = "Secure DNS (DNS over HTTPS) is set in Windows 11 and applies to the whole computer.\n\n" +
            "Settings > Network & internet > Wi-Fi or Ethernet > hardware properties > DNS server assignment > Edit > Manual > IPv4, " +
            "enter one pair and turn on DNS over HTTPS:\n\n" +
            "Quad9 (blocks known malicious domains): 9.9.9.9 and 149.112.112.112\n" +
            "Cloudflare (blocks malware): 1.1.1.2 and 1.0.0.2\n\n" +
            "To check it, open https://one.one.one.one/help (reports DoH for Cloudflare only).\n\n" +
            "Open Windows network settings now?";
        if (MessageBox.Show(this, text, "Secure DNS", MessageBoxButtons.YesNo) == DialogResult.Yes)
            Process.Start(new ProcessStartInfo("ms-settings:network") { UseShellExecute = true });
    }
}
