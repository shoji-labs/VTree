namespace PwrZTree.Tests;

/// <summary>Native programs started by a command in the user's runspace go into a terminal pane.</summary>
public sealed class NativeCommandRouteTests : IDisposable
{
    private readonly Engine _engine = new();

    public void Dispose() => _engine.Dispose();

    private static string Native => OperatingSystem.IsWindows() ? "cmd.exe" : "sh";

    [Fact]
    public void An_application_started_inside_a_function_is_routed_with_its_arguments_and_exit_code()
    {
        var calls = new List<(string Path, IReadOnlyList<string> Arguments)>();
        using (NativeCommandRoute.Into(_engine.Session, (path, arguments) =>
        {
            calls.Add((path, arguments));
            return 3;
        }))
        {
            // As ef does: a script resolves the program, then `& $exe file`.
            _engine.Run($"function Edit-Something {{ param($f) $exe = (Get-Command {Native}).Source; & $exe $f 'two words' @(1, 2) }}; Edit-Something 'README.md'");
            Assert.Equal(3, _engine.Invoke<int>("$LASTEXITCODE"));
        }

        var (path, arguments) = Assert.Single(calls);
        Assert.EndsWith(Native, path, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["README.md", "two words", "1", "2"], arguments);
    }

    [Fact]
    public void Disposing_puts_the_previous_hook_back_and_other_lookups_still_reach_it()
    {
        _engine.Run("$global:seen = @(); $ExecutionContext.InvokeCommand.PostCommandLookupAction = { param($n, $e) $global:seen += $n }");
        var routed = 0;
        using (NativeCommandRoute.Into(_engine.Session, (_, _) => ++routed))
        {
            _engine.Run("Get-Date | Out-Null");
        }

        Assert.Contains("Get-Date", _engine.Invoke<string>("$global:seen -join '|'"), StringComparison.Ordinal);
        Assert.Equal(0, routed);
        Assert.NotNull(_engine.Invoke<object>("$ExecutionContext.InvokeCommand.PostCommandLookupAction"));
        _engine.Run($"{Native} {(OperatingSystem.IsWindows() ? "/c exit 0" : "-c 'exit 0'")}");   // runs for real again
        Assert.Equal(0, routed);
    }
}
