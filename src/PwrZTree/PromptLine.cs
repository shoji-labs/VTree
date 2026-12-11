using System.Management.Automation;
using System.Management.Automation.Runspaces;
using Microsoft.PowerShell.Commands;
using PSPowerShell = System.Management.Automation.PowerShell;

namespace PwrZTree;

/// <summary>
/// ZTW's eXecute, PowerShell's way (CLAUDE.md, rule 5 and "Input: browse
/// focus and prompt focus"): the user's real prompt and PSReadLine read a
/// command line, and it runs in the user's runspace exactly as the console
/// host runs what is typed at the prompt.
/// </summary>
/// <remarks>
/// <para>
/// Call on the runspace's pipeline thread: in PwrZTree, a
/// <see cref="ConsoleSpace"/>'s thread, never the UI thread. PSReadLine gets
/// its keys from <see cref="PromptInput"/> (or, without it, from the
/// console, with its input lent: <c>Terminal.LendInput</c>).
/// </para>
/// <para>
/// <see cref="Read"/> draws the user's <c>prompt</c> (oh-my-posh, Starship
/// or their own function) and calls <c>PSConsoleReadLine.ReadLine</c>:
/// their key bindings, history, Tab completion and predictions. While it
/// reads, Esc on an empty line means "back to the tree"; the user's own Esc
/// binding is put back afterwards. Without PSReadLine, a plain line is read.
/// </para>
/// <para>
/// <see cref="Run(string)"/> is the host's own recipe: the line as a script in the
/// current scope, then <c>Out-Default</c>, with every stream merged into
/// output. Because <c>Out-Default</c> is downstream, a native program keeps
/// the real console (verified: it reports neither input nor output
/// redirected), so interactive programs work as at the prompt.
/// </para>
/// </remarks>
public sealed class PromptLine
{
    // Set by the Esc handler; read and cleared after ReadLine returns.
    private const string LeaveVariable = "global:__PwrZTreeLeavePrompt";

    private const string ReadScript = """
        $readLine = [Microsoft.PowerShell.PSConsoleReadLine]
        # The handlers this read replaces, put back exactly afterwards: Emacs mode
        # (Linux's default) binds Escape as a chord prefix, ChordFirstKey, which no
        # -Function can set again. $null when PSReadLine's table is not there.
        $table = $readLine.GetField('_dispatchTable', 'NonPublic,Instance')?.GetValue($readLine.GetField('_singleton', 'NonPublic,Static')?.GetValue($null))
        $replaced = @{}
        if ($table) {
            foreach ($key in @($table.Keys)) {
                if ($key.ToString() -in 'Escape', 'F24') { $replaced[$key] = $table[$key] }
            }
        }
        $escape = Get-PSReadLineKeyHandler -Chord Escape | Select-Object -First 1
        # F24 does nothing: PwrZTree hands it to PSReadLine's key thread after an interrupted read.
        Set-PSReadLineKeyHandler -Chord F24 -BriefDescription 'PwrZTree' -ScriptBlock { }
        Set-PSReadLineKeyHandler -Chord Escape -BriefDescription 'PwrZTree' -Description 'Empty line: back to the tree' -ScriptBlock {
            $line = $null; $cursor = $null
            [Microsoft.PowerShell.PSConsoleReadLine]::GetBufferState([ref]$line, [ref]$cursor)
            if ($line.Length -eq 0) {
                Set-Variable -Name __PwrZTreeLeavePrompt -Scope Global -Value $true
                [Microsoft.PowerShell.PSConsoleReadLine]::AcceptLine()
            } else {
                [Microsoft.PowerShell.PSConsoleReadLine]::RevertLine()
            }
        }
        try {
            # The overload with a CancellationToken (2.1: runspace, intrinsics, token;
            # 2.3: ..., token, lastRunStatus), so PwrZTree can interrupt the read;
            # $null for anything else.
            $method = $readLine.GetMethods() | Where-Object { $_.Name -eq 'ReadLine' -and $_.GetParameters().ParameterType.Name -contains 'CancellationToken' } | Select-Object -First 1
            $arguments = [object[]]::new($method.GetParameters().Count)
            $arguments[0] = [runspace]::DefaultRunspace # this runspace, not $Host's: a console runspace shares the user's host
            $arguments[1] = $ExecutionContext
            $arguments[2] = $args[0]
            $method.Invoke($null, $arguments)
        }
        finally {
            Remove-PSReadLineKeyHandler -Chord F24
            Remove-PSReadLineKeyHandler -Chord Escape
            if ($table) {
                foreach ($key in $replaced.Keys) { $table[$key] = $replaced[$key] }
            } elseif ($escape -and $escape.Function -ne 'CustomAction') {
                Set-PSReadLineKeyHandler -Chord Escape -Function $escape.Function
            }
        }
        """;

    private readonly SessionState _session;

    /// <summary>A prompt line for the runspace of <paramref name="session"/>.</summary>
    public PromptLine(SessionState session) => _session = session ?? throw new ArgumentNullException(nameof(session));

    /// <summary>Whether PSReadLine reads the line (else a plain console line).</summary>
    public bool UsesPSReadLine => _session.InvokeCommand.InvokeScript(
        "[bool]('Microsoft.PowerShell.PSConsoleReadLine' -as [type]) -or [bool](Import-Module PSReadLine -PassThru -ErrorAction Ignore)")
        .FirstOrDefault()?.BaseObject is true;

    /// <summary>
    /// Shows the user's prompt and reads one command line; null when the
    /// user leaves (Esc on an empty line). The cursor must be where the
    /// prompt goes.
    /// </summary>
    public string? Read(CancellationToken cancellation = default)
    {
        Interrupted = false;
        LastPrompt = PromptText();
        if (Output is { } output)
        {
            output(LastPrompt);
        }
        else
        {
            lock (OutputLock ?? new object())
            {
                Console.Write(LastPrompt);
            }
        }

        if (!UsesPSReadLine)
        {
            return Console.ReadLine();
        }

        _session.PSVariable.Remove(LeaveVariable);
        var line = _session.InvokeCommand.InvokeScript(ReadScript, cancellation).FirstOrDefault()?.BaseObject as string ?? string.Empty;
        if (cancellation.IsCancellationRequested && _session.PSVariable.GetValue(LeaveVariable) is not true)
        {
            Interrupted = true; // cut short (a click elsewhere): not a line, nothing to run
            return null;
        }
        if (_session.PSVariable.GetValue(LeaveVariable) is true)
        {
            _session.PSVariable.Remove(LeaveVariable);
            return null;
        }

        return line;
    }

    /// <summary>
    /// Runs <paramref name="line"/> in the user's runspace as the console host
    /// would, adds it to the session's history, and returns whether it
    /// succeeded (<c>$?</c>). Ctrl-C stops the command, not the UI.
    /// </summary>
    public bool Run(string line) => Run(line, addToHistory: true);

    /// <summary><see cref="Run(string)"/>, recording the line in the session's history or not (a command PwrZTree typed for the user, as <c>ef</c> for E).</summary>
    public bool Run(string line, bool addToHistory) => Run(line, sink: null, error => Console.Error.WriteLine(error), addToHistory);

    /// <summary>
    /// Runs <paramref name="line"/> like <see cref="Run(string)"/>, with its
    /// output, errors and other streams written into a terminal pane
    /// (<paramref name="pane"/>, <paramref name="width"/> columns) by
    /// <see cref="OutPaneCommand"/> instead of <c>Out-Default</c>, in colour
    /// (<c>$PSStyle.OutputRendering</c> is <c>Ansi</c> meanwhile).
    /// </summary>
    public bool Run(string line, Action<string> pane, int width) => Run(line, pane, width, addToHistory: true);

    /// <summary>
    /// <see cref="Run(string, Action{string}, int)"/>, recording the line in
    /// the session's history or not (a profile loaded for a console is not
    /// something the user typed).
    /// </summary>
    public bool Run(string line, Action<string> pane, int width, bool addToHistory)
    {
        ArgumentNullException.ThrowIfNull(pane);
        using var output = OutPaneCommand.To(pane, width);
        var rendering = _session.InvokeCommand.InvokeScript("$PSStyle.OutputRendering").FirstOrDefault();
        _session.InvokeCommand.InvokeScript("$PSStyle.OutputRendering = 'Ansi'");
        try
        {
            return Run(line, new CmdletInfo("Out-PwrZTreePane", typeof(OutPaneCommand)), error => pane(error + "\r\n"), addToHistory);
        }
        finally
        {
            _session.InvokeCommand.InvokeScript("param($r) $PSStyle.OutputRendering = $r", rendering);
        }
    }

    /// <summary>
    /// The prompt shown for the last <see cref="Read"/>, as the user's prompt
    /// function made it (colours and all): a pane echoes it with the command
    /// line, so it reads like a console session.
    /// </summary>
    public string LastPrompt { get; private set; } = string.Empty;

    /// <summary>
    /// Held while the prompt is written to the console. PSReadLine's own
    /// writes hold it too (<see cref="PromptInput.OutputLock"/>), so a UI
    /// frame drawn on another thread never lands in the middle of them.
    /// </summary>
    public object? OutputLock { get; set; }

    /// <summary>Where the prompt's text is written (the console's pane: PSReadLine draws there too), or null for the console.</summary>
    public Action<string>? Output { get; set; }

    /// <summary>The last <see cref="Read"/> was cut short by its token (it returned null).</summary>
    public bool Interrupted { get; private set; }

    /// <summary>
    /// The history entry the last <c>Run</c> added to this runspace's
    /// <c>Get-History</c>, or null (a blank line, or not recorded).
    /// </summary>
    public HistoryInfo? LastHistory { get; private set; }

    /// <summary>
    /// Adds <see cref="LastHistory"/> to <paramref name="session"/>'s
    /// <c>Get-History</c> (<c>Add-History</c>: its command line, status and
    /// times; the next Id there), once: an eXecute console's commands are the
    /// user's history too (rule 5). Call on that session's pipeline thread.
    /// </summary>
    public void CopyLastHistoryTo(SessionState session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (LastHistory is { } entry)
        {
            LastHistory = null;
            session.InvokeCommand.InvokeScript("param($entry) $entry | Add-History", entry);
        }
    }

    /// <summary>Whether a command is running.</summary>
    public bool IsRunning => _running is not null;

    /// <summary>Stops the running command (from any thread): Ctrl-C.</summary>
    public void Stop() => _running?.BeginStop(null, null);

    private PSPowerShell? _running;

    private bool Run(string line, CmdletInfo? sink, Action<string> showError, bool addToHistory)
    {
        ArgumentNullException.ThrowIfNull(line);
        LastHistory = null;
        if (line.Trim().Length == 0)
        {
            return true;
        }

        var started = DateTime.Now;
        using var ps = PSPowerShell.Create(RunspaceMode.CurrentRunspace);
        ps.AddScript(line, useLocalScope: false);
        if (sink is null)
        {
            ps.AddCommand("Out-Default");
        }
        else
        {
            ps.AddCommand(sink);
        }

        ps.Commands.Commands[0].MergeMyResults(PipelineResultTypes.All, PipelineResultTypes.Output);
        ConsoleCancelEventHandler stop = (_, e) =>
        {
            e.Cancel = true; // the command stops; PwrZTree (and the script hosting it) does not
            ps.BeginStop(null, null);
        };
        Console.CancelKeyPress += stop;
        _running = ps;
        var succeeded = true;
        try
        {
            ps.Invoke();
            succeeded = !ps.HadErrors;
        }
        catch (RuntimeException ex)
        {
            succeeded = false;
            showError(ex.ErrorRecord.ToString());
        }
        finally
        {
            _running = null;
            Console.CancelKeyPress -= stop;
        }

        if (addToHistory)
        {
            AddToHistory(line, started, succeeded);
        }

        return succeeded;
    }

    private string PromptText()
    {
        try
        {
            var text = string.Concat(_session.InvokeCommand.InvokeScript("prompt").Select(o => o?.ToString()));
            return text.Length > 0 ? text : $"PS {_session.Path.CurrentLocation}> ";
        }
        catch (RuntimeException)
        {
            return $"PS {_session.Path.CurrentLocation}> "; // a broken prompt function still leaves a prompt
        }
    }

    // Get-History, as the console host records it (PSReadLine keeps its own file).
    private void AddToHistory(string line, DateTime started, bool succeeded) =>
        LastHistory = _session.InvokeCommand.InvokeScript(
            "param($line, $started, $succeeded) [pscustomobject]@{ CommandLine = $line; ExecutionStatus = if ($succeeded) { 'Completed' } else { 'Failed' }; StartExecutionTime = $started; EndExecutionTime = Get-Date } | Add-History -PassThru",
            line, started, succeeded).Select(o => o.BaseObject).OfType<HistoryInfo>().LastOrDefault();
}
