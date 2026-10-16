using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace PwrZTree.Tests;

/// <summary>
/// Makes <c>Start-ThreadJob</c> available to the hosted engine before any
/// test runs. It ships with pwsh (<c>$PSHOME/Modules</c>), not with the
/// Microsoft.PowerShell.SDK package the tests host, and it is not on NuGet;
/// inside a real pwsh it simply autoloads.
/// </summary>
/// <remarks>
/// The installed pwsh copies the module into the test output, and that copy
/// goes first on <c>PSModulePath</c>. Pointing at <c>$PSHOME</c> directly is
/// not enough: a Store-installed pwsh lives under <c>WindowsApps</c>, whose
/// assemblies only the packaged app may load ("Access is denied" from the
/// test host), while pwsh itself can read and copy them.
/// </remarks>
internal static class InstalledPwsh
{
    // -Command joins any further arguments into the command text, so the destination is embedded.
    private static string CopyScript(string destination) =>
        "$m = Get-Module -ListAvailable Microsoft.PowerShell.ThreadJob, ThreadJob | Select-Object -First 1; " +
        $"if ($m) {{ Copy-Item -LiteralPath $m.ModuleBase -Destination (Join-Path '{destination.Replace("'", "''", StringComparison.Ordinal)}' $m.Name) -Recurse -Force }}";

#pragma warning disable CA2255 // A module initializer is the one place that runs before every test class's runspaces.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void AddThreadJobToModulePath()
    {
        var modules = Path.Combine(AppContext.BaseDirectory, "InstalledModules");
        Directory.CreateDirectory(modules);
        try
        {
            using var pwsh = Process.Start(new ProcessStartInfo("pwsh")
            {
                ArgumentList = { "-NoProfile", "-NonInteractive", "-Command", CopyScript(modules) },
                UseShellExecute = false,
            });
            pwsh?.WaitForExit(60_000);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return; // pwsh not installed: tests that need Start-ThreadJob fail with PowerShell's own error.
        }

        var current = Environment.GetEnvironmentVariable("PSModulePath");
        Environment.SetEnvironmentVariable("PSModulePath", string.IsNullOrEmpty(current) ? modules : $"{modules}{Path.PathSeparator}{current}");
    }
}
