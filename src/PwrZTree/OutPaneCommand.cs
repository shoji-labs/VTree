using System.Management.Automation;

namespace PwrZTree;

/// <summary>
/// <c>Out-PwrZTreePane</c>: what <c>Out-Default</c> does, into a terminal
/// pane instead of the console. Objects are formatted by PowerShell's own
/// formatter (<c>Out-String -Stream</c>, at the pane's width, so tables fit
/// it), and each line is written to the pane as a program's output would be.
/// </summary>
/// <remarks>
/// <see cref="PromptLine"/> puts it at the end of a command line's pipeline,
/// where the console host puts <c>Out-Default</c>. A native program whose
/// output reaches it is one PowerShell would give the console, so a
/// <see cref="NativeCommandRoute"/> runs that program in the pane.
/// </remarks>
[Cmdlet(VerbsData.Out, "PwrZTreePane")]
public sealed class OutPaneCommand : PSCmdlet
{
    [ThreadStatic]
    private static Action<string>? _writer;

    [ThreadStatic]
    private static int _width;

    private SteppablePipeline? _format;

    /// <summary>The objects to show.</summary>
    [Parameter(ValueFromPipeline = true)]
    public PSObject? InputObject { get; set; }

    /// <summary>
    /// Sends this thread's pane output to <paramref name="writer"/>, formatted
    /// for <paramref name="width"/> columns, until disposed.
    /// </summary>
    public static IDisposable To(Action<string> writer, int width)
    {
        ArgumentNullException.ThrowIfNull(writer);
        var (previousWriter, previousWidth) = (_writer, _width);
        (_writer, _width) = (writer, Math.Max(20, width));
        return new Restore(() => (_writer, _width) = (previousWriter, previousWidth));
    }

    /// <inheritdoc/>
    protected override void BeginProcessing()
    {
        var format = ScriptBlock.Create("param($width) Out-String -Stream -Width $width");
        _format = format.GetSteppablePipeline(CommandOrigin.Internal, [_width > 0 ? _width : 120]);
        _format.Begin(expectInput: true); // its output comes back from Process/End
    }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        if (InputObject is not null)
        {
            Show(_format!.Process(InputObject));
        }
    }

    /// <inheritdoc/>
    protected override void EndProcessing() => Show(_format!.End());

    /// <inheritdoc/>
    protected override void StopProcessing() => _format?.Dispose();

    private static void Show(Array lines)
    {
        foreach (var line in lines)
        {
            _writer?.Invoke((line is PSObject ps ? ps.BaseObject : line)?.ToString() + "\r\n");
        }
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}
