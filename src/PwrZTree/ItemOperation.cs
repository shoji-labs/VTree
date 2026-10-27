using System.Globalization;
using System.Management.Automation;
using PwrZTree.Terminal;

namespace PwrZTree;

/// <summary>
/// One item operation the user started (Copy, Move, Rename): its thread job
/// and what to say about it while it runs and when it ends ("Nothing
/// happens silently" in CLAUDE.md).
/// </summary>
/// <remarks>
/// <para>
/// Progress is the cmdlet's own: most provider cmdlets write progress
/// records (<c>Copy-Item</c> its files and bytes), which a thread job keeps
/// in <see cref="Job.Progress"/>. The latest record that is not a
/// completion says what the job is doing and how far it is; a cmdlet that
/// reports nothing is simply running. The collections are read, never
/// <c>Receive-Job</c>, so the user's own <c>Receive-Job</c> still gets
/// everything.
/// </para>
/// </remarks>
public sealed class ItemOperation
{
    private const string Eighths = "▁▂▃▄▅▆▇█";

    /// <summary>
    /// An operation <paramref name="verb"/> (<c>Copy</c>) on <paramref name="subject"/>,
    /// towards <paramref name="target"/> (as typed), run by <paramref name="job"/>,
    /// on <paramref name="items"/> items.
    /// </summary>
    public ItemOperation(Job job, string verb, string subject, string target, int items = 1)
    {
        Job = job ?? throw new ArgumentNullException(nameof(job));
        Verb = verb ?? throw new ArgumentNullException(nameof(verb));
        Subject = subject ?? throw new ArgumentNullException(nameof(subject));
        Target = target ?? throw new ArgumentNullException(nameof(target));
        Items = items;
    }

    /// <summary>
    /// How many items it was given. When the cmdlet reports no progress
    /// (<c>Copy-Item</c> with many paths reports none), the items it has
    /// passed through (<c>-PassThru</c>) out of these are the progress.
    /// </summary>
    public int Items { get; }

    /// <summary>The job doing it (also in the user's <c>Get-Job</c>).</summary>
    public Job Job { get; }

    /// <summary>What is done: <c>Copy</c>, <c>Move</c>, <c>Rename</c>.</summary>
    public string Verb { get; }

    /// <summary>What it is done to: an item's name, or <c>3 tagged items</c>.</summary>
    public string Subject { get; }

    /// <summary>Where to, or the new name, as the user typed it.</summary>
    public string Target { get; }

    /// <summary>Whether the job is still at work.</summary>
    public bool IsRunning => Job.JobStateInfo.State is not (JobState.Completed or JobState.Failed or JobState.Stopped);

    /// <summary>
    /// The latest percent the cmdlet reported (0 to 100); else, for several
    /// items, the share of them done so far (never 100 before the end: a
    /// folder's contents pass through too); else null.
    /// </summary>
    public int? Percent => Latest() is { PercentComplete: >= 0 } record ? Math.Min(record.PercentComplete, 100)
        : Items > 1 ? Math.Min(99, Done * 100 / Items)
        : null;

    // Items passed through so far, at most the items given.
    private int Done => Math.Min(Job.Output.Count, Items);

    /// <summary>
    /// The state in OSC 9;4's terms: running (with or without a percent),
    /// done, done with errors (warning: some items failed, the rest went),
    /// failed or stopped (error).
    /// </summary>
    public ProgressState State => Job.JobStateInfo.State switch
    {
        JobState.Failed or JobState.Stopped => ProgressState.Error,
        JobState.Completed when Job.Error.Count > 0 => ProgressState.Warning,
        JobState.Completed => ProgressState.Normal,
        _ => Percent is null ? ProgressState.Indeterminate : ProgressState.Normal,
    };

    /// <summary>
    /// One line about it: while it runs, the cmdlet's own words and percent
    /// (<c>Copy notes.txt → dst: Copying 3 of 120 files ▅ 62%</c>); then
    /// what was done, or why it failed.
    /// </summary>
    public string Describe()
    {
        var towards = Target.Length > 0 ? " → " + Target : string.Empty; // Delete and Prune have none
        var what = $"{Verb} {Subject}{towards}";
        if (IsRunning)
        {
            if (Latest() is not { } record)
            {
                return Items > 1 && Percent is { } share
                    ? $"{what}: {Done.ToString("N0", CultureInfo.CurrentCulture)} of {Items.ToString("N0", CultureInfo.CurrentCulture)} items {Bar(share)}"
                    : what + ": working";
            }

            // All three say something: Copy-Item puts "Copied 343 of 400 files" in
            // the activity and "1.34 GB of 1.56 GB (685 MB/s)" in the status.
            var words = string.Join(" · ", new[] { record.Activity, record.StatusDescription, record.CurrentOperation }
                .Select(s => s?.Trim()).Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.Ordinal));
            var percent = Percent is { } p ? " " + Bar(p) : string.Empty;
            return $"{what}: {(words.Length > 0 ? words : "working")}{percent}";
        }

        var firstError = Job.Error.Count > 0 ? Job.Error[0].ToString() : Job.JobStateInfo.Reason?.Message;
        return State switch
        {
            ProgressState.Error when Job.JobStateInfo.State == JobState.Stopped => $"{what}: stopped",
            ProgressState.Error => $"{what} failed: {firstError}",
            ProgressState.Warning => $"{what}: {Job.Error.Count.ToString(CultureInfo.CurrentCulture)} error(s), the first: {firstError}",
            _ => $"{Past(Verb)} {Subject}{towards}",
        };
    }

    // One cell of eighths and the number: "▅ 62%".
    private static string Bar(int percent) => $"{Eighths[percent * (Eighths.Length - 1) / 100]} {percent.ToString(CultureInfo.CurrentCulture)}%";

    private static string Past(string verb) => verb switch
    {
        "Copy" => "Copied",
        "Make" => "Made",
        _ when verb.EndsWith('e') => verb + "d",
        _ => verb + "ed",
    };

    // The latest progress record still in progress (a completion record says nothing about the work left).
    private ProgressRecord? Latest()
    {
        var records = Job.Progress;
        for (var i = records.Count - 1; i >= 0; i--)
        {
            if (records[i].RecordType != ProgressRecordType.Completed)
            {
                return records[i];
            }
        }

        return null;
    }
}

/// <summary>
/// The terminal's progress indicator (OSC 9;4: the ring on the tab, the
/// taskbar button) for the item operations: while any runs, their average
/// percent (busy when one reports none); a failure turns it red and one
/// with errors orange, and that stays after the last one ends until the
/// next starts (<see cref="Operation"/>). Call on the UI thread.
/// </summary>
public sealed class OperationIndicator(Terminal.Terminal terminal)
{
    private readonly Terminal.Terminal _terminal = terminal ?? throw new ArgumentNullException(nameof(terminal));
    private readonly HashSet<ItemOperation> _ended = [];
    private Operation? _shown;
    private int? _percent = -1; // what was last reported (-1: nothing yet)

    /// <summary>Shows <paramref name="operations"/> (each frame: only changes reach the terminal).</summary>
    public void Update(IReadOnlyCollection<ItemOperation> operations)
    {
        ArgumentNullException.ThrowIfNull(operations);
        var running = operations.Where(o => o.IsRunning).ToList();
        if (running.Count > 0 && _shown is null)
        {
            _shown = _terminal.BeginOperation("PwrZTree");
            _percent = -1;
        }

        foreach (var ended in operations.Where(o => !o.IsRunning && _ended.Add(o)))
        {
            var shown = _shown ??= _terminal.BeginOperation("PwrZTree"); // it ended before a frame saw it run
            if (ended.State == ProgressState.Error)
            {
                shown.Fail();
            }
            else if (ended.State == ProgressState.Warning)
            {
                shown.Warn();
            }
        }

        if (_shown is null)
        {
            return;
        }

        if (running.Count == 0)
        {
            _shown.Dispose(); // green clears; red and orange stay until the next one
            _shown = null;
            _ended.IntersectWith(operations);
            return;
        }

        int? percent = running.All(o => o.Percent is not null) ? (int)running.Average(o => o.Percent!.Value) : null;
        if (percent != _percent)
        {
            _percent = percent;
            if (percent is { } p)
            {
                _shown.Report(p);
            }
            else
            {
                _shown.Indeterminate();
            }
        }
    }
}
