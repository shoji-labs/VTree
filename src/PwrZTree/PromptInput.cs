using System.Collections.Concurrent;
using System.Reflection;
using PwrZTree.Terminal;

namespace PwrZTree;

/// <summary>
/// PwrZTree owns the keyboard and the mouse, PSReadLine gets its keys from
/// PwrZTree (CLAUDE.md, "eXecute"): installed, it stands in for PSReadLine's
/// console (its internal <c>IConsole</c>), forwarding everything to the real
/// one except reading keys, which come from <see cref="Feed(KeyInput)"/>. So
/// PSReadLine never reads the console itself: mouse reports never reach it,
/// and PwrZTree keeps receiving clicks and drags while the prompt is open.
/// </summary>
/// <remarks>
/// Built on PSReadLine's own seam (the console it was designed to swap in
/// tests), at run time through a <see cref="DispatchProxy"/>: nothing is
/// compiled against PSReadLine. When it is taken out (<see cref="Dispose"/>),
/// a read still waiting in it carries on from the real console, so the
/// user's own prompt never loses or gains a key.
/// </remarks>
public sealed class PromptInput : IDisposable
{
    private readonly FieldInfo _field;
    private readonly object _singleton;
    private readonly object _original;
    private readonly PromptConsole _proxy;

    private PromptInput(FieldInfo field, object singleton, object original, PromptConsole proxy)
    {
        _field = field;
        _singleton = singleton;
        _original = original;
        _proxy = proxy;
    }

    /// <summary>
    /// Held while PSReadLine draws (every call to its console but reading
    /// keys). PSReadLine reads on a console runspace's thread while the UI
    /// thread keeps drawing frames: a frame takes this lock, so it never cuts
    /// into PSReadLine's output, and puts the cursor back where PSReadLine
    /// left it.
    /// </summary>
    public object OutputLock => _proxy.OutputLock;

    /// <summary>Keys fed so far and not yet read by PSReadLine.</summary>
    public int Pending => _proxy.Keys.Count;

    /// <summary>
    /// Puts PwrZTree between PSReadLine and the console, or null when
    /// PSReadLine is not loaded or looks different (then the prompt reads
    /// the console itself, as before, and the mouse is off while it does).
    /// </summary>
    public static PromptInput? Install()
    {
        var type = AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType("Microsoft.PowerShell.PSConsoleReadLine", throwOnError: false))
            .FirstOrDefault(t => t is not null);
        const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var singleton = type?.GetField("_singleton", Any)?.GetValue(null);
        var field = type?.GetField("_console", Any);
        var original = singleton is null ? null : field?.GetValue(singleton);
        if (field is null || original is null || !field.FieldType.IsInterface)
        {
            return null;
        }

        var proxy = (PromptConsole)DispatchProxy.Create(field.FieldType, typeof(PromptConsole));
        proxy.Target = original;
        field.SetValue(singleton, proxy);
        return new PromptInput(field, singleton!, original, proxy);
    }

    /// <summary>A key for PSReadLine, as the console would have reported it.</summary>
    public void Feed(KeyInput key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (ToConsoleKey(key) is { } info)
        {
            _proxy.Keys.Add(info);
        }
    }

    /// <summary>Text typed for PSReadLine (a line restored after an interruption).</summary>
    public void Feed(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (var c in text)
        {
            Feed(new KeyInput(KeyCode.Character, c));
        }
    }

    /// <summary>
    /// After the read was interrupted: PSReadLine's key thread is still
    /// waiting here for the cancelled read, and the first key it gets is
    /// dropped (seen: the Enter after resuming was lost). This hands it F24,
    /// which <see cref="PromptLine"/> binds to an empty handler
    /// while the prompt is open, so the next real key reaches the next read.
    /// </summary>
    public void ReleaseInterruptedRead() => _proxy.Keys.Add(new ConsoleKeyInfo('\0', ConsoleKey.F24, false, false, false));

    /// <summary>Forgets keys PSReadLine has not read.</summary>
    public void Clear()
    {
        while (_proxy.Keys.TryTake(out _))
        {
        }
    }

    /// <summary>PSReadLine reads the console itself again.</summary>
    public void Dispose()
    {
        _proxy.Detached = true;
        if (ReferenceEquals(_field.GetValue(_singleton), _proxy))
        {
            _field.SetValue(_singleton, _original);
        }
    }

    /// <summary>The <see cref="ConsoleKeyInfo"/> a Windows console reports for <paramref name="key"/>.</summary>
    internal static ConsoleKeyInfo? ToConsoleKey(KeyInput key)
    {
        var shift = key.Modifiers.HasFlag(KeyModifiers.Shift);
        var alt = key.Modifiers.HasFlag(KeyModifiers.Alt);
        var control = key.Modifiers.HasFlag(KeyModifiers.Control);
        ConsoleKeyInfo Info(char c, ConsoleKey k) => new(c, k, shift, alt, control);
        return key.Key switch
        {
            KeyCode.Character when control && char.IsAsciiLetter(key.Character) =>
                Info((char)(char.ToUpperInvariant(key.Character) - 'A' + 1), ConsoleKey.A + (char.ToUpperInvariant(key.Character) - 'A')),
            KeyCode.Character when char.IsAsciiLetter(key.Character) =>
                new ConsoleKeyInfo(key.Character, ConsoleKey.A + (char.ToUpperInvariant(key.Character) - 'A'), shift || char.IsUpper(key.Character), alt, control),
            KeyCode.Character when char.IsAsciiDigit(key.Character) => Info(key.Character, ConsoleKey.D0 + (key.Character - '0')),
            KeyCode.Character when key.Character == ' ' => Info(' ', ConsoleKey.Spacebar),
            KeyCode.Character => Info(key.Character, 0),
            KeyCode.Enter => Info('\r', ConsoleKey.Enter),
            KeyCode.Escape => Info((char)ConsoleKey.Escape, ConsoleKey.Escape), // the console's Esc character is its key code
            KeyCode.Tab => Info('\t', ConsoleKey.Tab),
            KeyCode.Backspace => Info('\b', ConsoleKey.Backspace),
            KeyCode.Up => Info('\0', ConsoleKey.UpArrow),
            KeyCode.Down => Info('\0', ConsoleKey.DownArrow),
            KeyCode.Left => Info('\0', ConsoleKey.LeftArrow),
            KeyCode.Right => Info('\0', ConsoleKey.RightArrow),
            KeyCode.Home => Info('\0', ConsoleKey.Home),
            KeyCode.End => Info('\0', ConsoleKey.End),
            KeyCode.PageUp => Info('\0', ConsoleKey.PageUp),
            KeyCode.PageDown => Info('\0', ConsoleKey.PageDown),
            KeyCode.Insert => Info('\0', ConsoleKey.Insert),
            KeyCode.Delete => Info('\0', ConsoleKey.Delete),
            >= KeyCode.F1 and <= KeyCode.F12 => Info('\0', ConsoleKey.F1 + (key.Key - KeyCode.F1)),
            _ => null,
        };
    }
}

/// <summary>
/// The stand-in console: <c>ReadKey</c> and <c>KeyAvailable</c> from the
/// queue PwrZTree feeds, everything else from PSReadLine's real console.
/// Public, with a parameterless constructor, as <see cref="DispatchProxy"/> requires.
/// </summary>
public class PromptConsole : DispatchProxy
{
    internal object Target { get; set; } = null!;

    internal BlockingCollection<ConsoleKeyInfo> Keys { get; } = [];

    // Taken out: a read still waiting here finishes from the real console.
    internal volatile bool Detached;

    internal object OutputLock { get; } = new();

    /// <inheritdoc/>
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        switch (targetMethod.Name)
        {
            case "ReadKey":
                while (!Detached)
                {
                    if (Keys.TryTake(out var key, 50))
                    {
                        return key;
                    }
                }

                return targetMethod.Invoke(Target, args);
            case "get_KeyAvailable" when !Detached:
                return Keys.Count > 0;
            default:
                lock (OutputLock)
                {
                    try
                    {
                        return targetMethod.Invoke(Target, args);
                    }
                    catch (TargetInvocationException ex) when (ex.InnerException is not null)
                    {
                        throw ex.InnerException;
                    }
                }
        }
    }
}
