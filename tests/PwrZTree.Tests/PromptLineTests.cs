namespace PwrZTree.Tests;

/// <summary>eXecute: commands run in the user's runspace as the console host runs them.</summary>
public sealed class PromptLineTests : IDisposable
{
    private readonly Engine _engine = new();

    public void Dispose() => _engine.Dispose();

    // As in the UI: called from inside a running pipeline (the UI thread is the pipeline thread).
    private bool Run(string line)
    {
        var escaped = line.Replace("'", "''", StringComparison.Ordinal);
        return _engine.Invoke<bool>($"[PwrZTree.PromptLine]::new($ExecutionContext.SessionState).Run('{escaped}')");
    }

    [Fact]
    public void A_command_runs_in_the_users_scope_and_is_added_to_the_history()
    {
        Assert.True(Run("$global:fromThePrompt = 6 * 7"));

        Assert.Equal(42, _engine.Invoke<int>("$global:fromThePrompt"));
        Assert.Equal("$global:fromThePrompt = 6 * 7", _engine.Invoke<string>("(Get-History -Count 1).CommandLine"));
    }

    [Fact]
    public void A_failing_command_reports_failure_and_is_recorded_as_failed()
    {
        Assert.False(Run("Get-Item -LiteralPath '/no/such/item/anywhere'"));

        Assert.Equal("Failed", _engine.Invoke<string>("(Get-History -Count 1).ExecutionStatus.ToString()"));
    }

    [Fact]
    public void A_command_that_changes_location_moves_the_session()
    {
        var directory = Directory.CreateTempSubdirectory("pwrztree-prompt-").FullName;
        try
        {
            Run($"Set-Location -LiteralPath '{directory}'");

            Assert.Equal(directory, _engine.Invoke<string>("$PWD.ProviderPath"), ignoreCase: OperatingSystem.IsWindows());
        }
        finally
        {
            _engine.Run("Set-Location -LiteralPath ([IO.Path]::GetTempPath())");
            Directory.Delete(directory);
        }
    }

    [Fact]
    public void An_empty_line_does_nothing()
    {
        var before = _engine.Invoke<int>("@(Get-History).Count");

        Assert.True(Run("   "));

        Assert.Equal(before, _engine.Invoke<int>("@(Get-History).Count"));
    }

    [Fact]
    public void Output_goes_to_the_pane_formatted_for_its_width()
    {
        _engine.Run("$global:paneText = [System.Text.StringBuilder]::new()");

        _engine.Run("[PwrZTree.PromptLine]::new($ExecutionContext.SessionState).Run('[pscustomobject]@{ Name = ''alpha''; Size = 42 }; Write-Error ''broken''', [Action[string]] { param($t) [void]$global:paneText.Append($t) }, 60)");

        var text = _engine.Invoke<string>("$global:paneText.ToString()");
        Assert.Contains("alpha", text, StringComparison.Ordinal);
        Assert.Contains("42", text, StringComparison.Ordinal);
        Assert.Contains("broken", text, StringComparison.Ordinal);     // errors go there too
        Assert.Contains("\r\n", text, StringComparison.Ordinal);
    }
}