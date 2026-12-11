using System.Reflection;
using M365Graph;
using WinBackground;

namespace OneNoteSync;

/// <summary>onenote-sync: a shared OneNote section's newest pages, pulled to files; and your section of the week's
/// page, posted. Exit codes as the Python's: 0 done, 1 refused or failed, 2 settings, arguments or sign-in, or a post
/// held at the write door (paused, or the outbound guard: nothing posted), 3 a second watcher.</summary>
public static class Cli
{
    public const string Prog = "onenote-sync";

    private const string Usage =
        "usage: onenote-sync [-h] [--version] [--config CONFIG] {config,sign-in,pages,pull,status,post,watch,autostart,capabilities} ...";

    // Explicit "\n" throughout (a raw literal would take the .cs file's line endings).
    public const string Help =
        Usage + "\n\n" +
        "onenote-sync: a shared OneNote section's newest pages, pulled to files; and your section of the week's page, posted.\n\n" +
        "    onenote-sync config                 create the settings file (if missing) and say where it is\n" +
        "    onenote-sync sign-in                sign in to Microsoft (once; opens a browser)\n" +
        "    onenote-sync pages                  the dated pages in the section, newest last\n" +
        "    onenote-sync pull [--dry-run]       write the newest pages to files, where they've changed\n" +
        "    onenote-sync status [-n N]          how complete the newest pages are (default 2)\n" +
        "    onenote-sync post <file.md>         show what would be posted to your section (changes nothing)\n" +
        "    onenote-sync post <file.md> --yes   post it (--force replaces a section changed by hand, or makes a page whose create went unanswered)\n" +
        "                                        (a pause or the outbound guard can hold it: exit 2, nothing posted)\n" +
        "    onenote-sync watch                  pull on a timer; what autostart runs\n" +
        "    onenote-sync autostart on           the watcher at every logon, and now (off, restart, status)\n" +
        "    onenote-sync capabilities           what this version honours (pause, outbound-guard), one a line\n\n" +
        "        --date yyyy-mm-dd               post: the week's Monday, if the file name has no date\n" +
        "        --allow-term ALIAS              post --yes: send anyway past that need-to-know term (repeatable)\n" +
        "        --allow ID                      post --yes: send anyway past that finding (secret-1, draft, ...; repeatable)\n\n" +
        "options:\n" +
        "  -h, --help       show this help message and exit\n" +
        "  --version        show program's version number and exit\n" +
        "  --config CONFIG  settings file (default %APPDATA%\\onenote-sync\\config.toml)\n";

    private static readonly string[] Commands = ["config", "sign-in", "pages", "pull", "status", "post", "watch", "autostart", "capabilities"];

    public static string Version =>
        typeof(Cli).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

    private sealed class Options
    {
        public string? Config;
        public string Command = "";
        public bool DryRun, Yes, Force;
        public int Newest = 2;
        public string? File, Date, Action;
        public List<string> AllowTerms = [], Allow = [];
    }

    private sealed class ArgumentsException(string message) : Exception(message);

    public static IOneNote GraphNotebookFor(Config config, bool? interactive) =>
        new GraphNotebook(CliHost.Client(config, interactive), config.Owner, config.Notebook, config.Section);

    public static void SignIn(Config config) =>
        CliHost.Client(config, true).TokenAsync(GraphNotebook.Scopes, true).GetAwaiter().GetResult();

    public static int Run(IReadOnlyList<string> argv, CliHost? host = null)
    {
        host ??= new CliHost();
        Options options;
        try
        {
            var parsed = Parse(argv, host);
            if (parsed is null)
                return 0;   // --help or --version
            options = parsed;
        }
        catch (ArgumentsException error)
        {
            host.Err.WriteLine(Usage);
            host.Err.WriteLine($"{Prog}: error: {error.Message}");
            return 2;
        }

        if (options.Command == "capabilities")
        {
            // What right-hand's `pause status` reads to tell which tools honour the pause (1.8.0).
            foreach (var capability in BackgroundTools.WriteDoor.WriteDoor.Capabilities)
                host.Out.WriteLine(capability);
            return 0;
        }
        if (options.Command == "config")
        {
            host.Out.WriteLine(options.Config ?? OneNoteSync.Config.CreateDefault(host.Env));
            return 0;
        }
        Config config;
        try
        {
            config = OneNoteSync.Config.Load(options.Config, host.Env);
        }
        catch (Exception error) when (error is UsageException or IOException or UnauthorizedAccessException)
        {
            host.Err.WriteLine(error.Message);
            return 2;
        }
        if (options.Command == "autostart")
            return Autostart(options.Action!, config, host);
        if (options.Command == "watch")
        {
            if (config.Pull is null)
            {
                host.Err.WriteLine($"{config.Path} has no [pull] section, so there's nothing to watch.");
                return 2;
            }
            var watchLog = Logger.Create(config.LogFile, host.LogEcho);
            return Watcher.Run(config, c => host.NotebookFor(c, false), watchLog, host.Watch);
        }

        var log = Logger.Create(config.LogFile, host.LogEcho, stampEcho: false);
        PostGate? gate = null;
        if (options.Command == "post")
        {
            // The write door (1.8.0). Its own lines (safe: kinds, aliases, ids) go to the file only, as what's held is
            // printed to the console by the door; post's own lines, which can quote the page, have each need-to-know
            // term replaced by its alias.
            gate = PostGate.Open(config, BackgroundTools.Outbound.Allowances.From(options.AllowTerms, options.Allow),
                host.Out, host.Err, Logger.Create(config.LogFile), host.Clock);
            var unredacted = log;
            log = line => unredacted(gate.Redact(line));
        }
        try
        {
            if (options.Command == "sign-in")
            {
                host.SignIn(config);
                host.Out.WriteLine("Signed in.");
                return 0;
            }
            var notebook = host.NotebookFor(config, null);
            if (options.Command == "pages")
            {
                foreach (var item in notebook.DatedPages())
                    host.Out.WriteLine(item.Title);
                return 0;
            }
            if (options.Command == "status")
            {
                var total = OneNoteSync.Status.Sections(config).Count;
                var weeks = OneNoteSync.Status.Run(config, notebook, options.Newest);
                if (weeks.Count == 0)
                    host.Out.WriteLine($"No dated pages in {config.Section}.");
                foreach (var week in weeks)
                    host.Out.WriteLine(week.Line(total));
                return 0;
            }
            using (host.RunLock($"onenote-sync-run-{Locks.Key(config.Path)}", 600)
                   ?? throw new TimeoutException("Another onenote-sync run didn't finish within 10 minutes."))
            {
                if (options.Command == "pull")
                    OneNoteSync.Pull.Run(config, notebook, options.DryRun, log);
                else
                {
                    Post.Run(config, notebook, options.File!, options.Date, dryRun: !options.Yes, force: options.Force, log: log, gate: gate);
                    if (!options.Yes)
                        host.Out.WriteLine("\nNothing has changed. Run again with --yes to post.");
                }
            }
            return 0;
        }
        catch (HeldException held)
        {
            return held.ExitCode;   // what held it has been printed and logged
        }
        catch (RefusedException error)
        {
            log($"not posted: {error.Message}");
            return 1;
        }
        catch (Exception error) when (error is SignInNeededException or UsageException)
        {
            log(error.Message);
            return 2;
        }
        catch (Exception error)
        {
            // Python printed a traceback here; the type and message are what it ended with.
            host.Err.WriteLine(gate?.Redact(WinBackground.FailureText.Line(error)) ?? WinBackground.FailureText.Line(error));
            return 1;
        }
    }

    private static Options? Parse(IReadOnlyList<string> argv, CliHost host)
    {
        var options = new Options();
        var i = 0;
        for (; i < argv.Count && argv[i].StartsWith('-'); i++)
        {
            var arg = argv[i];
            if (arg is "-h" or "--help")
            {
                host.Out.Write(Help);
                return null;
            }
            if (arg == "--version")
            {
                host.Out.WriteLine(Version);
                return null;
            }
            if (arg == "--config")
            {
                if (++i >= argv.Count)
                    throw new ArgumentsException("argument --config: expected one argument");
                options.Config = argv[i];
            }
            else if (arg.StartsWith("--config=", StringComparison.Ordinal))
                options.Config = arg["--config=".Length..];
            else
                throw new ArgumentsException($"unrecognized arguments: {arg}");
        }
        if (i >= argv.Count)
            throw new ArgumentsException("the following arguments are required: command");
        options.Command = argv[i++];
        if (!Commands.Contains(options.Command))
            throw new ArgumentsException($"argument command: invalid choice: '{options.Command}' (choose from {string.Join(", ", Commands.Select(c => $"'{c}'"))})");
        var positional = new List<string>();
        for (; i < argv.Count; i++)
        {
            var arg = argv[i];
            switch (options.Command, arg)
            {
                case (_, "-h" or "--help"):
                    host.Out.Write(Help);
                    return null;
                case ("status", "-n"):
                    if (++i >= argv.Count || !int.TryParse(argv[i], out options.Newest) || options.Newest < 1)
                        throw new ArgumentsException("argument -n: expected a number of pages, 1 or more");
                    break;
                case ("pull", "--dry-run"):
                    options.DryRun = true;
                    break;
                case ("post", "--yes"):
                    options.Yes = true;
                    break;
                case ("post", "--force"):
                    options.Force = true;
                    break;
                case ("post", "--date"):
                    if (++i >= argv.Count)
                        throw new ArgumentsException("argument --date: expected one argument");
                    options.Date = argv[i];
                    break;
                case ("post", _) when arg.StartsWith("--date=", StringComparison.Ordinal):
                    options.Date = arg["--date=".Length..];
                    break;
                case ("post", "--allow-term" or "--allow"):
                    if (++i >= argv.Count)
                        throw new ArgumentsException($"argument {arg}: expected one argument");
                    (arg == "--allow" ? options.Allow : options.AllowTerms).Add(argv[i]);
                    break;
                case ("post", _) when arg.StartsWith("--allow-term=", StringComparison.Ordinal):
                    options.AllowTerms.Add(arg["--allow-term=".Length..]);
                    break;
                case ("post", _) when arg.StartsWith("--allow=", StringComparison.Ordinal):
                    options.Allow.Add(arg["--allow=".Length..]);
                    break;
                default:
                    if (arg.StartsWith('-') && arg != "-")
                        throw new ArgumentsException($"unrecognized arguments: {arg}");
                    positional.Add(arg);
                    break;
            }
        }
        switch (options.Command)
        {
            case "post":
                if (positional.Count == 0)
                    throw new ArgumentsException("the following arguments are required: file");
                options.File = positional[0];
                positional.RemoveAt(0);
                break;
            case "autostart":
                if (positional.Count == 0)
                    throw new ArgumentsException("the following arguments are required: action");
                if (positional[0] is not ("on" or "off" or "restart" or "status"))
                    throw new ArgumentsException($"argument action: invalid choice: '{positional[0]}' (choose from 'on', 'off', 'restart', 'status')");
                options.Action = positional[0];
                positional.RemoveAt(0);
                break;
        }
        if (positional.Count > 0)
            throw new ArgumentsException($"unrecognized arguments: {string.Join(" ", positional)}");
        return options;
    }

    private static int Autostart(string action, Config config, CliHost host)
    {
        try
        {
            return AutostartChange(action, config, host);
        }
        catch (WinBackground.TaskChangeException error)
        {
            // Task Scheduler refused the change (or another copy owns the task): one line, exit 1 (1.7.1).
            return WinBackground.TaskChangeException.Report(error, host.Err, $"autostart {action}");
        }
    }

    private static int AutostartChange(string action, Config config, CliHost host)
    {
        var task = host.Task();
        if (action == "on")
        {
            if (config.Pull is null)
            {
                host.Err.WriteLine($"{config.Path} has no [pull] section, so there's nothing to watch.");
                return 2;
            }
            string exe;
            try
            {
                exe = AutoStart.Install(host.ProgramDir, AutoStart.InstallDir(host.Env));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                host.Err.WriteLine(error.Message);
                return 1;
            }
            var line = task.Enable(exe, AutoStart.Arguments(config), Path.GetDirectoryName(config.Path),
                (config.Pull?.Effective ?? Config.DefaultSchedule).ToTaskSchedule(WinBackground.TaskKind.Watcher));
            host.Out.WriteLine($"Autostart is on: '{AutoStart.TaskName}' runs at every logon, and has started now.\n  {line}");
        }
        else if (action == "off")
            host.Out.WriteLine(task.Disable() ? "Autostart is off." : "Autostart was already off.");
        else if (action == "restart")
        {
            try
            {
                host.Out.WriteLine(task.Restart()
                    ? $"Restarted '{OneNoteSync.AutoStart.TaskName}': the watcher is running the installed version."
                    : "Autostart is off, so there's nothing to restart. `onenote-sync autostart on` turns it on.");
            }
            catch (InvalidOperationException error) when (error is not WinBackground.TaskChangeException)
            {
                host.Err.WriteLine(error.Message);
                return 1;
            }
        }
        else
        {
            var info = task.Status();
            if (info is null)
                host.Out.WriteLine("Autostart is off. `onenote-sync autostart on` turns it on.");
            else
            {
                host.Out.WriteLine($"Autostart is on ('{AutoStart.TaskName}').");
                foreach (var name in new[] { "state", "last_run", "last_result", "command" })
                    host.Out.WriteLine($"  {name.Replace('_', ' '),-12} {info.GetValueOrDefault(name, "")}");
                var fingerprint = (config.Pull?.Effective ?? Config.DefaultSchedule).Fingerprint(WinBackground.TaskKind.Watcher);
                if (WinBackground.ScheduleDrift.Advice(WinBackground.ScheduleDrift.Check(info, fingerprint), "onenote-sync") is { } advice)
                    host.Out.WriteLine("  " + advice);
            }
        }
        return 0;
    }
}
