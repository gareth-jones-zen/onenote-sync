using PyCompat;

namespace OneNoteSync;

public sealed record PullResult(IReadOnlyList<string> Written, int Unchanged)
{
    /// <summary>The notebook couldn't be read (1.7.0): nothing was pulled, and that's not a failure.</summary>
    public bool Refused { get; init; }
}

/// <summary>Pull writes each of the newest pages' HTML (as OneNote serves it, without element ids) to [pull] file,
/// only when it differs from what's there, so a watcher polling every 15 minutes writes nothing on a quiet day. The
/// bytes are exactly what Power Automate's OneNote connector saved (checked 10 Nov 2026), so anything converting
/// them carries on unchanged, with one exception (1.0.3): a [post] heading OneNote's export left at the end of the
/// page goes back where the page shows it (PageRepair). A page with nothing out of place is written as served.</summary>
public static class Pull
{
    public static PullResult Run(Config config, IOneNote notebook, bool dryRun = false, Action<string>? log = null)
    {
        log ??= Console.WriteLine;
        var settings = config.Pull ?? throw new UsageException($"{config.Path} has no [pull] section.");
        // A notebook this person can't read (1.7.0: not shared with them, or a 403 or 404 from Graph with the
        // permission held) is a logged skip and one access/refused review item, raised once and cleared when it reads
        // again; never a failure or a notification. A dry run only logs it.
        IReadOnlyList<PageInfo> listed;
        try
        {
            listed = Recorded.DatedPages(notebook, config.StateFile);
        }
        catch (Exception error) when (Refusal(notebook, error) is { } why)
        {
            if (dryRun)
                log($"{config.NotebookName}: can't be read, skipped: {why}");
            else
                Refusals(config, log).Refused(config.NotebookName, why, what: $"the {config.Notebook} notebook ({config.Section})");
            return new PullResult([], 0) { Refused = true };
        }
        if (!dryRun)
        {
            var refusals = Refusals(config, log);
            refusals.Retain([config.NotebookName]);   // a notebook or section since renamed in the settings
            refusals.Readable(config.NotebookName);
        }
        var pages = Py.From(listed, -settings.Newest);
        var written = new List<string>();
        var unchanged = 0;
        var headings = config.Post?.Headings ?? [];
        foreach (var item in pages)
        {
            var target = PyPath.Pure(Path.Combine(settings.Folder, FileName(settings.File, item.Date)));
            var (html, moved) = PageRepair.Repair(notebook.Content(item.Id), headings);
            if (moved.Count > 0)
                log($"repaired  {Path.GetFileName(target)}: {string.Join(", ", moved)} put back in place (OneNote's export had moved it to the end)");
            if (File.Exists(target) && File.ReadAllBytes(target).AsSpan().SequenceEqual(html))
            {
                unchanged++;
                continue;
            }
            if (!dryRun)
            {
                // Replaced in one step, retried while OneDrive or the indexer has it open, named if it still can't.
                WinBackground.AtomicFile.Write(target, html, "the pulled page");
            }
            written.Add(target);
            log($"{(dryRun ? "would write" : "wrote")}  {Path.GetFileName(target)} ({item.Title})");
        }
        log($"pull: {written.Count} written, {unchanged} unchanged");
        return new PullResult(written, unchanged);
    }

    /// <summary>Why the notebook can't be read by this person, or null for any other failure (thrown as before: a
    /// missing permission, a lapsed sign-in, the network): not among the notebooks they can open (or its section
    /// missing), or Graph's 403 with the permission held, or a 404.</summary>
    internal static string? Refusal(IOneNote notebook, Exception error)
    {
        switch (error)
        {
            case NotebookMissingException:
                return error.Message;
            case M365Graph.GraphRequestException:
                var explained = notebook is GraphNotebook { Graph: { } graph }
                    ? graph.Explain(error, GraphNotebook.Scopes, new M365Graph.PermissionContext("onenote-sync"))
                    : null;
                return M365Graph.AccessRefusal.Reason(error, explained);
            case OneNoteException { Status: 403 or 404 } refused:
                return $"refused with {refused.Status}: {PyStr.Head(refused.Message, 160)}";
            default:
                return null;
        }
    }

    /// <summary>background-tools-lib's AccessRefusals: what's refused is remembered beside the state file, and raised
    /// in [review] (only logged without one).</summary>
    internal static ReviewQueue.AccessRefusals Refusals(Config config, Action<string> log)
    {
        ReviewQueue.QueueFile? queue = null;
        try
        {
            queue = config.Review?.Open();
        }
        catch (ArgumentException error)
        {
            log($"[review] can't be opened, so access items aren't raised: {error.Message}");
        }
        return new ReviewQueue.AccessRefusals("onenote-sync", ReviewQueue.AccessRefusals.Beside(config.StateFile, "onenote-sync"), queue, log);
    }

    /// <summary>file.format(date=date): "{date}" filled in, "{{" and "}}" for a literal brace, and any other field
    /// an error, as Python's str.format raised one.</summary>
    public static string FileName(string template, string date)
    {
        var result = new System.Text.StringBuilder();
        for (var i = 0; i < template.Length; i++)
        {
            var c = template[i];
            if (c == '{' && i + 1 < template.Length && template[i + 1] == '{')
            {
                result.Append('{');
                i++;
            }
            else if (c == '}' && i + 1 < template.Length && template[i + 1] == '}')
            {
                result.Append('}');
                i++;
            }
            else if (c == '{')
            {
                var close = template.IndexOf('}', i);
                var field = close < 0 ? null : template[(i + 1)..close];
                if (field != "date")
                    throw new UsageException($"[pull] file {Py.ReprString(template)} can only use {{date}}.");
                result.Append(date);
                i = close;
            }
            else if (c == '}')
                throw new UsageException("Single '}' encountered in format string");
            else
                result.Append(c);
        }
        return result.ToString();
    }
}
