using System.Net;
using System.Text;
using M365Graph;
using WinBackground;
using static OneNoteSync.Tests.Fixtures;

namespace OneNoteSync.Tests;

/// <summary>1.7.0: a notebook this person can't read is a logged skip and one access/refused item, never a failure.</summary>
public class AccessTests
{
    /// <summary>A notebook whose listing fails with the given error until it's cleared.</summary>
    private sealed class Unreadable(Exception? error) : IOneNote
    {
        public Exception? Error { get; set; } = error;
        private readonly FakeNotebook readable = new([Week("2026-11-09", 3)]);

        public IReadOnlyList<PageInfo> DatedPages() => Error is { } e ? throw e : readable.DatedPages();
        public byte[] Content(string pageId, bool ids = false, bool isNew = false) => readable.Content(pageId, ids, isNew);
        public void Patch(string pageId, IReadOnlyList<PatchChange> changes) => throw new NotSupportedException();
        public string Create(string html) => throw new NotSupportedException();
    }

    private static Config WithReview(TempDir temp)
    {
        File.WriteAllText(temp.Combine("config.toml"), Settings + "[review]\nfile = \"review.json\"\nsource = \"onenote-sync\"\n", new UTF8Encoding(false));
        return Config.Load(temp.Combine("config.toml"));
    }

    private static List<System.Text.Json.Nodes.JsonObject> Items(TempDir temp) =>
        File.Exists(temp.Combine("review.json")) ? new ReviewQueue.QueueFile(temp.Combine("review.json")).Items("access").ToList() : [];

    [Fact]
    public void A_notebook_not_shared_with_you_is_skipped_raised_once_and_cleared_when_it_reads()
    {
        using var temp = new TempDir();
        temp.Config = WithReview(temp);
        var notebook = new Unreadable(new NotebookMissingException("No notebook called 'Weekly' (found: Mine)"));
        var result = Pull.Run(temp.Config, notebook, log: temp.Lines.Add);
        Assert.True(result.Refused);
        Assert.Empty(result.Written);
        Assert.Equal("Weekly / Updates: access refused, skipped: No notebook called 'Weekly' (found: Mine)", Assert.Single(temp.Lines));
        var item = Assert.Single(Items(temp));
        Assert.Equal("onenote-sync: can't read the Weekly notebook (Updates)", (string?)item["title"]);
        Assert.Equal("refused", (string?)item["type"]);

        Pull.Run(temp.Config, notebook, log: temp.Lines.Add);
        Assert.Single(temp.Lines);   // not again within the hour
        Assert.Single(Items(temp));

        notebook.Error = null;   // shared now
        var pulled = Pull.Run(temp.Config, notebook, log: temp.Lines.Add);
        Assert.Single(pulled.Written);
        Assert.Empty(Items(temp));
        Assert.Contains(temp.Lines, line => line.StartsWith("Weekly / Updates: readable again", StringComparison.Ordinal));
        Assert.True(File.Exists(temp.Combine("onenote-sync-access-refused.json")));
    }

    [Fact]
    public void Graphs_403_or_404_is_a_refusal_and_a_dry_run_only_logs_it()
    {
        using var temp = new TempDir();
        temp.Config = WithReview(temp);
        var notebook = new Unreadable(new GraphRequestException(HttpStatusCode.NotFound, "GET", "/users/x/onenote/notebooks", "{\"error\":{\"code\":\"20102\"}}"));
        Assert.True(Pull.Run(temp.Config, notebook, dryRun: true, log: temp.Lines.Add).Refused);
        Assert.Equal("Weekly / Updates: can't be read, skipped: not found, or not shared with you (404 20102)", Assert.Single(temp.Lines));
        Assert.Empty(Items(temp));
        notebook.Error = new GraphRequestException(HttpStatusCode.Forbidden, "GET", "/users/x/onenote/notebooks", "{\"error\":{\"code\":\"40004\",\"message\":\"No access\"}}");
        Assert.True(Pull.Run(temp.Config, notebook, log: temp.Lines.Add).Refused);
        Assert.Equal("refused with 403 40004: No access", (string?)Assert.Single(Items(temp))["reason"]);
    }

    [Fact]
    public void Without_review_it_is_only_logged_and_anything_else_still_fails()
    {
        using var temp = new TempDir();
        var notebook = new Unreadable(new NotebookMissingException("No section called 'Updates' in 'Weekly'"));
        Assert.True(Pull.Run(temp.Config, notebook, log: temp.Lines.Add).Refused);
        Assert.Single(temp.Lines);
        Assert.False(File.Exists(temp.Combine("review.json")));
        notebook.Error = new HttpRequestException("No such host is known.");
        Assert.Throws<HttpRequestException>(() => Pull.Run(temp.Config, notebook, log: temp.Lines.Add));
    }

    [Fact]
    public void The_watcher_never_notifies_or_counts_a_notebook_it_cant_read()
    {
        using var temp = new TempDir();
        temp.Config = WithReview(temp);
        var time = 1_000_000.0;
        var now = new DateTime(2026, 11, 13, 9, 0, 0);   // a Friday, in the default hours
        var ticks = 0;
        var log = new List<string>();
        var notes = new List<string>();
        var host = new WatchHost
        {
            Time = () => time,
            Now = () => now,
            Sleep = span => { time += span.TotalSeconds; now += span; },
            Stop = () => ticks++ >= 2 * 60,   // an hour: four pulls
            Notify = (title, _) => notes.Add(title),
            Lock = name => new NamedLock(name + Guid.NewGuid().ToString("N")) is var l && l.Acquire(0) ? l : null,
            Reload = _ => temp.Config,
            Settle = new SettleOptions { Settling = new Settling(new NoWakes(), () => DateTime.SpecifyKind(now, DateTimeKind.Utc), TimeSpan.Zero) },
        };
        var notebook = new Unreadable(new NotebookMissingException("No notebook called 'Weekly' (found: )"));
        Watcher.Run(temp.Config, _ => notebook, log.Add, host);
        Assert.Empty(notes);
        Assert.DoesNotContain(log, line => line.StartsWith("pull failed", StringComparison.Ordinal));
        Assert.Single(log, line => line.Contains("access refused, skipped", StringComparison.Ordinal));
        Assert.Single(Items(temp));
    }

    private sealed class NoWakes : IWakeSource
    {
        public DateTime? LastWakeUtc() => null;
        public DateTime? LogonUtc() => null;
    }
}
