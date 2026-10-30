using System.Management.Automation;

namespace PwrZTree;

/// <summary>
/// Starts work as PowerShell thread jobs (<c>Start-ThreadJob</c>), the
/// process-wide thread pool PowerShell already has, and puts them in the
/// user's <c>Get-Job</c>.
/// </summary>
/// <remarks>
/// <para>
/// Jobs are started from the <see cref="ProviderSpace"/>, off the UI thread.
/// Each thread job gets a fresh runspace, so the drives the work needs are
/// re-created inside the job first (<see cref="DriveSpec"/>).
/// </para>
/// <para>
/// Job lists are per runspace: a job started in the space is not in the
/// user's <c>Get-Job</c> until <see cref="Register"/> adds it there.
/// </para>
/// </remarks>
public sealed class ThreadJobs
{
    private const string StartScript = """
        param($Name, $Script, $Drives, $Arguments)
        Start-ThreadJob -Name $Name -ScriptBlock ([scriptblock]::Create($Script)) -ArgumentList $Drives, $Arguments
        """;

    // $PSCmdlet exists only when the block runs as an advanced function, so it is called with &.
    private const string RegisterScript = """
        & { [CmdletBinding()] param($Job) $PSCmdlet.JobRepository.Add($Job) } @args
        """;

    private readonly ProviderSpace _space;

    /// <summary>Jobs started from <paramref name="space"/> (default: <see cref="ProviderSpace.Global"/>).</summary>
    public ThreadJobs(ProviderSpace? space = null)
    {
        _space = space ?? ProviderSpace.Global;
    }

    /// <summary>Where the jobs are started from, and where what they need is read beforehand.</summary>
    public ProviderSpace Space => _space;

    /// <summary>
    /// Starts <paramref name="script"/> (a script block's text, with a
    /// <c>param()</c> block for <paramref name="arguments"/>, bound by
    /// position) as a thread job named <paramref name="name"/>, after
    /// re-creating <paramref name="drives"/> in it.
    /// </summary>
    public async Task<Job> StartAsync(
        string name,
        string script,
        IReadOnlyList<object?> arguments,
        IReadOnlyList<DriveSpec> drives,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(drives);
        var results = await _space.InvokeAsync(
            StartScript,
            new Dictionary<string, object?>
            {
                ["Name"] = name,
                ["Script"] = JobScript(script),
                ["Drives"] = drives.Select(d => d.ToHashtable()).ToArray(),
                ["Arguments"] = arguments.ToArray(),
            },
            null,
            cancellationToken).ConfigureAwait(false);
        return (Job)results.Single().BaseObject;
    }

    /// <summary>
    /// Adds <paramref name="job"/> to the user's job list, so <c>Get-Job</c>,
    /// <c>Receive-Job</c> and <c>Stop-Job</c> see it. Call on the user's
    /// pipeline thread (the UI thread).
    /// </summary>
    public static void Register(SessionState session, Job job)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(job);
        var register = session.InvokeCommand.NewScriptBlock(RegisterScript);
        session.InvokeCommand.InvokeScript(session, register, job);
    }

    // The job's own script: re-create the drives, then run the work with its arguments by position.
    private static string JobScript(string script) => $$"""
        param($__PwrZTreeDrives, $__PwrZTreeArguments)
        function __PwrZTreeMirror {
        {{ProviderSpace.MirrorScript}}
        }
        foreach ($__drive in $__PwrZTreeDrives) { __PwrZTreeMirror @__drive }
        Remove-Item -Path Function:\__PwrZTreeMirror
        & {
        {{script}}
        } @__PwrZTreeArguments
        """;
}

