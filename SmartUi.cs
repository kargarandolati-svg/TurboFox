using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CafferoTurboFox;

// Smart menu, its settings and the address bar suggestions.
public sealed partial class MainForm
{
    private sealed class SmartSettings
    {
        public string SearchEngine { get; set; } = "Google";
        public string Language { get; set; } = "fa";
        public bool OrganizeDownloads { get; set; }
        public string Provider { get; set; } = "anthropic";
        public string Endpoint { get; set; } = "https://api.anthropic.com/v1";
        public string Model { get; set; } = "claude-haiku-5-5";
        public string Key { get; set; } = "";     // encrypted with Windows DPAPI
        public string KeyHost { get; set; } = "";
        public int ReaderFontSize { get; set; } = 19;
        public int ReaderWidth { get; set; } = 760;
        public string ReaderTheme { get; set; } = "Light";
    }

    private static string searchEngine = "Google";
    private SmartSettings smart = new();
    private readonly ListBox suggestions = new() { Visible = false, IntegralHeight = false, Font = new Font("Segoe UI", 10), HorizontalScrollbar = true };
    private List<Smart.Suggestion> suggested = new();
    private string SmartFile => Path.Combine(appDir, "smart.json");

    private void SaveSmart() => QueueWrite(SmartFile, () => JsonSerializer.Serialize(smart));

    private void StartSmartFeatures()
    {
        smart = ReadJson<SmartSettings>(SmartFile) ?? new();
        searchEngine = smart.SearchEngine;
        Controls.Add(suggestions);
        address.TextChanged += (_, _) => { if (address.Focused && address.Modified) ShowSuggestions(); };
        address.Leave += (_, _) => BeginInvoke(() => { if (!suggestions.Focused) suggestions.Hide(); });
        suggestions.Leave += (_, _) => suggestions.Hide();
        suggestions.MouseClick += (_, e) => OpenSuggestion(suggestions.IndexFromPoint(e.Location));
        tabs.SelectedIndexChanged += (_, _) => suggestions.Hide();
    }

    private void ShowSuggestions()
    {
        suggested = Smart.Suggest(address.Text, history.Select(h => (h.Title, h.Url, h.VisitedAt)), bookmarks, DateTime.Now);
        if (suggested.Count == 0) { suggestions.Hide(); return; }
        suggestions.BeginUpdate();
        suggestions.Items.Clear();
        foreach (var s in suggested) suggestions.Items.Add(s.Title.Length > 0 ? s.Title + "  —  " + s.Url : s.Url);
        suggestions.EndUpdate();
        var at = PointToClient(address.PointToScreen(new Point(0, address.Height + 6)));
        suggestions.SetBounds(at.X, at.Y, address.Width, suggestions.ItemHeight * suggested.Count + 24);
        suggestions.Show();
        suggestions.BringToFront();
    }

    private void OpenSuggestion(int index)
    {
        if (index < 0 || index >= suggested.Count) return;
        suggestions.Hide();
        Navigate(suggested[index].Url);
    }

    // Up and Down choose a suggestion; Enter without a choice uses the typed text.
    private bool HandleSuggestionKey(KeyEventArgs e)
    {
        if (!suggestions.Visible) return false;
        var i = suggestions.SelectedIndex;
        if (e.KeyCode == Keys.Down) suggestions.SelectedIndex = Math.Min(suggestions.Items.Count - 1, i + 1);
        else if (e.KeyCode == Keys.Up) suggestions.SelectedIndex = Math.Max(-1, i - 1);
        else if (e.KeyCode == Keys.Escape) suggestions.Hide();
        else if (e.KeyCode == Keys.Enter && i >= 0) OpenSuggestion(i);
        else { if (e.KeyCode == Keys.Enter) suggestions.Hide(); return false; }
        e.SuppressKeyPress = true;
        return true;
    }

    private async void RunSmart(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex)
        {
            status.Text = "Ready";
            MessageBox.Show(this, ex.Message, "caffero TurboFox");
        }
    }

    private ToolStripMenuItem BuildSmartMenu()
    {
        var menu = new ToolStripMenuItem("Smart");
        void Add(string text, Func<Task> action) => menu.DropDownItems.Add(text, null, (_, _) => RunSmart(action));
        Add("Reading view (F9)", ShowReaderAsync);
        Add("Translate page with Google", () => { TranslateWithGoogle(); return Task.CompletedTask; });
        Add("Translate article with AI", () => RunAiAsync(translate: true));
        Add("Summarize page with AI", () => RunAiAsync(translate: false));
        Add("Smart settings…", () => { ShowSmartSettings(); return Task.CompletedTask; });
        return menu;
    }

    private void ShowSmartSettings()
    {
        using var dlg = new Form { Text = "Smart settings", ClientSize = new Size(520, 560), StartPosition = FormStartPosition.CenterParent, ForeColor = Color.Black };
        Theme.Attach(dlg);
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(14), AutoScroll = true };
        dlg.Controls.Add(panel);
        T Field<T>(string label, T control) where T : Control
        {
            panel.Controls.Add(new Label { Text = label, AutoSize = true });
            control.Width = 470;
            panel.Controls.Add(control);
            return control;
        }
        var engine = Field("Search engine", new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList });
        engine.Items.AddRange(Smart.Engines);
        engine.SelectedIndex = Math.Max(0, Array.IndexOf(Smart.Engines, smart.SearchEngine));
        panel.Controls.Add(new Label { Text = "Address bar shortcuts: g, d, b, w (Wikipedia), yt, gh", AutoSize = true });
        var language = Field("Translate and summarize into (language code, e.g. fa, en, de)", new TextBox { Text = smart.Language });
        var organize = new CheckBox { Text = "Sort new downloads into folders by type", AutoSize = true, Checked = smart.OrganizeDownloads };
        panel.Controls.Add(organize);
        var provider = Field("AI service", new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList });
        provider.Items.AddRange(new object[] { "Claude (Anthropic)", "OpenAI-compatible (including a local server)" });
        provider.SelectedIndex = smart.Provider == "anthropic" ? 0 : 1;
        var endpoint = Field("Service address", new TextBox { Text = smart.Endpoint });
        var model = Field("Model", new TextBox { Text = smart.Model });
        var key = Field("API key (leave empty to keep the saved one)", new TextBox { UseSystemPasswordChar = true });
        provider.SelectedIndexChanged += (_, _) =>
        {
            var claude = provider.SelectedIndex == 0;
            endpoint.Text = claude ? "https://api.anthropic.com/v1" : "http://localhost:11434/v1";
            model.Text = claude ? "claude-haiku-5-5" : "";
        };
        var forget = new CheckBox { Text = "Delete the saved key", AutoSize = true };
        panel.Controls.Add(forget);
        panel.Controls.Add(new Button { Text = "Save", AutoSize = true, DialogResult = DialogResult.OK });
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        smart.SearchEngine = searchEngine = Smart.Engines[engine.SelectedIndex];
        smart.Language = language.Text.Trim() is { Length: > 0 } code ? code : "fa";
        smart.OrganizeDownloads = organize.Checked;
        smart.Provider = provider.SelectedIndex == 0 ? "anthropic" : "openai";
        smart.Endpoint = endpoint.Text.Trim();
        smart.Model = model.Text.Trim();
        if (forget.Checked) smart.Key = smart.KeyHost = "";
        else if (key.Text.Length > 0)
        {
            smart.KeyHost = AiEndpoint().Authority;
            smart.Key = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Text.Trim()), null, DataProtectionScope.CurrentUser));
        }
        SaveSmart();
    }
}
