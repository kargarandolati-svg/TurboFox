using Microsoft.Web.WebView2.Core;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CafferoTurboFox;

// ZIP install, site-access limits, Chromium compatibility report and suggested extensions.
public sealed partial class MainForm
{
    // Links to each project's own release page. Nothing is downloaded or installed automatically.
    private static readonly (string Name, string Url)[] Suggested =
    {
        ("uBlock Origin Lite (content blocker)", "https://github.com/uBlockOrigin/uBOL-home/releases"),
        ("Dark Reader (dark mode)", "https://github.com/darkreader/darkreader/releases"),
        ("Bitwarden (password manager)", "https://github.com/bitwarden/clients/releases")
    };

    private async Task InstallExtensionAsync(IWin32Window owner, CoreWebView2Profile profile, string folder, Dictionary<string, string> index)
    {
        var question = CheckChromiumCompatibility(folder) + "\n\n" + DescribePermissions(folder);
        if (question.Length > 1500) question = question[..1500] + "…";
        question += "\n\nAn extension can read and change pages. Install only if you trust its source. Install?";
        if (MessageBox.Show(owner, question, "Review extension", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        var target = Path.Combine(appDir, "Extensions", Guid.NewGuid().ToString("N"));
        await Task.Run(() => CopyFolder(folder, target));
        var added = await profile.AddBrowserExtensionAsync(target);
        index[added.Id] = target;
        SaveExtensionIndex(index);
    }

    private void SaveExtensionIndex(Dictionary<string, string> index)
    {
        if (!readOnlyFiles.Contains(ExtensionIndexFile)) WriteAtomic(ExtensionIndexFile, JsonSerializer.Serialize(index));
    }

    private async Task InstallFromZipAsync(IWin32Window owner, CoreWebView2Profile profile, Dictionary<string, string> index)
    {
        using var pick = new OpenFileDialog { Filter = "Chromium extension (*.zip)|*.zip" };
        if (pick.ShowDialog(owner) != DialogResult.OK) return;
        var temp = Directory.CreateTempSubdirectory("ctf-ext-").FullName;
        try
        {
            var zip = pick.FileName;
            await Task.Run(() => ZipFile.ExtractToDirectory(zip, temp));
            var folder = temp;
            if (!File.Exists(Path.Combine(folder, "manifest.json")) && Directory.GetDirectories(folder) is [var only]) folder = only;
            await InstallExtensionAsync(owner, profile, folder, index);
        }
        finally { try { Directory.Delete(temp, true); } catch { } }
    }

    private static string CheckChromiumCompatibility(string folder)
    {
        using var doc = ReadManifest(folder);
        var root = doc.RootElement;
        var notes = new List<string>();
        if (!(root.TryGetProperty("manifest_version", out var v) && v.TryGetInt32(out var n) && n == 3))
            notes.Add("Not Manifest V3: it may stop working.");
        if (root.TryGetProperty("action", out _) || root.TryGetProperty("side_panel", out _))
            notes.Add("Its button, popup or side panel will not be shown.");
        if (root.TryGetProperty("options_page", out _) || root.TryGetProperty("options_ui", out _))
            notes.Add("TurboFox has no button for its options page.");
        return notes.Count == 0 ? "Compatibility: no known problem (still needs testing)." : "Compatibility:\n• " + string.Join("\n• ", notes);
    }

    private static bool IsBroad(string pattern) => pattern is "<all_urls>" or "*://*/*" or "http://*/*" or "https://*/*";

    // Narrows a list of match patterns to the chosen domains. It never widens access.
    private static JsonArray Limit(JsonArray patterns, List<string> domains)
    {
        var result = new List<string>();
        foreach (var pattern in patterns.Select(p => p!.GetValue<string>()))
        {
            if (IsBroad(pattern))
            {
                var scheme = pattern.StartsWith("http:") ? "http" : pattern.StartsWith("https:") ? "https" : "*";
                result.AddRange(domains.Select(d => $"{scheme}://*.{d}/*"));
                continue;
            }
            var start = pattern.IndexOf("://", StringComparison.Ordinal);
            if (start < 0) continue;
            var host = pattern[(start + 3)..].Split('/')[0];
            if (host.StartsWith("*.")) host = host[2..];
            if (domains.Any(d => host == d || host.EndsWith("." + d))) result.Add(pattern);
        }
        return new JsonArray(result.Distinct().Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
    }

    private static void LimitManifest(string folder, List<string> domains)
    {
        var file = Path.Combine(folder, "manifest.json");
        var root = JsonNode.Parse(File.ReadAllText(file), null,
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!.AsObject();
        if (root["manifest_version"]?.GetValue<int>() != 3) throw new InvalidOperationException("Site limits need a Manifest V3 extension.");
        foreach (var key in new[] { "host_permissions", "optional_host_permissions" })
            if (root[key] is JsonArray list) root[key] = Limit(list, domains);
        if (root["content_scripts"] is JsonArray scripts)
        {
            for (var i = scripts.Count - 1; i >= 0; i--)
            {
                var script = scripts[i]!.AsObject();
                var matches = Limit(script["matches"]!.AsArray(), domains);
                if (matches.Count == 0) scripts.RemoveAt(i);
                else script["matches"] = matches;
            }
        }
        File.WriteAllText(file, root.ToJsonString());
    }

    private async Task LimitSitesAsync(CoreWebView2BrowserExtension extension, CoreWebView2Profile profile, Dictionary<string, string> index)
    {
        if (!index.TryGetValue(extension.Id, out var folder)) throw new InvalidOperationException("Remove this extension and add it again first.");
        var input = Ask("Allowed domains, comma separated (e.g. example.com)");
        if (string.IsNullOrEmpty(input)) return;
        var domains = input.ToLowerInvariant().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (domains.Count == 0 || domains.Any(d => !d.Contains('.') || Uri.CheckHostName(d) != UriHostNameType.Dns))
            throw new InvalidOperationException("Enter domain names only.");
        if (MessageBox.Show(this, "The extension will be reinstalled. Its own settings may be lost, and it may stop working. To undo, add the original again. Continue?",
                "Limit site access", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        var target = Path.Combine(appDir, "Extensions", Guid.NewGuid().ToString("N"));
        await Task.Run(() => CopyFolder(folder, target));
        LimitManifest(target, domains); // fails before anything is removed
        var enabled = extension.IsEnabled;
        var oldId = extension.Id;
        var added = await profile.AddBrowserExtensionAsync(target);
        if (added.Id != oldId) await extension.RemoveAsync();
        if (!enabled) await added.EnableAsync(false);
        index.Remove(oldId);
        index[added.Id] = target;
        SaveExtensionIndex(index);
    }

    private void ShowSuggestedExtensions(Form owner)
    {
        using var dlg = new ListDialog("Suggested extensions (not tested with TurboFox)", Suggested.Select(s => s.Name));
        if (dlg.ShowDialog(owner) != DialogResult.OK) return;
        var item = Suggested.FirstOrDefault(s => s.Name == dlg.SelectedValue);
        if (item.Url == null) return;
        owner.Close();
        _ = CreateTabAsync(item.Url);
    }
}
