using Microsoft.Web.WebView2.Core;
using System.Diagnostics;
using System.Text.Json;

namespace CafferoTurboFox;

// Download manager: progress, speed, pause/resume, file actions and Microsoft Defender scan.
public sealed partial class MainForm
{
    private sealed class DownloadItem
    {
        public string Path { get; set; } = "";
        public string Url { get; set; } = "";
        public string State { get; set; } = "Downloading";
        public string Scan { get; set; } = "Not scanned";
        public long Received { get; set; }
        public long Total { get; set; }
        public bool Private;
        public CoreWebView2DownloadOperation? Operation; // only while this session is running
        public TabPage? Owner;
        public double Speed;
        public long LastReceived;
        public DateTime LastSample = DateTime.UtcNow;
        public bool Active => Operation != null && State is "Downloading" or "Paused";
    }

    private readonly List<DownloadItem> downloads = new();
    private Form? downloadsWindow;
    private string DownloadsFile => System.IO.Path.Combine(appDir, "downloads.json");

    private void LoadDownloads()
    {
        downloads.AddRange(ReadJson<List<DownloadItem>>(DownloadsFile) ?? new());
        foreach (var d in downloads)
            if (d.State is "Downloading" or "Paused") d.State = "Interrupted";
    }

    private void SaveDownloads() =>
        QueueWrite(DownloadsFile, () => JsonSerializer.Serialize(downloads.Where(d => !d.Private).Take(200).ToList()));

    private void TrackDownload(CoreWebView2DownloadStartingEventArgs e, TabPage page, bool isPrivate)
    {
        e.Handled = true; // use our window instead of the default popup
        var op = e.DownloadOperation;
        var previous = downloads.FirstOrDefault(d => d.Url == op.Uri && d.State == "Completed" && File.Exists(d.Path));
        if (smart.OrganizeDownloads)
        {
            try
            {
                var folder = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(e.ResultFilePath)!, Smart.Category(e.ResultFilePath));
                Directory.CreateDirectory(folder);
                e.ResultFilePath = Smart.UniquePath(System.IO.Path.Combine(folder, System.IO.Path.GetFileName(e.ResultFilePath)), File.Exists);
            }
            catch (Exception ex) { Program.Log(ex); } // keep the normal location
        }
        var item = new DownloadItem { Path = e.ResultFilePath, Url = op.Uri, Operation = op, Owner = page, Private = isPrivate };
        downloads.Insert(0, item);
        void Update()
        {
            item.Received = Convert.ToInt64((object)op.BytesReceived);
            item.Total = Convert.ToInt64((object?)op.TotalBytesToReceive ?? 0L);
        }
        op.BytesReceivedChanged += (_, _) => Update();
        op.StateChanged += (_, _) =>
        {
            Update();
            if (op.State == CoreWebView2DownloadState.Completed) { item.State = "Completed"; _ = ScanAsync(item); }
            else if (op.State == CoreWebView2DownloadState.Interrupted)
                item.State = item.State == "Paused" && op.CanResume ? "Paused"
                    : op.InterruptReason == CoreWebView2DownloadInterruptReason.UserCanceled ? "Canceled"
                    : "Interrupted: " + op.InterruptReason;
            else item.State = "Downloading";
            SaveDownloads();
        };
        Update();
        SaveDownloads();
        if (previous == null) { BeginInvoke(ShowDownloads); return; }
        // Ask after the event has returned; the download waits for the answer.
        var deferral = e.GetDeferral();
        BeginInvoke(() =>
        {
            try
            {
                if (MessageBox.Show(this, "You already downloaded this:\n" + previous.Path + "\n\nDownload it again?", "Downloads",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                {
                    e.Cancel = true;
                    downloads.Remove(item);
                    SaveDownloads();
                }
            }
            finally { deferral.Complete(); }
            ShowDownloads();
        });
    }

    private async Task ScanAsync(DownloadItem item)
    {
        var scanner = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender", "MpCmdRun.exe");
        try
        {
            if (!File.Exists(item.Path)) item.Scan = "File missing";
            else if (!File.Exists(scanner)) item.Scan = "Scanner not found";
            else
            {
                item.Scan = "Scanning…";
                var info = new ProcessStartInfo(scanner) { UseShellExecute = false, CreateNoWindow = true };
                foreach (var a in new[] { "-Scan", "-ScanType", "3", "-File", item.Path }) info.ArgumentList.Add(a);
                using var process = Process.Start(info)!;
                await process.WaitForExitAsync();
                item.Scan = !File.Exists(item.Path) ? "Removed by security software"
                    : process.ExitCode == 0 ? "No threat found" : "Threat found or scan failed";
            }
        }
        catch { item.Scan = "Scan failed"; }
        SaveDownloads();
    }

    private bool ConfirmStopDownloads(TabPage? page)
    {
        var running = downloads.Any(d => d.Active && (page == null || d.Owner == page));
        return !running || MessageBox.Show(this, "A download is still running and may be stopped. Close anyway?",
            "caffero TurboFox", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;
    }

    private static string FormatSize(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.00} GB"
        : bytes >= 1L << 20 ? $"{bytes / (double)(1L << 20):0.0} MB" : $"{bytes / 1024.0:0} KB";

    private void ShowDownloads()
    {
        if (downloadsWindow is { IsDisposed: false }) { downloadsWindow.Activate(); return; }
        var window = new Form { Text = "Downloads", Size = new Size(940, 460), StartPosition = FormStartPosition.CenterParent };
        Theme.Attach(window);
        downloadsWindow = window;
        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false };
        foreach (var (name, width) in new[] { ("File", 260), ("Progress", 190), ("Speed", 90), ("Status", 160), ("Scan", 190) })
            list.Columns.Add(name, width);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 76 };
        var search = new TextBox { Dock = DockStyle.Top, PlaceholderText = "Search by name, address or type (Images, Documents, …)" };
        window.Controls.Add(list);
        window.Controls.Add(bar);
        window.Controls.Add(search);
        bool Matches(DownloadItem d) => Smart.Normalize(System.IO.Path.GetFileName(d.Path) + " " + d.Url + " " + Smart.Category(d.Path))
            .Contains(Smart.Normalize(search.Text.Trim()));

        DownloadItem? Selected() => list.SelectedItems.Count > 0 ? (DownloadItem)list.SelectedItems[0].Tag! : null;

        void Render()
        {
            var shown = downloads.Where(Matches).ToList();
            foreach (var d in shown)
            {
                var seconds = (DateTime.UtcNow - d.LastSample).TotalSeconds;
                if (seconds >= 0.8)
                {
                    d.Speed = d.State == "Downloading" ? Math.Max(0, d.Received - d.LastReceived) / seconds : 0;
                    d.LastReceived = d.Received;
                    d.LastSample = DateTime.UtcNow;
                }
                var row = list.Items.Cast<ListViewItem>().FirstOrDefault(r => r.Tag == d);
                if (row == null)
                {
                    row = new ListViewItem(new[] { "", "", "", "", "" }) { Tag = d };
                    list.Items.Add(row);
                }
                var cells = new[]
                {
                    System.IO.Path.GetFileName(d.Path),
                    d.Total > 0 ? $"{d.Received * 100 / d.Total}%  ({FormatSize(d.Received)} / {FormatSize(d.Total)})" : FormatSize(d.Received),
                    d.Speed > 0 ? FormatSize((long)d.Speed) + "/s" : "",
                    d.State,
                    d.Scan
                };
                for (var i = 0; i < cells.Length; i++)
                    if (row.SubItems[i].Text != cells[i]) row.SubItems[i].Text = cells[i];
            }
            foreach (var row in list.Items.Cast<ListViewItem>().Where(r => !shown.Contains((DownloadItem)r.Tag!)).ToList())
                row.Remove();
        }

        void Add(string text, Action<DownloadItem> action)
        {
            var b = new Button { Text = text, AutoSize = true };
            b.Click += (_, _) =>
            {
                var d = Selected();
                if (d == null) return;
                try { action(d); SaveDownloads(); Render(); }
                catch (Exception ex) { MessageBox.Show(window, ex.Message, "caffero TurboFox"); }
            };
            bar.Controls.Add(b);
        }

        Add("Pause", d => { if (d.State == "Downloading" && d.Operation != null) { d.State = "Paused"; d.Operation.Pause(); } });
        Add("Resume", d =>
        {
            if (d.Operation == null || !d.Operation.CanResume) throw new InvalidOperationException("This download cannot be resumed. Start it again from the site.");
            d.State = "Downloading";
            d.Operation.Resume();
        });
        Add("Cancel", d => { if (d.Active) { d.Operation!.Cancel(); d.State = "Canceled"; } });
        Add("Open file", d =>
        {
            if (d.State != "Completed" || !File.Exists(d.Path)) throw new InvalidOperationException("The completed file is not available.");
            var risk = Smart.Risk(d.Path);
            if ((risk != null || d.Scan != "No threat found") && MessageBox.Show(window, (risk != null ? risk + "\n" : "") + "Scan result: " + d.Scan + ". Open anyway?", "Warning",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            Process.Start(new ProcessStartInfo(d.Path) { UseShellExecute = true });
        });
        Add("Show in folder", d =>
        {
            if (!File.Exists(d.Path)) throw new InvalidOperationException("The file is not there.");
            Process.Start("explorer.exe", "/select,\"" + d.Path + "\"");
        });
        Add("Scan", d => { if (d.State == "Completed") _ = ScanAsync(d); });
        Add("Delete file", d =>
        {
            if (d.Active) throw new InvalidOperationException("Cancel the download first.");
            if (MessageBox.Show(window, "Permanently delete " + System.IO.Path.GetFileName(d.Path) + "?", "Delete",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            if (File.Exists(d.Path)) File.Delete(d.Path);
            downloads.Remove(d);
        });
        Add("Download again", d =>
        {
            if (!d.Url.StartsWith("http://") && !d.Url.StartsWith("https://")) throw new InvalidOperationException("The address of this download is not available.");
            _ = CreateTabAsync(d.Url, d.Private ? (d.Owner?.Tag as TabInfo)?.PrivateProfile ?? NewPrivateProfile() : null);
        });
        Add("Copy SHA-256", d =>
        {
            if (d.State != "Completed" || !File.Exists(d.Path)) throw new InvalidOperationException("The completed file is not available.");
            using var stream = File.OpenRead(d.Path);
            Clipboard.SetText(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)));
        });
        Add("Remove from list", d =>
        {
            if (d.Active) throw new InvalidOperationException("Cancel the download first.");
            downloads.Remove(d);
        });

        search.TextChanged += (_, _) => Render();
        var timer = new System.Windows.Forms.Timer { Interval = 1000 };
        timer.Tick += (_, _) => Render();
        window.FormClosed += (_, _) => timer.Dispose();
        Render();
        timer.Start();
        window.Show(this);
    }
}
