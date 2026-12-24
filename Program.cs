namespace CafferoTurboFox;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ReadArguments(args);
        // Two copies would overwrite each other's history and session files.
        using var mutex = new Mutex(true, @"Local\caffero-TurboFox" + Profile.ToLowerInvariant(), out var first);
        if (!first) { MessageBox.Show("This TurboFox profile is already running.", "caffero TurboFox"); return; }

        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => { Log(e.Exception); MessageBox.Show("An error occurred:\n" + e.Exception.Message, "caffero TurboFox"); };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log(e.ExceptionObject as Exception);
        Application.Run(new MainForm());
    }

    internal static string Profile { get; private set; } = "";
    internal static List<string> StartUrls { get; } = new();

    // caffero-TurboFox.exe [--profile name] [http(s) addresses…]
    private static void ReadArguments(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--profile" && i + 1 < args.Length) Profile = CleanProfileName(args[++i]);
            else if (Uri.TryCreate(args[i], UriKind.Absolute, out var u) && u.Scheme is "http" or "https") StartUrls.Add(u.AbsoluteUri);
        }
    }

    internal static string CleanProfileName(string name) =>
        new(name.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').Take(30).ToArray());

    // The default profile keeps the original location.
    internal static string DataFolder
    {
        get
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "caffero", "TurboFox");
            return Profile.Length == 0 ? root : Path.Combine(root, "Profiles", Profile);
        }
    }

    internal static void Log(Exception? ex)
    {
        try
        {
            var dir = DataFolder;
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "errors.log");
            if (File.Exists(file) && new FileInfo(file).Length > 1_000_000) File.Delete(file);
            File.AppendAllText(file, $"{DateTime.Now:O} {ex}{Environment.NewLine}");
        }
        catch { }
    }
}
