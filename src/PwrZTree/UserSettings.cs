using System.Management.Automation;

namespace PwrZTree;

/// <summary>
/// What the user chose inside PwrZTree and keeps (user, 2026-10-28: "my
/// theme selection is not saved"): <c>Settings.psd1</c> at the configuration
/// levels (CLAUDE.md, "Configuration: levels"), a table of names to texts
/// (<c>Theme</c>, <c>WindowStyle</c>). Read like every topic, the current
/// user's level last; written at the current user's level only, next to
/// their profile, so a profile repository keeps it with the rest.
/// </summary>
public static class UserSettings
{
    /// <summary>The file name at every level.</summary>
    public const string FileName = "Settings.psd1";

    // The current user's file: its settings kept, one changed, written as data.
    private const string SaveScript = """
        & {
            param([string] $FileName, [string] $Name, [string] $Value)
            $profilePath = if ($PROFILE) { $PROFILE.CurrentUserAllHosts }
            if (-not $profilePath) { return }
            $folder = Join-Path (Split-Path $profilePath) 'PwrZTree'
            $path = Join-Path $folder $FileName
            $settings = [ordered]@{}
            if (Test-Path -LiteralPath $path -PathType Leaf) {
                foreach ($setting in (Import-PowerShellDataFile -LiteralPath $path -ErrorAction Stop).GetEnumerator() | Sort-Object Key) {
                    $settings[$setting.Key] = "$($setting.Value)"
                }
            }

            $settings[$Name] = $Value
            if (-not (Test-Path -LiteralPath $folder -PathType Container)) { $null = New-Item -ItemType Directory -Path $folder -ErrorAction Stop }
            $lines = @('# What you chose in PwrZTree (Alt+F6...), kept by PwrZTree. Data only.', '@{')
            $lines += foreach ($setting in $settings.GetEnumerator()) { "    $($setting.Key) = '$($setting.Value -replace "'", "''")'" }
            $lines += '}'
            Set-Content -LiteralPath $path -Value $lines -Encoding utf8 -ErrorAction Stop
            $path
        } @args
        """;

    /// <summary>The setting <paramref name="name"/>, from the highest level that has it, or null; what went wrong goes to <paramref name="problems"/>.</summary>
    public static string? Get(SessionState session, string name, List<string> problems, string? moduleFolder = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        var levels = ConfigurationFiles.Read(session, FileName, name, problems, moduleFolder);
        return levels.Count > 0 && levels[^1].Entries is { Count: > 0 } entries && entries[^1] is { } value
            ? LanguagePrimitives.ConvertTo<string>(ConfigurationFiles.Unwrap(value)) is { Length: > 0 } text ? text : null
            : null;
    }

    /// <summary>
    /// Keeps <paramref name="name"/> = <paramref name="value"/> in the current
    /// user's file; returns the file, or null when there is no profile folder
    /// to keep it in. Call on the user's pipeline thread.
    /// </summary>
    public static string? Set(SessionState session, string name, string value)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.InvokeCommand.InvokeScript(SaveScript, FileName, name, value).LastOrDefault()?.BaseObject as string;
    }
}
