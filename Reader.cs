using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System.Net;
using System.Text.Json;

namespace CafferoTurboFox;

// Reading view (Mozilla Readability) and page translation.
public sealed partial class MainForm
{
    private sealed record Article(string? Title, string? Byline, string? Content, string? Text, string? Dir);

    private static readonly Lazy<string> Readability = new(() =>
    {
        using var stream = typeof(MainForm).Assembly.GetManifestResourceStream("Readability.js")
            ?? throw new InvalidOperationException("The reading component is missing from this build.");
        return new StreamReader(stream).ReadToEnd();
    });

    // Works on a copy of the page, so the page itself is not changed.
    private async Task<Article> ReadArticleAsync()
    {
        var core = Current?.CoreWebView2;
        if (core == null || Current?.Source?.Scheme is not ("http" or "https") || Ui.IsStart(Current.Source.ToString()))
            throw new InvalidOperationException("Open a web page first.");
        var json = await core.ExecuteScriptAsync("(() => {" + Readability.Value + """
            ;
            let a = null;
            try { a = new Readability(document.cloneNode(true)).parse(); } catch {}
            return { Title: a?.title || document.title, Byline: a?.byline, Content: a?.content,
                     Text: (a?.textContent || document.body?.innerText || '').replace(/\n\s*\n+/g, '\n\n').trim(), Dir: a?.dir };
            })()
            """);
        var article = JsonSerializer.Deserialize<Article>(json);
        if (string.IsNullOrWhiteSpace(article?.Text)) throw new InvalidOperationException("No readable text was found on this page.");
        return article;
    }

    private static string TextToHtml(string text) => "<div style=\"white-space:pre-wrap\" dir=\"auto\">" + WebUtility.HtmlEncode(text) + "</div>";

    private string ReaderHtml(string title, string? byline, string body, string? dir)
    {
        var (back, fore) = smart.ReaderTheme switch
        {
            "Dark" => ("#181a20", "#e4e4e4"),
            "Sepia" => ("#f4ecd8", "#46392b"),
            _ => ("#ffffff", "#1c1c1c")
        };
        // No scripts, frames or forms; only images and media over HTTPS.
        return $$"""
            <!doctype html><html><head><meta charset="utf-8">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src https: data:; media-src https:; style-src 'unsafe-inline'; form-action 'none'; base-uri 'none'">
            <style>
            body { background: {{back}}; color: {{fore}}; font: {{smart.ReaderFontSize}}px/1.85 Georgia, Tahoma, serif; margin: 0 auto; padding: 24px; max-width: {{smart.ReaderWidth}}px; overflow-wrap: break-word }
            img, video, table { max-width: 100%; height: auto } pre { overflow-x: auto } a { color: inherit }
            </style></head><body dir="{{(dir == "rtl" ? "rtl" : "auto")}}">
            <h1 dir="auto">{{WebUtility.HtmlEncode(title)}}</h1><p dir="auto"><em>{{WebUtility.HtmlEncode(byline ?? "")}}</em></p>
            {{body}}</body></html>
            """;
    }

    // A separate window with its own engine view, in the same profile as the tab (InPrivate stays InPrivate).
    private async Task ShowTextWindowAsync(string title, string? byline, string body, string? dir, string? copyText)
    {
        var privateProfile = (tabs.SelectedTab?.Tag as TabInfo)?.PrivateProfile;
        var window = new Form { Text = (privateProfile != null ? "Private · " : "") + title, Size = new Size(900, 750), StartPosition = FormStartPosition.CenterParent };
        Theme.Attach(window);
        var view = new WebView2 { Dock = DockStyle.Fill };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38 };
        window.Controls.Add(view);
        window.Controls.Add(bar);
        window.FormClosed += (_, _) => view.Dispose();

        void Render()
        {
            var html = ReaderHtml(title, byline, body, dir);
            if (html.Length > 600_000) html = ReaderHtml(title, byline, TextToHtml("This page is too long for the reading view."), dir);
            view.CoreWebView2?.NavigateToString(html);
        }
        void Add(string text, Action action)
        {
            var b = new Button { Text = text, AutoSize = true };
            b.Click += (_, _) => { action(); SaveSmart(); Render(); };
            bar.Controls.Add(b);
        }
        Add("A−", () => smart.ReaderFontSize = Math.Max(13, smart.ReaderFontSize - 2));
        Add("A+", () => smart.ReaderFontSize = Math.Min(33, smart.ReaderFontSize + 2));
        Add("Theme", () => smart.ReaderTheme = smart.ReaderTheme == "Light" ? "Sepia" : smart.ReaderTheme == "Sepia" ? "Dark" : "Light");
        Add("Width", () => smart.ReaderWidth = smart.ReaderWidth >= 960 ? 560 : smart.ReaderWidth + 200);
        if (copyText != null) Add("Copy text", () => Clipboard.SetText(copyText));

        window.Show(this);
        var env = await GetEnvironmentAsync();
        if (window.IsDisposed) return;
        CoreWebView2ControllerOptions? options = null;
        if (privateProfile != null)
        {
            options = env.CreateCoreWebView2ControllerOptions();
            options.ProfileName = privateProfile;
            options.IsInPrivateModeEnabled = true;
        }
        await view.EnsureCoreWebView2Async(env, options);
        if (window.IsDisposed) return;
        var core = view.CoreWebView2;
        core.Settings.IsScriptEnabled = false;
        void Open(string url)
        {
            if (url.StartsWith("https://") || url.StartsWith("http://")) _ = CreateTabAsync(url, privateProfile);
        }
        core.NavigationStarting += (_, e) =>
        {
            if (e.Uri.StartsWith("data:")) return; // our own document
            e.Cancel = true;
            if (e.IsUserInitiated) BeginInvoke(() => Open(e.Uri));
        };
        core.NewWindowRequested += (_, e) => { e.Handled = true; if (e.IsUserInitiated) BeginInvoke(() => Open(e.Uri)); };
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (adBlock && Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var u) && IsBlockedHost(u.Host))
                e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Blocked", "");
        };
        Render();
    }

    private async Task ShowReaderAsync()
    {
        var a = await ReadArticleAsync();
        await ShowTextWindowAsync(a.Title ?? "Reading view", a.Byline, a.Content ?? TextToHtml(a.Text!), a.Dir, a.Text);
    }

    // Google fetches the page itself, so this only suits public pages.
    private void TranslateWithGoogle()
    {
        var url = Current?.Source;
        if (url?.Scheme is not ("http" or "https") || Ui.IsStart(url.ToString())) throw new InvalidOperationException("Open a web page first.");
        if (url.IsLoopback || !url.Host.Contains('.')) throw new InvalidOperationException("Google cannot reach a local address.");
        if (MessageBox.Show(this, "The page address will be sent to Google Translate. Pages that need sign-in will not work. Continue?",
                "Translate", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        var target = "https://translate.google.com/translate?sl=auto&tl=" + Uri.EscapeDataString(smart.Language) + "&u=" + Uri.EscapeDataString(url.AbsoluteUri);
        _ = CreateTabAsync(target, (tabs.SelectedTab?.Tag as TabInfo)?.PrivateProfile);
    }
}
