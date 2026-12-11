# onenote-sync

For a team that writes a shared OneNote page each week, one heading per team:

- **pull** keeps the newest pages as files, refreshed within minutes of an edit, for anything that
  reads them (a script, an assistant, a converter to markdown);
- **post** puts your team's section onto the week's page from a markdown file, replacing only your
  section, and creates the week's page if nobody has yet.

```
onenote-sync pull
  wrote  Weekly update 2026-11-09.html (2026-11-09 – Sprint 3)
onenote-sync post 2026-11-09.md          # shows what would change; nothing is posted
onenote-sync post 2026-11-09.md --yes
  posted 'Architecture' to '2026-11-09 – Sprint 3': 7 bullets
```

## Install

Windows (x64) only; nothing else is needed.

1. Download `onenote-sync-<version>-win-x64.zip` from [Releases](https://github.com/gareth-jones-zen/onenote-sync/releases).
2. Unzip it to `%LOCALAPPDATA%\Programs\onenote-sync`.
3. Run the commands below from that folder, or add it to your `PATH`.

It holds two programs: `onenote-sync.exe`, for a console, and `onenote-sync-background.exe`, the
same program with no window, which the logon task runs.

**To upgrade while the watcher runs:** rename `onenote-sync.exe` and `onenote-sync-background.exe` to `.old` (Windows lets you rename a program that's running, but not overwrite it), unzip the new release into the same folder, then run `onenote-sync autostart restart`. That stops the watcher, waits for it to exit and starts the new version, keeping the task as it was. Delete the `.old` files afterwards. If the old watcher hasn't exited after 30 seconds, nothing is started and it carries on as it was.

**It needs Notes.ReadWrite.All** on Microsoft's "Graph Command Line Tools" app for a notebook in
someone else's OneDrive (Notes.ReadWrite reaches only your own). Many organisations need an admin
to approve it: the first `sign-in` shows an "Approval required" screen, where you can ask.

## Commands

```
onenote-sync config                 create the settings file (if missing) and say where it is
onenote-sync sign-in                sign in to Microsoft (once; opens a browser)
onenote-sync pages                  the dated pages in the section, newest last
onenote-sync pull [--dry-run]       write the newest pages to files, where they've changed
onenote-sync status [-n N]          how complete the newest pages are (default 2)
onenote-sync post <file.md>         show what would be posted to your section (changes nothing)
onenote-sync post <file.md> --yes   post it (--force replaces a section changed by hand, or makes a page whose create went unanswered)
onenote-sync watch                  pull on a timer; what autostart runs
onenote-sync autostart on|off|status
onenote-sync capabilities           what this version honours: pause, outbound-guard (one a line)
onenote-sync --version
```

`--config <file>`, before the command, uses another settings file. `post --date yyyy-mm-dd` names
the week's Monday when the file name has no date. `post --allow-term ALIAS` and `post --allow ID`
(each repeatable) send past one finding of the outbound guard, by hand, on the record (below). A
`pull` or `post` run by hand waits for another one already in progress (up to 10 minutes).

**Exit codes:** 0 done; 1 refused or failed; 2 settings, arguments or sign-in, or a post held by a
pause or the outbound guard (nothing posted); 3 another watcher is already running.

## Sharing settings with other tools: `base`

Several tools built on the shared library can keep their common settings in one file, named at the top of each
tool's settings: `base = "base-config.toml"` (relative to the settings file). Then:

- **the base's `[paths]` are variables** for this tool's paths, looked up before the environment: with
  `EA_LOCAL = "%LOCALAPPDATA%/claude-ea"` there, `state_file = "%EA_LOCAL%/onenote-sync-state.json"` works here;
- **its other settings that onenote-sync knows and this file doesn't set are used**, typically `login_hint`,
  `tenant` and `msal_cache`;
- **a table such as `[pull]` or `[post]` applies only if this file has that section too**, its own keys winning.

The loader is background-tools-lib's `PyCompat.BaseSettings`.

## Settings

`%APPDATA%\onenote-sync\config.toml` by default (`--config` or `ONENOTE_SYNC_CONFIG` for another).

```toml
base = "base-config.toml"   # optional: settings shared with other tools
login_hint = "you@example.com"

[notebook]
owner = "colleague@example.com"     # whose OneDrive holds it; "me" for your own
name = "Weekly Team Updates"
section = "Weekly Updates"

[pull]
folder = "~/OneDrive/Weekly updates"
file = "Weekly update {date}.html"  # {date}: the yyyy-mm-dd the page title starts with
newest = 2

[schedule]                          # when `watch` pulls (the shared [schedule] settings: see below)
every_minutes = 15
hours = "07:00-19:00"
days = "Mon-Fri"

[post]
section = "My team"                 # your heading, on the page and in your markdown
headings = ["Executive Summary", "Digital", "My team"]   # for a page this tool creates
sprint_weeks = 2

[status]                            # optional: what `status` reports on (default: [post] headings)
sections = ["Digital", "My team"]
```

Also:
- `msal_cache`: another tool's token cache, to share its sign-in;
- `tenant`: a tenant id, to pin sign-in to one organisation;
- `state_file`, `log_file`, `backups`: by default under `%LOCALAPPDATA%\onenote-sync\`;
- `settle_minutes` (1.6.0, top level, usually in the base): how long after the laptop wakes or you log on a pull
  that fails with a network, sign-in or file-lock error is retried quietly (after 15 s, then every 30 s) before it
  counts as a failure. Default 5; 0 turns it off; a whole number up to 60.
- `[review]` (1.7.0, optional; usually `source = "onenote-sync"` here, with the file from the base): where a notebook
  you can't read is raised (below). `file`, `source`, and `lock` optional, as background-tools-lib's `ReviewSettings`.
  Without it, that's only logged.
- `pause_file` (top level, usually in the base): the pause file `right-hand pause` writes
  (`%EA_LOCAL%/pause.json`). Without it, `post` is never paused.
- `org_domains` (top level, usually in the base): the organisation's email domains, such as `["example.com"]`, for
  the outbound guard. Default none: every reader counts as outside.
- `journal_file` (top level, usually in the base): the activity journal, where a post sent with an override is
  recorded. Without it, an override is only logged.

Paths may use `~` and `%VARIABLES%`; a relative path is relative to the settings file. The file is
read strictly: a key or table given twice is an error, not a silent override.

## Pull

Each of the newest pages is written as OneNote serves its HTML, **only when it differs from the
file already there**, so a watcher polling every 15 minutes writes nothing on a quiet day. The files
are byte for byte what Power Automate's OneNote connector saves, so a flow can be swapped for this
without changing anything downstream.

**One repair (1.0.3): a heading OneNote's export moved to the end goes back where the page shows it.** When
someone pastes content under one of the `[post] headings`, the page still shows it in place, but OneNote's HTML can
leave that heading outside the block holding the others, after everything else, so the pasted content reads as the
previous section's. Pull moves such a heading back, in the `headings` order, before the next heading that's there,
and gives it the "bare" list just above that heading (a list straight after another list, with no heading of its
own). It logs `repaired` when it does. A page with nothing out of place is still written byte for byte as served.

**Pages are found by the date their title starts with** (`2026-11-09 – Sprint 3`), never by
OneNote's dates: a page copied from a template keeps the template's `lastModifiedDateTime` (pages
from November 2026 reported November 2024), and ordering by creation date put an untitled page
first. Untitled pages and a `TEMPLATE` page are ignored.

**A notebook you can't read is skipped, not failed (1.7.0).** When the notebook isn't among those you can open (not
shared with you, or renamed), its section is missing, or Graph answers 403 with the permission held or 404, a pull
writes nothing and logs `<notebook> / <section>: access refused, skipped: ...` (again at most hourly). With `[review]`
set, one `access/refused` item is raised (queue source `access`, shared with the other tools that read someone else's
content, so one review guide covers them all; fields `tool`, `name`, `reason`, `since`, `fix`): raised once, not
again while it stays unreadable even if you've cleared it, and cleared when the notebook reads again or the settings
name another. The watcher never notifies it or counts it as a failed pull. What's refused is remembered in
`onenote-sync-access-refused.json` beside `state_file` (background-tools-lib's `AccessRefusals`). `pull --dry-run`
only logs it; `post`, `pages` and `status` still stop with the error, as a person running them wants. A missing
permission, a lapsed sign-in or the network fails as before.

## Status

`onenote-sync status` says how complete the newest pages are, newest first: which sections have text
under them, which are empty and which have no heading at all. A page written by several people is never
formally finished, so the newest page is reported as current and every older one as final.

```
onenote-sync status -n 3
  2026-11-16 (current, still updating): 4 of 5 sections filled - Service empty
  2026-11-09 (final): 5 of 5 sections filled
  2026-11-02 (final): 4 of 5 sections filled - Digital missing
```

It reads the pages from OneNote, with pull's repair, so it's as current as the page.

**What counts:**
- **A section's heading** is a bold paragraph (any size) whose text starts with the section's name, so
  "Digital Tribe Update:" counts as Digital.
- **Its text** runs to the next section heading, or to one of `[post] headings` that isn't reported
  ("Executive Summary").
- **Bold sub-headings** ("Highlights:") are part of the section they're in, but aren't content: a section
  with only "Highlights:" under it is empty.
- **A section named twice on a page** (a summary at the top, the detail further down) counts as filled if
  either has text.

`[status] sections` lists the sections to report; without it, every `[post] heading` is reported.

## Post

Your markdown needs a `# <section>` heading with bullets under it: `- **Topic** - text`, with
*italics*, and nested bullets indented two spaces. Anything after the next heading or a `---` rule
is never posted, so review notes can sit underneath.

**Without `--yes` it only shows what would change.** With it, in order, stopping at the first problem:

1. **It refuses a file still marked `[DRAFT]`.**
2. **It finds the week's page** by the date in the file name (or `--date`). **If there isn't one, it
   creates it**: titled `yyyy-mm-dd – Sprint N`, with your `headings`. N comes from the pages before
   it: a sprint that has had `sprint_weeks` weekly pages is over, so the new page starts the next one.
   If the previous week's page is missing it stops rather than guess. **Check the title in the
   dry run when sprint numbering restarts** (a new year, say): it can't know that. **A page it
   creates goes at the bottom of the section**, because Graph adds new pages at the end and can't
   move them, **and it shows as untitled until someone opens it**, in OneNote and to Graph. So open
   it and drag it to the top; the tool says so each time. It records the new page's id straight
   away, so until the title shows, `post` and `pull` find it by that id (checking the date in its
   HTML title) and never create the week's page twice.
3. **It finds your heading and what's under it.** One list, or nothing, can be replaced. A section
   with more (Highlights / Challenges lists, a table) is left for you to edit in OneNote.
4. **It stops if your section was changed by hand** since it last posted there (or holds anything,
   if it never has), and shows the difference. `--force` replaces it anyway.
5. **It saves the page's HTML to `backups`**, then replaces only your list.
6. **It reads the page back:** your section must read exactly as posted, and every other section as
   it was. Otherwise it says so, and where the backup is.

Before the page is created and before your list is replaced, **the write door** decides whether it may go: see
[Pause and the outbound guard](#pause-and-the-outbound-guard).

**OneNote sometimes takes the heading with the list it replaces.** It keeps some headings inside the
list that follows them. That happened on a real weekly page and not on others, so after replacing,
post checks for your heading and puts it back if it's gone. OneNote's API has no delete, and an
empty replacement is refused, so this is the only way to replace a list wholesale.

**A change is never sent twice.** Reads are retried after a 429, a 5xx or a dropped connection (five
tries in all), but a change (a PATCH, or a new page) is sent again only after a 429, which is refused
before it's looked at, or a connection that never opened. A 4xx is a refusal: nothing changed. After
a 5xx, a timeout or a dropped connection it may have been applied, so it isn't resent: a lost reply
to a PATCH is settled by reading the page back (step 6), and a lost reply to a new page stops the
post. Because such a page would be listed untitled and its id never came back, the week is recorded
in `<state file>.unconfirmed-pages.json` (`state.unconfirmed-pages.json` beside `state.json`), and
every later `post` for that week stops, preview included, rather than create the page twice: look
at the bottom of the section in OneNote, and if the page is there, open it (that gives it its title)
and run again; if it isn't, run again with `--force` to create it. The record clears itself when
the week's page is found or made. A page the tool has just created can answer "not found" for a few
seconds; it waits.

## Pause and the outbound guard

`post --yes` is the only thing onenote-sync writes to OneNote, and it's always run by hand; `pull`, `pages`,
`status` and the watcher only read, and are never held. Each of post's writes (creating the week's page, replacing
your list) first asks background-tools-lib's write door, which runs the pause and then the outbound guard. A held
post exits 2 with nothing posted, and prints why.

**The pause** (`pause_file`). Under a soft pause (`right-hand pause`), a post you run by hand goes, with a line
saying so ("...: this goes because you ran it by hand."). A hard pause (`right-hand pause --hard`), for everything
or for `onenote-sync` alone, refuses it: "`right-hand resume` first". A pause file that's there but won't read
refuses it too (fail closed). A pause taken between creating the week's page and replacing your list stops the
list; the empty page is found by the next post.

**The outbound guard** reads its tiers from the settings file's folder: `outbound-guard-kit.toml` (required: the
kit writes it), an organisation's `outbound-guard-<word>.toml` and your own `outbound-guard.toml` (both optional).
It checks your section as it's about to be posted (the HTML of your list) and holds it for a need-to-know term or a
mis-hearing of one, a personnel phrase, a secret, a draft marker, and personal data or an internal host name when
the page's readers count as outside. **The readers are the notebook's owner** (`[notebook] owner`, or your
`login_hint` when it's `me`): a notebook in an organisation member's OneDrive is shared inside the organisation, so
with `org_domains` set it's checked as internal; with neither known, as external. A tier that won't read, or a
missing kit tier, holds every post, naming the file but not what's in it.

What's held is named by alias or rule, never the term, with the line masked:

```
onenote-sync post 2026-11-09.md --yes
outbound guard (internal): held, nothing sent: 1 finding:
  need-to-know code name A: body line 3: "█████ - design done"   (--allow-term "code name A" to send it anyway)
```

**An override is per post, per finding, and only by hand:** `--allow-term "code name A"` or `--allow secret-1`
(each repeatable) with `--yes`; never from settings. The post then goes, says what was overridden, and writes one
journal line per override (`what = "override"`, `by = "hand"`, the finding's kind and handle, the page with any
term redacted, a SHA-256 of what was sent). An `--allow` that matches nothing is said so, and changes nothing.

**The preview shows the same**, without holding or logging anything: the pause line and the guard's findings, as
`--yes` would meet them.

**Nothing onenote-sync prints or logs carries a term.** post's own lines that quote the markdown or the page (the
preview, the difference when your section was changed by hand, a read-back that differs) have each term, heard form
and pattern replaced by `[alias]`. What's posted to OneNote is your text as written.

**Capabilities:** `onenote-sync capabilities` prints `pause` and `outbound-guard`, for `right-hand pause status`.

## Keeping it current: `watch` and `autostart`

```
onenote-sync autostart on       # watch at every logon, and start it now
onenote-sync autostart status
onenote-sync autostart off
onenote-sync watch              # the same loop, in a console
```

`watch` pulls every `every_minutes`, within `hours`, on `days`: `[schedule]` (1.4.0), the shared scheduling settings from
background-tools-lib (its README, "[schedule]: the shared scheduling settings"), the same keys in every tool. It's a
watcher, so `daily_at` and `after_unlock_minutes` don't apply. **Defaults:** every 15 minutes, 07:00-19:00, Mon-Fri. The
settings are re-read at each pull, so a change takes effect from the next one; `autostart status` says if the
registered task no longer matches. **Until 1.4.0** these were `[pull]` `every_minutes`, `hours` and `weekdays`
(`weekdays = false` is `days = "Mon-Sun"`): still read, with a log line at start saying they're the old form; a file
with both is refused.

- **One watcher per settings file.** A second one exits at once, with code 3.
- **It never opens a browser.** A lapsed sign-in is logged and notified at once, and it keeps trying
  until someone runs `sign-in`.
- **A failure is notified only after three in a row**, and once until a pull succeeds: a single
  dropped connection that the next run gets past isn't something to act on.
- **Just after a wake or logon it retries in the loop** (1.6.0): for `settle_minutes` (default 5) a network,
  sign-in or file-lock failure is retried after 15 s, then every 30 s, logged as `settle: held, not notified: ...`,
  not notified or counted. If it's still failing once the window has passed, it's handled as above, with "(also
  failing since 08:44, just after waking)" added. Graph or OneNote throttling (a 429, or a 503 with a Retry-After;
  every tool runs at once on a wake) is held the same way (1.7.2); a write whose answer was lost is still never sent
  again. Any other failure is handled at once, as before. From 1.7.3 the tools share a cap of three Outlook requests
  in flight at once (background-tools-lib's); onenote-sync calls only OneNote, which isn't Outlook's, so it's never
  held by it.
- **It logs `alive` hourly.** A silent log means a stuck watcher, not a quiet page.

**`autostart on`** copies both programs to `%LOCALAPPDATA%\Programs\onenote-sync` (unless they're
running from there already) and registers a Task Scheduler task, `onenote-sync watch`:
- it runs as you, only while you're logged on, with no admin rights;
- it catches up a missed start, restarts the watcher after a crash, and is never stopped for
  running too long;
- it runs `onenote-sync-background.exe --config <settings> watch` directly, so there's no window,
  and stopping the task stops the watcher.

When Task Scheduler refuses a change, or the task belongs to another copy, `autostart` prints the reason on one line
(with "Run `autostart on` again in a minute." where retrying may help) and exits 1 (1.7.1).

## Building

It's .NET 11, published as Native AOT. It needs [background-tools-lib](https://github.com/gareth-jones-zen/background-tools-lib)
checked out beside this repository (or set the `BackgroundToolsLib` property to a checkout elsewhere), then:

```
dotnet test -c Release
dotnet publish src/OneNoteSync.Console -c Release -r win-x64 -o out
dotnet publish src/OneNoteSync.Background -c Release -r win-x64 -o out
```

The tests use a fake notebook that applies PATCHes as OneNote does, including dropping a heading.
A tag `v*` builds and publishes a release.
