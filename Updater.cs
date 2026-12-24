using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace CafferoTurboFox;

// Update check (daily or manual). Installs only a file whose hash matches and that is signed by the same publisher.
public sealed partial class MainForm
{
    // Set at build time: -p:UpdateManifestUrl=https://…/latest.json. Empty = updates disabled.
    private static readonly string UpdateManifestUrl = typeof(MainForm).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "UpdateManifestUrl")?.Value ?? "";

    private sealed record UpdateInfo(string Version, string Url, string Sha256);
    private bool updateBusy;

    private void ScheduleUpdateCheck()
    {
        if (UpdateManifestUrl.Length == 0 || !look.AutoUpdate || DateTime.UtcNow - look.LastUpdateCheck < TimeSpan.FromDays(1)) return;
        var delay = new System.Windows.Forms.Timer { Interval = 15_000 }; // do not slow down startup
        delay.Tick += (_, _) => { delay.Dispose(); _ = CheckForUpdatesAsync(quiet: true); };
        delay.Start();
    }

    private static async Task<string?> SignerAsync(string file)
    {
        var exe = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-NonInteractive");
        info.ArgumentList.Add("-Command");
        info.ArgumentList.Add("$s = Get-AuthenticodeSignature -LiteralPath $env:CTF_FILE; if ($s.Status -eq 'Valid') { $s.SignerCertificate.Subject }");
        info.Environment["CTF_FILE"] = file;
        info.Environment.Remove("PSModulePath");
        using var process = Process.Start(info)!;
        var output = (await process.StandardOutput.ReadToEndAsync()).Trim();
        await process.WaitForExitAsync();
        return output.Length == 0 ? null : output;
    }

    // quiet: the automatic check says nothing unless a newer version exists.
    private async Task CheckForUpdatesAsync(bool quiet = false)
    {
        if (updateBusy) return;
        updateBusy = true;
        try
        {
            if (UpdateManifestUrl.Length == 0) { MessageBox.Show(this, "Updates are not configured in this build.", "caffero TurboFox"); return; }
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            var info = JsonSerializer.Deserialize<UpdateInfo>(await http.GetStringAsync(UpdateManifestUrl));
            if (info is not { Version: not null, Url: not null, Sha256: not null }) throw new InvalidOperationException("Invalid update information.");
            look.LastUpdateCheck = DateTime.UtcNow;
            SaveLook();
            var current = typeof(MainForm).Assembly.GetName().Version!;
            if (System.Version.Parse(info.Version) <= new System.Version(current.Major, current.Minor, current.Build))
            {
                if (!quiet) MessageBox.Show(this, "You have the latest version.", "caffero TurboFox");
                return;
            }
            if (!info.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("The update address is not HTTPS.");

            // An unsigned build cannot verify a download, so it only offers it for manual installation.
            var mine = await SignerAsync(Environment.ProcessPath!);
            var question = mine != null ? "Download and install it now?" : "This build is unsigned and cannot verify updates. Download it in a tab instead?";
            if (MessageBox.Show(this, $"Version {info.Version} is available. {question}", "Update", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            if (mine == null) { await CreateTabAsync(info.Url); return; }

            status.Text = "Downloading update…";
            var bytes = await http.GetByteArrayAsync(info.Url);
            if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(info.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The downloaded file does not match its checksum.");
            var file = Path.Combine(Directory.CreateTempSubdirectory("ctf-update-").FullName, "TurboFox-Setup.exe");
            await File.WriteAllBytesAsync(file, bytes);
            if (mine != await SignerAsync(file)) throw new InvalidOperationException("The update signature could not be verified. Nothing was installed.");
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
            Close();
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            if (!quiet) MessageBox.Show(this, "Update failed: " + ex.Message, "caffero TurboFox");
        }
        finally { updateBusy = false; }
    }
}
