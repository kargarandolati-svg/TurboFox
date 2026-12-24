using System.Net;

namespace CafferoTurboFox;

// Appearance data without WinForms: toolbar items and the start page.
internal static class Ui
{
    internal const string StartUrl = "https://start.turbofox.invalid/"; // ".invalid" never exists on the internet

    internal static bool IsStart(string? url) => url?.StartsWith(StartUrl, StringComparison.OrdinalIgnoreCase) == true;

    internal static readonly (string Id, string Name, string Icon)[] Tools =
    {
        ("back", "Back", "\uE72B"), ("forward", "Forward", "\uE72A"), ("reload", "Reload", "\uE72C"), ("home", "Start page", "\uE80F"),
        ("address", "Address bar", ""), ("bookmark", "Bookmark this page", "\uE734"), ("newtab", "New tab", "\uE710"),
        ("private", "New private tab", "\uE72E"), ("bookmarks", "Bookmarks", "\uE8A4"), ("history", "History", "\uE81C"),
        ("downloads", "Downloads", "\uE896"), ("reader", "Reading view", "\uE736"), ("theme", "Change theme", "\uE793")
    };

    internal static List<string> DefaultToolbar() => new() { "back", "forward", "reload", "home", "address", "bookmark", "reader", "downloads", "private" };

    // Drops unknown and repeated items; the address bar can be moved but not removed.
    internal static List<string> CleanToolbar(IEnumerable<string>? ids)
    {
        var result = (ids ?? DefaultToolbar()).Where(id => Tools.Any(t => t.Id == id)).Distinct().ToList();
        if (!result.Contains("address")) result.Insert(Math.Min(4, result.Count), "address");
        return result;
    }

    internal sealed record Tile(string Title, string Url);

    internal static List<Tile> DefaultTiles() => new()
    {
        new("Google", "https://www.google.com/"), new("Wikipedia", "https://fa.wikipedia.org/"),
        new("YouTube", "https://www.youtube.com/"), new("GitHub", "https://github.com/")
    };

    // One tile per line: "Title | address". Only web addresses are kept.
    internal static List<Tile> ParseTiles(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(line =>
        {
            var bar = line.LastIndexOf('|');
            var address = (bar < 0 ? line : line[(bar + 1)..]).Trim();
            if (!address.Contains("://")) address = "https://" + address;
            if (!Uri.TryCreate(address, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || !u.Host.Contains('.')) return null;
            var title = bar > 0 ? line[..bar].Trim() : "";
            return new Tile(title.Length > 0 ? title : u.Host, u.AbsoluteUri);
        }).OfType<Tile>().Take(12).ToList();

    internal static string StartPage(string greeting, IEnumerable<Tile> tiles, IEnumerable<Tile> recent, bool dusk, bool animate)
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        var links = string.Concat(tiles.Select(t =>
            $"<a class=\"tile\" href=\"{E(t.Url)}\"><b aria-hidden=\"true\">{E(System.Globalization.StringInfo.GetNextTextElement(t.Title).ToUpperInvariant())}</b><span dir=\"auto\">{E(t.Title)}</span></a>"));
        var rows = string.Concat(recent.Select(t => $"<li><a href=\"{E(t.Url)}\" dir=\"auto\">{E(t.Title)}</a></li>"));
        return $$"""
            <!doctype html><html lang="en"><head><meta charset="utf-8"><title>New tab</title>
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; form-action {{StartUrl}}">
            <style>
            :root { color-scheme: light dark; --bg: #f6f7fa; --sky: #dfe6f7; --card: #fff; --ink: #1b1f30; --soft: #5b6178; --line: #d5d9e5; --fox: #b35409; --on: #fff; --tip: #1b1f30 }
            @media (prefers-color-scheme: dark) { :root { --bg: #161929; --sky: #2a2f52; --card: #22263b; --ink: #eef0f7; --soft: #a8aec6; --line: #343a57; --fox: #f28c28; --on: #161929; --tip: #fff } }
            * { box-sizing: border-box } body { margin: 0; min-height: 100vh; color: var(--ink); background: var(--bg); font: 15px/1.5 "Segoe UI Variable Text", "Segoe UI", Tahoma, sans-serif }
            body.dusk { background: linear-gradient(var(--sky), var(--bg) 60%) no-repeat var(--bg) }
            main { max-width: 640px; margin: 0 auto; padding: 14vh 20px 40px }
            h1 { font: 600 34px/1.2 "Segoe UI Variable Display", "Segoe UI", sans-serif; margin: 0 }
            svg { display: block; width: 220px; height: 26px; margin: 4px 0 18px } path { fill: none; stroke-linecap: round; stroke-width: 6 }
            form { display: flex; gap: 8px } input { flex: 1; min-width: 0; padding: 14px 18px; border-radius: 28px; border: 1px solid var(--line); background: var(--card); color: var(--ink); font: inherit; font-size: 16px }
            button { border: 0; border-radius: 28px; padding: 0 24px; background: var(--fox); color: var(--on); font: 600 15px "Segoe UI", sans-serif; cursor: pointer }
            :focus-visible { outline: 2px solid var(--fox); outline-offset: 2px }
            nav { display: grid; grid-template-columns: repeat(auto-fill, minmax(96px, 1fr)); gap: 6px; margin-top: 32px }
            a { color: inherit; text-decoration: none } .tile { display: grid; justify-items: center; gap: 8px; padding: 12px 4px; border-radius: 12px; min-width: 0 }
            .tile:hover { background: var(--card) } .tile b { width: 46px; height: 46px; border-radius: 50%; display: grid; place-items: center; border: 2px solid var(--fox); font-size: 19px }
            .tile span, li a { max-width: 100%; overflow: hidden; white-space: nowrap; text-overflow: ellipsis }
            h2 { font-size: 15px; color: var(--soft); margin: 30px 0 4px } ul { list-style: none; margin: 0; padding: 0 } li a { display: block; padding: 8px 0; border-bottom: 1px solid var(--line) } li a:hover { color: var(--fox) }
            footer { margin-top: 28px; color: var(--soft); font-size: 13px }
            .animate path { stroke-dasharray: 100; animation: run .7s ease-out backwards } .animate .tip { animation: tip .25s .6s backwards }
            .animate .tile { transition: background .15s }
            @keyframes run { from { stroke-dashoffset: 100 } } @keyframes tip { from { opacity: 0 } }
            @media (prefers-reduced-motion: reduce) { * { animation: none !important; transition: none !important } }
            </style></head>
            <body class="{{(dusk ? "dusk" : "")}} {{(animate ? "animate" : "")}}"><main>
            <h1>{{E(greeting)}}</h1>
            <svg viewBox="0 0 220 26" aria-hidden="true"><path pathLength="100" stroke="var(--fox)" d="M4 18C50 26 110 4 180 12"/><path class="tip" stroke="var(--tip)" d="M180 12Q196 14 214 8"/></svg>
            <form action="{{StartUrl}}go" role="search"><input name="q" dir="auto" placeholder="Search or type an address" aria-label="Search or type an address" autocomplete="off"><button>Search</button></form>
            <nav aria-label="Shortcuts">{{links}}</nav>
            {{(rows.Length > 0 ? "<h2>Recently visited</h2><ul>" + rows + "</ul>" : "")}}
            <footer><a href="{{StartUrl}}customize">Customize this page</a></footer>
            </main></body></html>
            """;
    }
}
