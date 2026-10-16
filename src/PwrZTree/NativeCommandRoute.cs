using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Management.Automation;

namespace PwrZTree;

/// <summary>
/// While it lives, native programs started in the user's runspace run
/// somewhere else: in a terminal pane (CLAUDE.md, "Terminal pane"). A
/// command such as <c>ef</c> runs in-process, in the user's own session, as
/// typed at the prompt; when it reaches <c>&amp; vim.exe file</c>, vim
/// starts on the pane's pseudo console instead of the real console.
/// </summary>
/// <remarks>
/// <para>
/// Built on the engine's own hook, <c>$ExecutionContext.InvokeCommand.PostCommandLookupAction</c>:
/// when a lookup finds an application, its invocation is replaced by a
/// script block that runs it through the route and sets
/// <c>$LASTEXITCODE</c>. Any other lookup goes on to the hook that was there
/// before (the user's, or another module's), which is put back on
/// <see cref="Dispose"/>.
/// </para>
/// <para>
/// Only invocations through the engine are routed (<c>&amp; vim</c>,
/// <c>vim file</c>); <c>Start-Process</c> and .NET's <c>Process.Start</c> are
/// not. Every application is routed while the route lives, so it is
/// installed only around one command.
/// </para>
/// </remarks>
public sealed class NativeCommandRoute : IDisposable
{
    private static readonly ConcurrentDictionary<int, NativeCommandRoute> Routes = new();
    private static int _lastId;

    private readonly CommandInvocationIntrinsics _commands;
    private readonly EventHandler<CommandLookupEventArgs>? _previous;
    private readonly Func<string, IReadOnlyList<string>, int> _run;
    private readonly int _id;
    private bool _disposed;

    private NativeCommandRoute(CommandInvocationIntrinsics commands, Func<string, IReadOnlyList<string>, int> run)
    {
        _commands = commands;
        _run = run;
        _id = Interlocked.Increment(ref _lastId);
        _previous = commands.PostCommandLookupAction;
        Routes[_id] = this;
        commands.PostCommandLookupAction = OnLookup;
    }

    /// <summary>How many applications were routed.</summary>
    public int Launches { get; private set; }

    /// <summary>
    /// Routes the applications the runspace of <paramref name="session"/>
    /// starts to <paramref name="run"/> (the program's path and arguments →
    /// its exit code), until disposed. Call on the runspace's pipeline thread.
    /// </summary>
    public static NativeCommandRoute Into(SessionState session, Func<string, IReadOnlyList<string>, int> run)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(run);
        return new NativeCommandRoute(session.InvokeCommand, run);
    }

    /// <summary>The routed invocation: called by the script block that replaces an application.</summary>
    public static int Launch(int route, string path, object[] arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (!Routes.TryGetValue(route, out var target))
        {
            throw new InvalidOperationException("This program was routed to a terminal pane that is gone.");
        }

        target.Launches++;
        return target._run(path, [.. Flatten(arguments)]);
    }

    /// <summary>Puts the previous lookup hook back.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Routes.TryRemove(_id, out _);
        _commands.PostCommandLookupAction = _previous;
    }

    private void OnLookup(object? sender, CommandLookupEventArgs e)
    {
        if (!_disposed && e.Command is ApplicationInfo application)
        {
            var path = application.Path.Replace("'", "''", StringComparison.Ordinal);
            e.CommandScriptBlock = ScriptBlock.Create(
                $"$global:LASTEXITCODE = [PwrZTree.NativeCommandRoute]::Launch({_id.ToString(CultureInfo.InvariantCulture)}, '{path}', $args)");
            e.StopSearch = true;
            return;
        }

        _previous?.Invoke(sender, e);
    }

    // Arguments as a native program gets them: each value as text, arrays spread out.
    private static IEnumerable<string> Flatten(IEnumerable<object> arguments)
    {
        foreach (var argument in arguments)
        {
            var value = argument is PSObject ps ? ps.BaseObject : argument;
            if (value is IEnumerable list and not string)
            {
                foreach (var item in Flatten(list.Cast<object>()))
                {
                    yield return item;
                }
            }
            else if (value is not null)
            {
                yield return LanguagePrimitives.ConvertTo<string>(value);
            }
        }
    }
}
