using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Management.Automation;
using System.Reflection;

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
/// not.
/// </para>
/// <para>
/// <see cref="RouteMode.Uncaptured"/> routes only what PowerShell itself
/// would give the console: a program whose output goes straight to the
/// host (<c>Out-Default</c>, or a pane's <see cref="OutPaneCommand"/>),
/// however deep in scripts and functions it is called. Captured output
/// (<c>git log | sls x</c>, <c>$x = git status</c>, <c>"$(cmd /c ver)"</c>)
/// runs as usual. Decided at the call, from the engine's own pipeline:
/// verified for standalone, piped, assigned and subexpression calls, at the
/// prompt, in functions and in script blocks.
/// </para>
/// </remarks>
public sealed class NativeCommandRoute : IDisposable
{
    private static readonly ConcurrentDictionary<int, NativeCommandRoute> Routes = new();
    private static int _lastId;

    private readonly CommandInvocationIntrinsics _commands;
    private readonly EventHandler<CommandLookupEventArgs>? _previous;
    private readonly Func<string, IReadOnlyList<string>, int> _run;
    private readonly RouteMode _mode;
    private readonly Action? _clearHost;
    private readonly int _id;
    private bool _disposed;

    private NativeCommandRoute(CommandInvocationIntrinsics commands, Func<string, IReadOnlyList<string>, int> run, RouteMode mode, Action? clearHost)
    {
        _commands = commands;
        _run = run;
        _mode = mode;
        _clearHost = clearHost;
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
    /// With <paramref name="clearHost"/>, PowerShell's own <c>Clear-Host</c>
    /// (<c>cls</c>, <c>clear</c> on Windows) calls it instead of clearing the
    /// whole console: in a pane, clearing the screen means clearing the pane.
    /// </summary>
    public static NativeCommandRoute Into(SessionState session, Func<string, IReadOnlyList<string>, int> run, RouteMode mode = RouteMode.All, Action? clearHost = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(run);
        return new NativeCommandRoute(session.InvokeCommand, run, mode, clearHost);
    }

    /// <summary>The routed <c>Clear-Host</c>: called by the script block that replaces it.</summary>
    public static void ClearHost(int route)
    {
        if (Routes.TryGetValue(route, out var target))
        {
            target._clearHost?.Invoke();
        }
    }

    /// <summary>
    /// Whether the program being invoked now (called from the replacement
    /// script block, so the engine's current command is that block) should
    /// be routed: always in <see cref="RouteMode.All"/>; in
    /// <see cref="RouteMode.Uncaptured"/>, when its output goes to the host.
    /// </summary>
    public static bool Takes(int route, EngineIntrinsics engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        if (!Routes.TryGetValue(route, out var target))
        {
            return false;
        }

        return target._mode == RouteMode.All || OutputGoesToHost(engine) != false;
    }

    // The engine's own answer, read where it keeps it: the current command's
    // output pipe and the command downstream of it. Null when it cannot be
    // read (a different engine version): then the program is routed.
    internal static bool? OutputGoesToHost(EngineIntrinsics engine)
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        try
        {
            var context = engine.GetType().GetField("_context", Any)?.GetValue(engine);
            var processor = context?.GetType().GetProperty("CurrentCommandProcessor", Any)?.GetValue(context);
            var runtime = processor?.GetType().GetProperty("CommandRuntime", Any)?.GetValue(processor);
            var pipe = runtime?.GetType().GetProperty("OutputPipe", Any)?.GetValue(runtime);
            if (pipe is null)
            {
                return null;
            }

            var downstream = pipe.GetType().GetProperty("DownstreamCmdlet", Any)?.GetValue(pipe);
            var command = downstream?.GetType().GetProperty("Command", Any)?.GetValue(downstream);
            return command is not null && HostOutputs.Contains(command.GetType().Name);
        }
        catch (Exception ex) when (ex is TargetInvocationException or MemberAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    // Commands that put output on the screen: the host's, and a pane's.
    private static readonly HashSet<string> HostOutputs = new(StringComparer.Ordinal) { "OutDefaultCommand", nameof(OutPaneCommand) };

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
            var id = _id.ToString(CultureInfo.InvariantCulture);
            // Not routed: run the program itself (invoking its CommandInfo
            // does no lookup, so this hook is not reached again), with its
            // pipeline input, exactly where the original call was.
            e.CommandScriptBlock = ScriptBlock.Create($$"""
                if ([PwrZTree.NativeCommandRoute]::Takes({{id}}, $ExecutionContext)) {
                    $global:LASTEXITCODE = [PwrZTree.NativeCommandRoute]::Launch({{id}}, '{{path}}', $args)
                } else {
                    $__app = $ExecutionContext.InvokeCommand.GetCommand('{{path}}', 'Application')
                    if ($MyInvocation.ExpectingInput) { $input | & $__app @args } else { & $__app @args }
                }
                """);
            e.StopSearch = true;
            return;
        }

        // PowerShell's own Clear-Host writes to the whole console buffer
        // through $Host.UI.RawUI (cls is its alias, which the lookup reports as
        // such). Any Clear-Host not from a module is taken
        // (the built-in one has none, nor does one defined in a profile); a
        // module's own Clear-Host is left alone.
        if (!_disposed && _clearHost is not null && (e.Command is AliasInfo alias ? alias.ResolvedCommand : e.Command) is FunctionInfo { Name: "Clear-Host", Module: null })
        {
            e.CommandScriptBlock = ScriptBlock.Create($"[PwrZTree.NativeCommandRoute]::ClearHost({_id.ToString(CultureInfo.InvariantCulture)})");
            e.StopSearch = true;
            return;
        }

        _previous?.Invoke(sender, e);
    }

    /// <summary>Which native programs a route takes.</summary>
    public enum RouteMode
    {
        /// <summary>Every program started while the route lives (around one command, such as <c>ef</c>).</summary>
        All,

        /// <summary>Only programs whose output goes to the host: the ones PowerShell would give the console.</summary>
        Uncaptured,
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
