using Microsoft.Web.WebView2.Core;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CafferoTurboFox;

// Extension manager, permission review and Firefox compatibility report.
public sealed partial class MainForm
{
    private string ExtensionIndexFile => Path.Combine(appDir, "extensions.json"); // extension id -> folder

    private Dictionary<string, string> LoadExtensionIndex() => ReadJson<Dictionary<string, string>>(ExtensionIndexFile) ?? new();

    private static JsonDocument ReadManifest(string folder)
    {
        var file = Path.Combine(folder, "manifest.json");
        if (!File.Exists(file)) throw new InvalidOperationException("manifest.json was not found.");
        return JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
    }

    private static List<string> Strings(JsonElement root, string name) =>
        root.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
            : new();

    private static string DescribePermissions(string folder)
    {
        using var doc = ReadManifest(folder);
        var root = doc.RootElement;
        var lines = new List<string>();
        void Section(string title, List<string> values)
        {
            if (values.Count > 0) lines.Add(title + ": " + string.Join(", ", values.Distinct()));
        }
        Section("Permissions", Strings(root, "permissions"));
        Section("Site access", Strings(root, "host_permissions"));
        Section("Optional", Strings(root, "optional_permissions").Concat(Strings(root, "optional_host_permissions")).ToList());
        if (root.TryGetProperty("content_scripts", out var scripts) && scripts.ValueKind == JsonValueKind.Array)
            Section("Runs scripts on", scripts.EnumerateArray().SelectMany(s => Strings(s, "matches")).ToList());
        return lines.Count == 0 ? "No permissions are declared." : string.Join("\n\n", lines);
    }

    // A static check. It can find known problems but cannot prove that an extension works.
    private static string CheckFirefoxCompatibility(string folder)
    {
        using var doc = ReadManifest(folder);
        var root = doc.RootElement;
        var blockers = new List<string>();
        var warnings = new List<string>();
        var version = root.TryGetProperty("manifest_version", out var v) && v.TryGetInt32(out var n) ? n : 0;
        if (version != 3) blockers.Add("Not Manifest V3. Edge is retiring Manifest V2.");
        if (root.TryGetProperty("background", out var bg) && bg.ValueKind == JsonValueKind.Object && !bg.TryGetProperty("service_worker", out _))
            blockers.Add("Background has no service_worker.");
        var permissions = Strings(root, "permissions");
        if (permissions.Contains("webRequestBlocking")) blockers.Add("Uses blocking webRequest.");
        foreach (var p in new[] { "contextualIdentities", "menus", "theme", "browserSettings", "dns", "captivePortal" })
            if (permissions.Contains(p)) warnings.Add("Firefox permission: " + p);
        foreach (var key in new[] { "sidebar_action", "theme", "user_scripts" })
            if (root.TryGetProperty(key, out _)) warnings.Add("Firefox-style manifest key: " + key);
        if (root.TryGetProperty("action", out _) || root.TryGetProperty("browser_action", out _) || root.TryGetProperty("page_action", out _))
            warnings.Add("Has a toolbar button or popup, which TurboFox does not show.");
        var usesBrowser = Directory.EnumerateFiles(folder, "*.js", SearchOption.AllDirectories)
            .Any(f => Regex.IsMatch(File.ReadAllText(f), @"\bbrowser\.(runtime|tabs|storage|menus|webRequest|sidebarAction)\b"));
        if (usesBrowser) warnings.Add("JavaScript refers to the browser.* API; it may need changes for Chromium.");

        var result = blockers.Count > 0 ? "Likely NOT compatible" : warnings.Count > 0 ? "May need changes" : "No known problem found (still needs testing)";
        return result + "\n\n" + string.Join("\n", blockers.Concat(warnings).Select(x => "• " + x));
    }

    private async Task CheckFirefoxPackage(IWin32Window owner)
    {
        using var pick = new OpenFileDialog { Filter = "Firefox extension (*.xpi;*.zip)|*.xpi;*.zip" };
        if (pick.ShowDialog(owner) != DialogResult.OK) return;
        var temp = Path.Combine(Path.GetTempPath(), "caffero-TurboFox-xpi-" + Guid.NewGuid().ToString("N"));
        try
        {
            var package = pick.FileName;
            var report = await Task.Run(() => { ZipFile.ExtractToDirectory(package, temp); return CheckFirefoxCompatibility(temp); });
            MessageBox.Show(owner, report, "Compatibility report");
        }
        finally { try { Directory.Delete(temp, true); } catch { } }
    }

    private void ShowExtensions()
    {
        using var dlg = new Form { Text = "Extensions", Size = new Size(760, 500), StartPosition = FormStartPosition.CenterParent, ForeColor = Color.Black };
        Theme.Attach(dlg);
        var list = new ListBox { Dock = DockStyle.Left, Width = 280 };
        var details = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 108 };
        dlg.Controls.Add(details);
        dlg.Controls.Add(list);
        dlg.Controls.Add(bar);

        var index = LoadExtensionIndex();
        var extensions = new List<CoreWebView2BrowserExtension>();
        CoreWebView2Profile Profile() => NormalProfile() ?? throw new InvalidOperationException("Open a normal tab first.");

        async Task Refresh()
        {
            extensions = (await Profile().GetBrowserExtensionsAsync()).ToList();
            list.Items.Clear();
            details.Clear();
            foreach (var x in extensions) list.Items.Add((x.IsEnabled ? "On   " : "Off  ") + x.Name);
        }

        list.SelectedIndexChanged += (_, _) =>
        {
            if (list.SelectedIndex < 0) return;
            try
            {
                details.Text = index.TryGetValue(extensions[list.SelectedIndex].Id, out var folder)
                    ? DescribePermissions(folder).Replace("\n", Environment.NewLine)
                    : "Permission details are unavailable. Remove this extension and add it again.";
            }
            catch (Exception ex) { details.Text = ex.Message; }
        };

        void Add(string text, Func<Task> action)
        {
            var b = new Button { Text = text, AutoSize = true };
            b.Click += async (_, _) =>
            {
                try { await action(); }
                catch (Exception ex) { MessageBox.Show(dlg, ex.Message, "caffero TurboFox"); }
            };
            bar.Controls.Add(b);
        }

        Add("Add extension folder…", async () =>
        {
            using var pick = new FolderBrowserDialog { Description = "Folder that contains manifest.json" };
            if (pick.ShowDialog(dlg) != DialogResult.OK) return;
            await InstallExtensionAsync(dlg, Profile(), pick.SelectedPath, index);
            await Refresh();
        });
        Add("Add from ZIP…", async () => { await InstallFromZipAsync(dlg, Profile(), index); await Refresh(); });
        Add("Limit to sites…", async () =>
        {
            if (list.SelectedIndex < 0) return;
            await LimitSitesAsync(extensions[list.SelectedIndex], Profile(), index);
            await Refresh();
        });
        Add("Suggested…", () => { ShowSuggestedExtensions(dlg); return Task.CompletedTask; });
        Add("Enable / disable", async () =>
        {
            if (list.SelectedIndex < 0) return;
            var x = extensions[list.SelectedIndex];
            await x.EnableAsync(!x.IsEnabled);
            await Refresh();
        });
        Add("Remove", async () =>
        {
            if (list.SelectedIndex < 0) return;
            var x = extensions[list.SelectedIndex];
            if (MessageBox.Show(dlg, "Remove " + x.Name + "?", "Extensions", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            await x.RemoveAsync();
            index.Remove(x.Id);
            if (!readOnlyFiles.Contains(ExtensionIndexFile)) WriteAtomic(ExtensionIndexFile, JsonSerializer.Serialize(index));
            await Refresh();
        });
        Add("Check Firefox extension…", () => CheckFirefoxPackage(dlg));

        dlg.Shown += async (_, _) => { try { await Refresh(); } catch (Exception ex) { details.Text = ex.Message; } };
        dlg.ShowDialog(this);
    }
}
