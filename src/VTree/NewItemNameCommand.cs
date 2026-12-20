using System.Management.Automation;

namespace VTree;

/// <summary>
/// <c>New-ItemName</c>: the new names a rename line gives items, in
/// ZTreeWin's rename language or in PowerShell (CLAUDE.md, "The rename
/// language"; spec §3.3). Nothing is renamed: pipe it to <c>Rename-Item</c>,
/// whose <c>-LiteralPath</c> and <c>-NewName</c> bind by property name.
/// </summary>
/// <example>
/// <code>$Tagged | New-ItemName '*&lt;_&gt;:001:.*' | Rename-Item</code>
/// <code>Get-ChildItem *.jpeg | New-ItemName '"jpeg"jpg"E' | Rename-Item -WhatIf</code>
/// <code>New-ItemName '*&lt;_&gt;:001:.*' -Translate</code>
/// </example>
[Cmdlet(VerbsCommon.New, "ItemName", DefaultParameterSetName = Items, HelpUri = "https://shoji-labs.github.io/docs/vtree/new-itemname")]
[OutputType(typeof(RenamedItem), ParameterSetName = [Items])]
[OutputType(typeof(string), ParameterSetName = [TranslateOnly])]
public sealed class NewItemNameCommand : PSCmdlet
{
    private const string Items = "Items";
    private const string TranslateOnly = "Translate";

    private readonly List<PSObject> _items = [];

    /// <summary>The rename line: a ZTreeWin mask or find and replace (<c>|</c> chains them), or PowerShell (<c>-replace …</c>, <c>'…' -f …</c>, <c>{ … }</c>).</summary>
    [Parameter(Mandatory = true, Position = 0)]
    [ValidateNotNullOrEmpty]
    public string Mask { get; set; } = string.Empty;

    /// <summary>The items (from <c>Get-Item</c>, <c>Get-ChildItem</c>, <c>$Tagged</c>), or their paths.</summary>
    [Parameter(ValueFromPipeline = true, ParameterSetName = Items)]
    public PSObject[] InputObject { get; set; } = [];

    /// <summary>Only the PowerShell the line runs as (ZTreeWin's syntax translated): learn the PowerShell for a mask.</summary>
    [Parameter(Mandatory = true, ParameterSetName = TranslateOnly)]
    public SwitchParameter Translate { get; set; }

    /// <summary>When a countdown runs out at an item, the number it goes on from: index (from 0) → number.</summary>
    [Parameter(ParameterSetName = Items)]
    public System.Collections.Hashtable? Restart { get; set; }

    /// <inheritdoc/>
    protected override void BeginProcessing()
    {
        if (Translate)
        {
            WriteObject(Run(() => RenamePlan.Translate(SessionState, Mask))?.Expression);
        }
    }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        foreach (var input in InputObject)
        {
            if (input?.BaseObject is string path)
            {
                _items.AddRange(InvokeProvider.Item.Get(path)); // a path, wildcards and all, as Get-Item takes it
            }
            else if (input is not null)
            {
                _items.Add(input);
            }
        }
    }

    /// <inheritdoc/>
    protected override void EndProcessing()
    {
        if (Translate)
        {
            return;
        }

        // All items first: the counter's x is their count.
        var plan = new RenamePlan(Mask, _items);
        foreach (System.Collections.DictionaryEntry restart in Restart ?? [])
        {
            plan.Restarts[LanguagePrimitives.ConvertTo<int>(restart.Key)] = LanguagePrimitives.ConvertTo<long>(restart.Value);
        }

        if (Run(() => plan.Compute(SessionState)) is { } renamed)
        {
            WriteObject(renamed, enumerateCollection: true);
        }
    }

    // Failures as PowerShell errors: an invalid mask, a countdown that ran out (its item the target).
    private T? Run<T>(Func<T> work) where T : class
    {
        try
        {
            return work();
        }
        catch (RenameSequenceException ex)
        {
            ThrowTerminatingError(new ErrorRecord(ex, "SequenceBelowZero", ErrorCategory.LimitsExceeded, ex.Index)
            {
                ErrorDetails = new ErrorDetails($"{ex.Message}: give the number to go on from with -Restart @{{ {ex.Index} = <number> }}"),
            });
        }
        catch (InvalidOperationException ex)
        {
            ThrowTerminatingError(new ErrorRecord(ex, "InvalidMask", ErrorCategory.InvalidArgument, Mask));
        }

        return null;
    }
}
