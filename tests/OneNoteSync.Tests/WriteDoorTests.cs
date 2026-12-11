using System.Text;
using BackgroundTools.Outbound;
using WinBackground;

namespace OneNoteSync.Tests;

/// <summary>post's write door (1.8.0): the pause, then the outbound guard on the section, through the command line as
/// the owner runs it. Made-up term only: "Bluebell" (alias "code name A"), heard as "blue bell".</summary>
public sealed class WriteDoorTests : IDisposable
{
    private const string Term = "Bluebell";
    private const string Alias = "code name A";

    private static readonly DateTimeOffset Now = new(2026, 11, 10, 9, 0, 0, TimeSpan.Zero);

    private readonly string folder = TestTemp.NewFolder("door");
    private readonly StringWriter output = new();
    private readonly StringWriter error = new();
    private readonly StringWriter echo = new();

    public WriteDoorTests()
    {
        Settings();
        File.WriteAllText(Combine("outbound-guard-kit.toml"), OutboundGuard.KitTierText, new UTF8Encoding(false));
        File.WriteAllText(Combine("outbound-guard.toml"),
            $"[[term]]\nalias = \"{Alias}\"\nterm = \"{Term}\"\nheard = [\"blue bell\"]\nwhy = \"Need-to-know (test)\"\n", new UTF8Encoding(false));
        Update(Fixtures.Update);
    }

    public void Dispose() => TestTemp.Delete(folder);

    private string Combine(string name) => Path.Combine(folder, name);
    private string ConfigPath => Combine("config.toml");
    private string Markdown => Combine("2026-11-09.md");
    private string PausePath => Combine("pause.json");
    private string JournalPath => Combine("journal.jsonl");
    private string LogPath => Combine("sync.log");

    private void Settings(string top = "pause_file = \"pause.json\"\norg_domains = [\"example.com\"]\njournal_file = \"journal.jsonl\"\n",
        string settings = Fixtures.Settings) =>
        File.WriteAllText(ConfigPath, top + settings, new UTF8Encoding(false));

    private void Update(string markdown) => File.WriteAllText(Markdown, markdown, new UTF8Encoding(false));

    private static FakeNotebook Notebook(params FakePage[] pages) =>
        new([Fixtures.Week("2026-11-02", 3), .. pages]);

    private static FakeNotebook WithThisWeek() => Notebook(Fixtures.Week("2026-11-09", 4));

    private int Post(IOneNote notebook, params string[] extra) =>
        Cli.Run(["--config", ConfigPath, "post", Markdown, .. extra], new CliHost
        {
            Out = output, Err = error, LogEcho = echo,
            NotebookFor = (_, _) => notebook,
            Clock = () => Now,
        });

    private string Console => output.ToString() + error + echo;

    private string Read(string path) => File.Exists(path) ? File.ReadAllText(path) : "";

    /// <summary>The fixture term (and its heard form) is nowhere the tool prints, logs or journals.</summary>
    private void TermIsNowhere()
    {
        foreach (var text in new[] { Console, Read(LogPath), Read(JournalPath) })
        {
            Assert.DoesNotContain(Term, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("blue bell", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private const string WithTerm =
        "# Architecture\n\n- **Bluebell** - design done; Team A starts 11/11\n- **Address pool** - being fixed\n";

    // ---- the pause --------------------------------------------------------------------------------------------

    [Fact]
    public void Not_paused_and_nothing_found_posts()
    {
        var notebook = WithThisWeek();
        Assert.Equal(0, Post(notebook, "--yes"));
        Assert.Equal(1, notebook.Patches);
        Assert.Equal("", error.ToString());
    }

    [Fact]
    public void A_soft_pause_lets_a_post_by_hand_through_and_says_so()
    {
        PauseFile.Pause(PausePath, null, Now.AddHours(-1), until: Now.AddDays(7), reason: "leave");
        var notebook = WithThisWeek();
        Assert.Equal(0, Post(notebook, "--yes"));
        Assert.Equal(1, notebook.Patches);
        Assert.Contains("by hand", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("goes because it was run by hand", Read(LogPath), StringComparison.Ordinal);
    }

    [Fact]
    public void A_hard_pause_refuses_a_post_by_hand_with_exit_2_and_nothing_written()
    {
        PauseFile.Pause(PausePath, null, Now.AddHours(-1), reason: "incident", hard: true);
        var notebook = WithThisWeek();
        Assert.Equal(2, Post(notebook, "--yes"));
        Assert.Equal(0, notebook.Patches);
        Assert.Contains("right-hand resume", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("post: held, nothing sent", Read(LogPath), StringComparison.Ordinal);
        Assert.False(File.Exists(Combine("backups")) && Directory.EnumerateFiles(Combine("backups")).Any());
    }

    [Fact]
    public void A_hard_pause_of_this_tool_alone_holds_it_before_the_page_is_created()
    {
        PauseFile.Pause(PausePath, ["onenote-sync"], Now.AddHours(-1), hard: true);
        var notebook = Notebook();   // no page for 2026-11-09: post would create it
        Assert.Equal(2, Post(notebook, "--yes"));
        Assert.Empty(notebook.Created);
        Assert.Equal(0, notebook.Patches);
        Assert.Contains("right-hand resume", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_pause_of_another_tool_changes_nothing()
    {
        PauseFile.Pause(PausePath, ["mail-triage"], Now.AddHours(-1), hard: true);
        var notebook = WithThisWeek();
        Assert.Equal(0, Post(notebook, "--yes"));
        Assert.Equal(1, notebook.Patches);
    }

    [Fact]
    public void A_pause_file_that_wont_read_holds_even_by_hand()
    {
        File.WriteAllText(PausePath, "not json", new UTF8Encoding(false));
        var notebook = WithThisWeek();
        Assert.Equal(2, Post(notebook, "--yes"));
        Assert.Equal(0, notebook.Patches);
        Assert.Contains("pause file", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_hard_pause_taken_after_the_page_is_created_holds_the_section()
    {
        var inner = Notebook();
        var notebook = new PausingNotebook(inner, () => PauseFile.Pause(PausePath, null, Now.AddMinutes(-1), hard: true));
        Assert.Equal(2, Post(notebook, "--yes"));
        Assert.Single(inner.Created);   // the empty week's page: harmless, and found next time
        Assert.Equal(0, inner.Patches);
        Assert.Contains("right-hand resume", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_preview_while_hard_paused_says_so_and_changes_nothing()
    {
        PauseFile.Pause(PausePath, null, Now.AddHours(-1), hard: true);
        var notebook = WithThisWeek();
        Assert.Equal(0, Post(notebook));
        Assert.Equal(0, notebook.Patches);
        Assert.Contains("right-hand resume", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Without_a_pause_file_setting_nothing_is_paused()
    {
        Settings(top: "org_domains = [\"example.com\"]\n");
        var notebook = WithThisWeek();
        Assert.Equal(0, Post(notebook, "--yes"));
        Assert.Equal(1, notebook.Patches);
    }

    // ---- the outbound guard ------------------------------------------------------------------------------------

    [Fact]
    public void A_need_to_know_term_holds_the_post_with_exit_2_and_names_only_its_alias()
    {
        Update(WithTerm);
        var notebook = WithThisWeek();
        Assert.Equal(2, Post(notebook, "--yes"));
        Assert.Equal(0, notebook.Patches);
        Assert.Contains($"need-to-know {Alias}", error.ToString(), StringComparison.Ordinal);
        Assert.Contains($"--allow-term \"{Alias}\"", error.ToString(), StringComparison.Ordinal);
        Assert.Contains($"need-to-know {Alias}", Read(LogPath), StringComparison.Ordinal);
        Assert.Equal("", Read(JournalPath));
        TermIsNowhere();
    }

    [Fact]
    public void A_heard_form_holds_too()
    {
        Update("# Architecture\n\n- the blue bell work is on track\n");
        var notebook = WithThisWeek();
        Assert.Equal(2, Post(notebook, "--yes"));
        Assert.Equal(0, notebook.Patches);
        TermIsNowhere();
    }

    [Fact]
    public void A_term_holds_before_the_weeks_page_is_created()
    {
        Update(WithTerm);
        var notebook = Notebook();
        Assert.Equal(2, Post(notebook, "--yes"));
        Assert.Empty(notebook.Created);
        Assert.Contains($"need-to-know {Alias}", error.ToString(), StringComparison.Ordinal);
        TermIsNowhere();
    }

    [Fact]
    public void An_override_by_alias_posts_once_and_is_journalled_without_the_term()
    {
        Update(WithTerm);
        var notebook = WithThisWeek();
        Assert.Equal(0, Post(notebook, "--yes", "--allow-term", Alias));
        Assert.Equal(1, notebook.Patches);
        Assert.Contains(Term, notebook.PatchBodies[0], StringComparison.Ordinal);   // what was posted is the owner's text
        var journal = new ActivityJournal.Journal(JournalPath).Read();
        var line = Assert.Single(journal);
        Assert.Equal("onenote-sync", line.Tool);
        Assert.Equal("override", line.What);
        Assert.Equal("hand", line.By);
        Assert.Contains(Alias, line.Rule, StringComparison.Ordinal);
        Assert.Contains("overridden by hand", output.ToString(), StringComparison.Ordinal);
        TermIsNowhere();
    }

    [Fact]
    public void An_override_without_yes_only_previews()
    {
        Update(WithTerm);
        var notebook = WithThisWeek();
        Assert.Equal(0, Post(notebook, "--allow-term", Alias));
        Assert.Equal(0, notebook.Patches);
        Assert.Equal("", Read(JournalPath));
    }

    [Fact]
    public void An_override_of_another_finding_still_holds()
    {
        Update(WithTerm);
        var notebook = WithThisWeek();
        Assert.Equal(2, Post(notebook, "--yes", "--allow", "secret-1"));
        Assert.Equal(0, notebook.Patches);
        Assert.Contains("nothing found to allow", error.ToString(), StringComparison.Ordinal);
        TermIsNowhere();
    }

    [Fact]
    public void The_preview_shows_the_section_with_the_alias_and_what_would_hold_it()
    {
        Update(WithTerm);
        var notebook = WithThisWeek();
        Assert.Equal(0, Post(notebook));
        Assert.Equal(0, notebook.Patches);
        Assert.Contains($"[{Alias}]", echo.ToString(), StringComparison.Ordinal);
        Assert.Contains($"need-to-know {Alias}", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("Nothing has changed", output.ToString(), StringComparison.Ordinal);
        TermIsNowhere();
    }

    [Fact]
    public void The_preview_of_a_new_weeks_page_shows_the_alias_too()
    {
        Update(WithTerm);
        var notebook = Notebook();
        Assert.Equal(0, Post(notebook));
        Assert.Empty(notebook.Created);
        Assert.Contains($"[{Alias}]", echo.ToString(), StringComparison.Ordinal);
        TermIsNowhere();
    }

    [Fact]
    public void A_refusal_quoting_the_page_names_the_alias_not_the_term()
    {
        // The section was changed by hand and now holds the term: post stops and shows the difference.
        var page = Fixtures.Week("2026-11-09", 4, "<ul id=\"ul:9\"><li><span>Bluebell notes typed by hand</span></li></ul>");
        var notebook = Notebook(page);
        Assert.Equal(1, Post(notebook, "--yes"));
        Assert.Equal(0, notebook.Patches);
        Assert.Contains($"[{Alias}]", echo.ToString(), StringComparison.Ordinal);
        TermIsNowhere();
    }

    [Fact]
    public void A_secret_holds_and_names_its_override()
    {
        Update("# Architecture\n\n- token ghp_" + new string('a', 36) + " for the build\n");
        var notebook = WithThisWeek();
        Assert.Equal(2, Post(notebook, "--yes"));
        Assert.Equal(0, notebook.Patches);
        Assert.Contains("--allow secret-1", error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("ghp_aaaa", Console + Read(LogPath), StringComparison.Ordinal);
    }

    [Fact]
    public void A_personnel_phrase_holds()
    {
        Update("# Architecture\n\n- the grievance hearing moved\n");
        var notebook = WithThisWeek();
        Assert.Equal(2, Post(notebook, "--yes"));
        Assert.Equal(0, notebook.Patches);
        Assert.Contains("--allow personnel-1", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_missing_kit_tier_holds_every_post()
    {
        File.Delete(Combine("outbound-guard-kit.toml"));
        var notebook = WithThisWeek();
        Assert.Equal(2, Post(notebook, "--yes"));
        Assert.Equal(0, notebook.Patches);
        Assert.Contains("outbound-guard-kit.toml", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void An_owner_tier_that_wont_read_holds_every_post_without_quoting_it()
    {
        File.WriteAllText(Combine("outbound-guard.toml"), "[[term]]\nalias = \"x\"\nterm = \"Bluebell\"\nnonsense = 1\n", new UTF8Encoding(false));
        var notebook = WithThisWeek();
        Assert.Equal(2, Post(notebook, "--yes"));
        Assert.Equal(0, notebook.Patches);
        TermIsNowhere();
    }

    [Fact]
    public void Inside_readers_dont_hold_an_internal_host_but_unknown_readers_do()
    {
        File.AppendAllText(Combine("outbound-guard-example.toml"), "[external]\nhosts = ['\\bintranet\\.example\\.org\\b']\n");
        Update("# Architecture\n\n- moved to intranet.example.org\n");
        var notebook = WithThisWeek();
        Assert.Equal(0, Post(notebook, "--yes"));   // colleague@example.com's notebook, example.com inside
        Assert.Equal(1, notebook.Patches);

        Settings(top: "pause_file = \"pause.json\"\n", settings: Fixtures.Settings.Replace("colleague@example.com", "me", StringComparison.Ordinal));
        var mine = WithThisWeek();
        Assert.Equal(2, Post(mine, "--yes"));   // your own notebook, no login_hint, no org_domains: outside
        Assert.Equal(0, mine.Patches);
        Assert.Contains("--allow internal-host-1", error.ToString(), StringComparison.Ordinal);
    }

    // ---- settings and capabilities ----------------------------------------------------------------------------

    [Fact]
    public void The_readers_are_the_notebooks_owner_or_you()
    {
        var config = Config.Load(ConfigPath);
        Assert.Equal(new[] { "colleague@example.com" }, PostGate.Readers(config));
        Settings(top: "login_hint = \"alex.morgan@example.com\"\n", settings: Fixtures.Settings.Replace("colleague@example.com", "me", StringComparison.Ordinal));
        Assert.Equal(new[] { "alex.morgan@example.com" }, PostGate.Readers(Config.Load(ConfigPath)));
        Settings(top: "", settings: Fixtures.Settings.Replace("colleague@example.com", "me", StringComparison.Ordinal));
        Assert.Empty(PostGate.Readers(Config.Load(ConfigPath)));
    }

    [Fact]
    public void The_new_settings_are_read_and_paths_resolved()
    {
        var config = Config.Load(ConfigPath);
        Assert.Equal(PausePath, config.PauseFile);
        Assert.Equal(JournalPath, config.JournalFile);
        Assert.Equal(new[] { "example.com" }, config.OrgDomains);
        Assert.Equal(folder, config.Folder);
    }

    [Fact]
    public void Org_domains_that_arent_a_list_of_names_are_a_settings_error()
    {
        Settings(top: "org_domains = \"example.com\"\n");
        Assert.Equal(2, Cli.Run(["--config", ConfigPath, "pages"], new CliHost { Out = output, Err = error, NotebookFor = (_, _) => WithThisWeek() }));
        Assert.Contains("org_domains", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_new_settings_come_from_the_base()
    {
        File.WriteAllText(Combine("base-config.toml"),
            "pause_file = \"pause.json\"\norg_domains = [\"example.com\"]\njournal_file = \"journal.jsonl\"\n", new UTF8Encoding(false));
        Settings(top: "base = \"base-config.toml\"\n");
        var config = Config.Load(ConfigPath);
        Assert.Equal(PausePath, config.PauseFile);
        Assert.Equal(new[] { "example.com" }, config.OrgDomains);
        Assert.Equal(JournalPath, config.JournalFile);
    }

    [Fact]
    public void Capabilities_are_pause_and_the_outbound_guard()
    {
        Assert.Equal(0, Cli.Run(["capabilities"], new CliHost { Out = output, Err = error }));
        Assert.Equal($"pause{Environment.NewLine}outbound-guard{Environment.NewLine}", output.ToString());
    }

    [Fact]
    public void Allow_flags_belong_to_post_only()
    {
        Assert.Equal(2, Cli.Run(["--config", ConfigPath, "pull", "--allow", "draft"], new CliHost { Out = output, Err = error }));
        Assert.Contains("unrecognized arguments: --allow", error.ToString(), StringComparison.Ordinal);
    }

    /// <summary>A notebook that takes a pause the moment a page is created, as the owner might mid-post.</summary>
    private sealed class PausingNotebook(FakeNotebook inner, Action onCreate) : IOneNote
    {
        public IReadOnlyList<PageInfo> DatedPages() => inner.DatedPages();
        public byte[] Content(string pageId, bool ids = false, bool isNew = false) => inner.Content(pageId, ids, isNew);
        public void Patch(string pageId, IReadOnlyList<PatchChange> changes) => inner.Patch(pageId, changes);

        public string Create(string html)
        {
            var id = inner.Create(html);
            onCreate();
            return id;
        }
    }
}
