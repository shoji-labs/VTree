using System.Management.Automation;

namespace PwrZTree;

/// <summary>An item and the name a rename line gives it, ready for <c>| Rename-Item</c>.</summary>
/// <param name="PSPath">The item.</param>
/// <param name="Name">Its name now.</param>
/// <param name="NewName">Its new name (binds to <c>Rename-Item -NewName</c> by property name).</param>
/// <param name="Expression">The PowerShell the line was run as.</param>
public sealed record RenamedItem(string PSPath, string Name, string NewName, string Expression)
{
    /// <summary>
    /// The item's path, wildcards escaped. <c>Rename-Item</c> binds a piped
    /// object to <c>-Path</c> through its text before it tries
    /// <c>-LiteralPath</c> by property name (measured, pwsh 7.6: a custom
    /// object with <c>PSPath</c> or <c>LiteralPath</c> was taken as the text
    /// <c>@{PSPath=…}</c>), as <c>Get-Item | Rename-Item</c> works through a
    /// file's text; escaped, a name with <c>[</c> is still itself.
    /// </summary>
    public override string ToString() => WildcardPattern.Escape(PSPath);
}

/// <summary>
/// The new names a rename line gives items (CLAUDE.md, "The rename
/// language"), before anything is renamed: for <c>New-ItemName</c>, and for
/// <c>R</c>, <c>Ctrl-R</c> and Copy/Move's "as:", which compute them in the
/// global space (<see cref="Compute"/> is called there with its session) to
/// preview, confirm, and find a countdown that runs out.
/// </summary>
/// <param name="line">The line as typed (ZTreeWin's syntax or PowerShell).</param>
/// <param name="items">The items, in order (the counter's order).</param>
public sealed class RenamePlan(string line, IReadOnlyList<PSObject> items)
{
    /// <summary>The line as typed.</summary>
    public string Line { get; } = line ?? throw new ArgumentNullException(nameof(line));

    /// <summary>The items.</summary>
    public IReadOnlyList<PSObject> Items { get; } = items ?? throw new ArgumentNullException(nameof(items));

    /// <summary>The sequence numbers the user gave when a countdown ran out: item index → number (spec §3.3.3).</summary>
    public Dictionary<int, long> Restarts { get; } = [];

    /// <summary>The other pane's container (<c>%j6</c>); none until the screen splits.</summary>
    public string? OtherContainer { get; init; }

    /// <summary>The clock when the operation started (<c>$Date</c>).</summary>
    public DateTime Date { get; init; } = DateTime.Now;

    /// <summary>
    /// Every item's new name, computed in <paramref name="session"/>. Throws
    /// <see cref="InvalidOperationException"/> for an invalid mask and
    /// <see cref="RenameSequenceException"/> when a countdown runs out
    /// (give the next number in <see cref="Restarts"/> and compute again).
    /// </summary>
    public IReadOnlyList<RenamedItem> Compute(SessionState session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var language = RenameLanguage.Load(session);
        var translation = language.Translate(Line);
        var counter = new RenameCounter();
        foreach (var (index, value) in Restarts)
        {
            counter.Restart(index, value);
        }

        var renamed = new List<RenamedItem>(Items.Count);
        for (var i = 0; i < Items.Count; i++)
        {
            var item = Items[i];
            var context = new RenameContext(item.Properties["PSParentPath"]?.Value as string ?? string.Empty, OtherContainer) { Drive = DriveOf(item) };
            var name = item.Properties["PSChildName"]?.Value as string ?? item.Properties["Name"]?.Value as string ?? item.ToString();
            var newName = language.NameFor(translation, item, i, Items.Count, Date, counter, context);
            renamed.Add(new RenamedItem(item.Properties["PSPath"]?.Value as string ?? name, name, newName, translation.Expression));
        }

        return renamed;
    }

    /// <summary>The PowerShell <see cref="Line"/> runs as, without items (for the prompt, and <c>New-ItemName -Translate</c>).</summary>
    public static RenameTranslation Translate(SessionState session, string line)
    {
        ArgumentNullException.ThrowIfNull(session);
        return RenameLanguage.Load(session).Translate(line);
    }

    // %v: a file system drive's volume label, else the drive's description.
    private static RenameDrive DriveOf(PSObject item)
    {
        if (item.Properties["PSDrive"]?.Value is not PSDriveInfo drive)
        {
            return new RenameDrive(string.Empty);
        }

        // A drive letter's volume (C:\); a share or a Unix root has no label of its own.
        if (drive.Provider.Name == "FileSystem" && OperatingSystem.IsWindows() && drive.Root.Length >= 2 && drive.Root[1] == ':'
            && new DriveInfo(drive.Root[..1]) is { IsReady: true } volume)
        {
            return new RenameDrive(volume.VolumeLabel);
        }

        return new RenameDrive(drive.Description ?? string.Empty);
    }
}
