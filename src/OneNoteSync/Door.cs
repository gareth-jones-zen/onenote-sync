using ActivityJournal;
using BackgroundTools.Outbound;
using BackgroundTools.WriteDoor;
using WinBackground;

namespace OneNoteSync;

/// <summary>post was held at the write door (paused, or the outbound guard found something). Why has been printed;
/// nothing was posted. Exit 2.</summary>
public sealed class HeldException(int exitCode) : Exception("held at the write door, nothing posted")
{
    public int ExitCode { get; } = exitCode;
}

/// <summary>
/// post's write door (1.8.0): background-tools-lib's <see cref="WriteDoor"/>, the pause first and then the outbound
/// guard on the section about to be posted. post is only ever run by hand (<c>--yes</c>), so a soft pause lets it
/// through with a line saying so, a hard or unreadable pause refuses it, and a finding holds it unless the owner
/// overrides that one finding on this post (<c>--allow-term ALIAS</c>, <c>--allow ID</c>), which the journal records.
/// Nothing here raises a review item: the owner is at the console, and exit 2 tells them.
/// </summary>
public sealed class PostGate
{
    public const string Tool = Cli.Prog;
    public const string What = "post";

    private readonly Allowances allow;
    private readonly TextWriter output;
    private readonly TextWriter error;
    private readonly IReadOnlyList<string> readers;
    private readonly Func<DateTimeOffset> clock;
    private DoorPass? pass;

    private PostGate(WriteDoor door, Allowances allow, TextWriter output, TextWriter error, IReadOnlyList<string> readers,
        Func<DateTimeOffset> clock)
    {
        Door = door;
        this.allow = allow;
        this.output = output;
        this.error = error;
        this.readers = readers;
        this.clock = clock;
    }

    /// <summary>Opens the door on the settings: <c>pause_file</c>, the guard's tiers in the settings file's folder,
    /// <c>org_domains</c> and <c>journal_file</c>. Never throws for the pause file or the tiers: either one broken
    /// holds the post.</summary>
    public static PostGate Open(Config config, Allowances allow, TextWriter output, TextWriter error, Action<string>? log,
        Func<DateTimeOffset>? clock = null)
    {
        clock ??= () => DateTimeOffset.Now;
        var door = WriteDoor.Open(new DoorOptions
        {
            Tool = Tool,
            PauseFile = config.PauseFile,
            GuardFolder = config.Folder,
            Guard = new GuardOptions { OrgDomains = config.OrgDomains },
            Journal = config.JournalFile is { } journal ? new Journal(journal, clock: clock) : null,
            Log = log,
            Clock = clock,
        });
        return new PostGate(door, allow, output, error, Readers(config), clock);
    }

    public WriteDoor Door { get; }

    /// <summary>Who reads the page, for the guard's profile: the notebook's owner (a shared notebook lives in a
    /// member's OneDrive, shared inside the organisation), or you (<c>login_hint</c>) for your own. Unknown is
    /// outside.</summary>
    internal static IReadOnlyList<string> Readers(Config config) =>
        config.Owner.Contains('@') ? [config.Owner]
        : config.LoginHint is { } me && me.Contains('@') ? [me]
        : [];

    /// <summary>The text with each need-to-know term (or heard form, or pattern) as its alias: for anything post
    /// prints or logs that quotes the page or the markdown. Unchanged when the guard didn't read.</summary>
    public string Redact(string text) => Door.Guard?.Redact(text) ?? text;

    internal OutboundMessage Message(string destination, string html) => new()
    {
        Tool = Tool,
        Channel = "onenote-page",
        Destination = destination,
        Recipients = readers,
        Body = html,
        BodyFormat = TextFormat.Html,
        By = Actor.Hand,
    };

    /// <summary>What <c>--yes</c> would meet, for the preview: the pause, then the guard's findings (masked) with the
    /// flag that overrides each. Logs nothing and holds nothing.</summary>
    public IReadOnlyList<string> Preview(string destination, string html)
    {
        var lines = new List<string>();
        var now = clock();
        if (Door.ReadPause().For(Tool, now).Note(Actor.Hand, now) is { } note)
            lines.Add(note);
        if (Door.GuardProblem is { } problem)
            lines.Add($"With --yes it would be held, nothing posted: {problem}.");
        else if (Door.Guard is { } guard)
        {
            try
            {
                lines.AddRange(guard.Check(Message(destination, html)).PreviewLines(allow));
            }
            catch (Exception failure) when (failure is not OutOfMemoryException)
            {
                lines.Add($"With --yes it would be held, nothing posted: the outbound guard failed ({failure.GetType().Name}).");
            }
        }
        return lines;
    }

    /// <summary>Prints <see cref="Preview"/> to the console (never the log: a masked line is for the console only).</summary>
    public void ShowPreview(string destination, string html)
    {
        var lines = Preview(destination, html);
        if (lines.Count == 0)
            return;
        output.WriteLine();
        foreach (var line in lines)
            output.WriteLine(line);
    }

    /// <summary>Right before the post's first write: the pause, then the guard. Held: prints why and throws
    /// <see cref="HeldException"/> (exit 2). Going: prints the soft pause it goes through and any overrides.</summary>
    public void Before(string destination, string html)
    {
        pass = Door.Check(Message(destination, html), allow, What);
        if (!pass.Go)
            throw new HeldException(pass.Refuse(error));
        pass.Say(output);
    }

    /// <summary>Right before a later write of the same post (the section, after creating the week's page): the pause
    /// only, as one taken since the first write stops this one.</summary>
    public void Again()
    {
        var again = Door.Check(Actor.Hand, What);
        if (!again.Go)
            throw new HeldException(again.Refuse(error));
    }

    /// <summary>After the section's PATCH (answered or not): journals each override, once.</summary>
    public void Sent() => pass?.Sent();
}
