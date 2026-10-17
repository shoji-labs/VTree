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

    [Theory]
    [InlineData("& $exe 'standalone'", true)]
    [InlineData("function Run-It { & $exe 'in a function' }; Run-It", true)]
    [InlineData("& { & $exe 'in a script block' }", true)]
    [InlineData("& $exe 'piped' | Select-Object -First 1", false)]
    [InlineData("$captured = & $exe 'assigned'", false)]
    [InlineData("\"$(& $exe 'subexpression')\"", false)]
    [InlineData("function Run-It { & $exe 'function assigned' }; $captured = Run-It", false)]
    public void Uncaptured_routes_only_programs_whose_output_reaches_the_host(string line, bool routed)
    {
        var calls = 0;
        _engine.Run($"$global:exe = (Get-Command {Native}).Source");
        using (NativeCommandRoute.Into(_engine.Session, (_, _) => ++calls, NativeCommandRoute.RouteMode.Uncaptured))
        {
            // As the prompt runs a line: the line, then the host's output.
            var escaped = line.Replace("'", "''", StringComparison.Ordinal);
            _engine.Run($"$ps = [PowerShell]::Create('CurrentRunspace'); [void]$ps.AddScript('{escaped}', $false).AddCommand('Out-Null'); " +
                $"$ps.Commands.Commands[-1] = [System.Management.Automation.Runspaces.Command]::new('Out-Default'); [void]$ps.Invoke()");
        }

        Assert.Equal(routed ? 1 : 0, calls);
    }

    [Theory]
    [InlineData("Clear-Host")]
    [InlineData("cls")]
    [InlineData("function Reset-Screen { Clear-Host }; Reset-Screen")]
    public void Clear_host_clears_the_pane_instead_of_the_console(string line)
    {
        var cleared = 0;
        using (NativeCommandRoute.Into(_engine.Session, (_, _) => 0, NativeCommandRoute.RouteMode.Uncaptured, () => cleared++))
        {
            _engine.Run(line);
        }

        Assert.Equal(1, cleared);
    }
}