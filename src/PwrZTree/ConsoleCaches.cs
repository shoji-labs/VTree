using System.Reflection;
using Microsoft.Win32.SafeHandles;

namespace PwrZTree;

/// <summary>
/// What this process cached about the console it was on, made fresh after
/// it moved to another one (<see cref="ShojiTty.Pty.ConsoleTakeover.Switched"/>), so
/// what is written from now on goes to the console it is on.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Console"/> keeps its writers and reader (<c>s_out</c>,
/// <c>s_error</c>, <c>s_in</c>) over the handles it found first; cleared,
/// they are made again on first use. Its input handle is looked up on each
/// call, so <c>ReadKey</c> (PSReadLine) needs nothing.
/// </para>
/// <para>
/// pwsh's console host keeps two console handles
/// (<c>Microsoft.PowerShell.ConsoleControl._outputHandle</c> and
/// <c>_keyboardInputHandle</c>, <c>static readonly Lazy&lt;SafeFileHandle&gt;</c>):
/// its own native-command path failed with "the handle is invalid" after a
/// switch (measured, tools/Probe-OwnConsole.ps1). The fields cannot be set,
/// but a created <see cref="Lazy{T}"/> takes a new value through its
/// <c>_value</c> field; one not created yet opens the right console when
/// first used. Internals of pwsh 7.6: if they change, this does nothing and
/// says so (<see cref="Refresh"/> returns why).
/// </para>
/// </remarks>
internal static class ConsoleCaches
{
    private const BindingFlags Statics = BindingFlags.Static | BindingFlags.NonPublic;

    /// <summary>Makes the caches fresh; null when all went well, else what could not be refreshed.</summary>
    public static string? Refresh()
    {
        foreach (var name in new[] { "s_out", "s_error", "s_in" })
        {
            typeof(Console).GetField(name, Statics)?.SetValue(null, null);
        }

        return OperatingSystem.IsWindows() ? RefreshHost() : null;
    }

    private static string? RefreshHost()
    {
        var control = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => a.GetName().Name == "Microsoft.PowerShell.ConsoleHost")
            ?.GetType("Microsoft.PowerShell.ConsoleControl");
        if (control is null)
        {
            return null; // not pwsh's console host (a hosted engine, tests): nothing cached
        }

        var value = typeof(Lazy<SafeFileHandle>).GetField("_value", BindingFlags.Instance | BindingFlags.NonPublic);
        if (value is null)
        {
            return "Lazy<T> has no _value field: pwsh's console handles were not refreshed";
        }

        foreach (var (field, device) in new[] { ("_outputHandle", "CONOUT$"), ("_keyboardInputHandle", "CONIN$") })
        {
            if (control.GetField(field, Statics)?.GetValue(null) is not Lazy<SafeFileHandle> cached)
            {
                return $"pwsh's ConsoleControl.{field} was not found: its console handles were not refreshed";
            }

            if (cached.IsValueCreated)
            {
                value.SetValue(cached, File.OpenHandle(device, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite));
            }
        }

        return null;
    }
}
