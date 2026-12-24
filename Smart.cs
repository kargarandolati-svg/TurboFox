using System.Text;

namespace CafferoTurboFox;

// Logic without UI: search, suggestions, download sorting and AI request/response formats.
internal static class Smart
{
    // Makes Arabic and Persian spellings, digits and half-spaces compare equal.
    internal static string Normalize(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var c in text.ToLowerInvariant())
        {
            if (c is >= '\u064B' and <= '\u065F' or '\u0640') continue; // vowel marks, kashida
            result.Append(c switch
            {
                'ي' or 'ى' => 'ی', 'ك' => 'ک', 'أ' or 'إ' or 'آ' => 'ا', 'ة' => 'ه', '\u200C' => ' ',
                >= '۰' and <= '۹' => (char)('0' + (c - '۰')),
                >= '٠' and <= '٩' => (char)('0' + (c - '٠')),
                _ => c
            });
        }
        return result.ToString();
    }

    internal static readonly string[] Engines = { "Google", "DuckDuckGo", "Bing" };

    // "w words" searches Wikipedia, "yt words" YouTube, and so on.
    internal static string SearchUrl(string input, string engine)
    {
        var space = input.IndexOf(' ');
        var key = space > 0 ? input[..space].ToLowerInvariant() : "";
        var rest = space > 0 ? input[(space + 1)..].Trim() : "";
        var wiki = rest.Any(c => c is >= '\u0600' and <= '\u06FF') ? "fa" : "en";
        var prefix = rest.Length == 0 ? null : key switch
        {
            "g" => "https://www.google.com/search?q=",
            "d" => "https://duckduckgo.com/?q=",
            "b" => "https://www.bing.com/search?q=",
            "w" => $"https://{wiki}.wikipedia.org/w/index.php?search=",
            "yt" => "https://www.youtube.com/results?search_query=",
            "gh" => "https://github.com/search?q=",
            _ => null
        };
        if (prefix != null) return prefix + Uri.EscapeDataString(rest);
        prefix = engine switch
        {
            "DuckDuckGo" => "https://duckduckgo.com/?q=",
            "Bing" => "https://www.bing.com/search?q=",
            _ => "https://www.google.com/search?q="
        };
        return prefix + Uri.EscapeDataString(input);
    }

    internal sealed record Suggestion(string Title, string Url);

    // Ranks local history and bookmarks. Nothing typed is sent anywhere.
    internal static List<Suggestion> Suggest(string query, IEnumerable<(string Title, string Url, DateTime At)> history,
        IEnumerable<string> bookmarks, DateTime now, int count = 7)
    {
        var words = Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return new();
        var found = new Dictionary<string, (string Title, double Score)>();
        void Add(string title, string url, double score)
        {
            var text = Normalize(title + " " + Uri.UnescapeDataString(url));
            if (!words.All(text.Contains)) return;
            if (Uri.TryCreate(url, UriKind.Absolute, out var u))
            {
                var host = u.Host.StartsWith("www.") ? u.Host[4..] : u.Host;
                if (host.StartsWith(words[0])) score += 20; // typing the site name
            }
            if (found.TryGetValue(url, out var old)) found[url] = (old.Title.Length > 0 ? old.Title : title, old.Score + score);
            else found[url] = (title, score);
        }
        // Each visit counts, recent ones more.
        foreach (var h in history) Add(h.Title, h.Url, 1 + 4 / (1 + Math.Max(0, (now - h.At).TotalDays)));
        foreach (var url in bookmarks) Add("", url, 8);
        return found.OrderByDescending(x => x.Value.Score).Take(count).Select(x => new Suggestion(x.Value.Title, x.Key)).ToList();
    }

    // ---- Downloads ----
    private static readonly (string Folder, string Extensions)[] Kinds =
    {
        ("Images", ".jpg .jpeg .png .gif .webp .svg .bmp .avif .heic"),
        ("Videos", ".mp4 .mkv .webm .avi .mov"),
        ("Music", ".mp3 .flac .wav .m4a .ogg"),
        ("Documents", ".pdf .doc .docx .xls .xlsx .ppt .pptx .txt .csv .epub .odt"),
        ("Archives", ".zip .rar .7z .tar .gz .iso"),
        ("Programs", ".exe .msi .msix .appx .bat .cmd .ps1 .vbs .js .jse .wsf .scr .com .hta .lnk .reg .jar .cpl")
    };

    internal static string Category(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        return extension.Length == 0 ? "Other"
            : Kinds.FirstOrDefault(k => k.Extensions.Split(' ').Contains(extension)).Folder ?? "Other";
    }

    // A warning for files that can run code, especially ones disguised as documents (invoice.pdf.exe).
    internal static string? Risk(string path)
    {
        if (Category(path) != "Programs") return null;
        var inner = Path.GetExtension(Path.GetFileNameWithoutExtension(path).TrimEnd());
        return inner.Length > 0 && Category("x" + inner) is "Documents" or "Images" or "Videos" or "Music"
            ? "This file looks like a document or media file but is a program."
            : "This file can run code on your PC.";
    }

    internal static string UniquePath(string path, Func<string, bool> exists)
    {
        var candidate = path;
        for (var i = 1; exists(candidate); i++)
            candidate = Path.Combine(Path.GetDirectoryName(path) ?? "",
                $"{Path.GetFileNameWithoutExtension(path)} ({i}){Path.GetExtension(path)}");
        return candidate;
    }
}
