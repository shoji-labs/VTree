using System.Management.Automation;

namespace PwrZTree;

/// <summary>
/// PowerShell's history for PwrZTree's own prompts (CLAUDE.md, rule 5:
/// searches, paths and names read and write the session's history, never a
/// store of PwrZTree's): PSReadLine's (Up, its file) and <c>Get-History</c>.
/// Call on the session's pipeline thread (the UI thread).
/// </summary>
public static class PromptHistory
{
    /// <summary>Earlier lines, newest first, each once; empty without PSReadLine.</summary>
    public static IReadOnlyList<string> Recent(SessionState session)
    {
        ArgumentNullException.ThrowIfNull(session);
        try
        {
            return session.InvokeCommand.InvokeScript("""
                $readLine = 'Microsoft.PowerShell.PSConsoleReadLine' -as [type]
                if ($readLine) { $readLine::GetHistoryItems().CommandLine }
                """)
                .Select(o => o?.BaseObject as string)
                .OfType<string>()
                .Reverse()
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }
        catch (RuntimeException)
        {
            return [];
        }
    }

    /// <summary>
    /// Records <paramref name="line"/> in PSReadLine's history and in
    /// <c>Get-History</c>; returns why it could not, or null.
    /// </summary>
    public static string? Add(SessionState session, string line)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(line);
        try
        {
            session.InvokeCommand.InvokeScript("""
                param($line)
                $readLine = 'Microsoft.PowerShell.PSConsoleReadLine' -as [type]
                if ($readLine) { $readLine::AddToHistory($line) }
                $now = Get-Date
                [pscustomobject]@{ CommandLine = $line; ExecutionStatus = 'Completed'; StartExecutionTime = $now; EndExecutionTime = $now } | Add-History
                """, line);
            return null;
        }
        catch (RuntimeException ex)
        {
            return ex.Message; // Add-History needs a pipeline running in the session: the UI always runs inside one
        }
    }
}
