using System.Collections.Concurrent;
using System.Reflection;
using ShojiTty.Terminal;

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

    /// <summary>
    /// The pane PSReadLine draws in while it reads there, instead of the
    /// console: its cursor, its size, its edges. Null: the console itself.
    /// </summary>
    /// <remarks>
    /// Without it PSReadLine positions by the console's columns and wraps at
    /// its width, right only for a pane as wide as the terminal: in a console
    /// beside the Directory window (a 32:9 screen) its echo went to the
    /// screen's left edge, over the tree (user, 2026-12-06, macOS).
    /// </remarks>
    internal IPromptPane? Pane { get => _proxy.Pane; set => _proxy.Pane = value; }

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
/// queue PwrZTree feeds; the cursor, the size and what is written are the
/// <see cref="Pane"/>'s while there is one; everything else from PSReadLine's
/// real console.
/// Public, with a parameterless constructor, as <see cref="DispatchProxy"/> requires.
/// </summary>
public class PromptConsole : DispatchProxy
{
    internal object Target { get; set; } = null!;

    internal BlockingCollection<ConsoleKeyInfo> Keys { get; } = [];

    // Taken out: a read still waiting here finishes from the real console.
    internal volatile bool Detached;

    internal object OutputLock { get; } = new();

    // Where PSReadLine draws, or null for the real console. Set and read on different threads.
    internal volatile IPromptPane? Pane;

    // PSReadLine's console (its IConsole), member by member, as the pane:
    // true when the pane answered. The window is the buffer (no scrollback
    // of its own), so its top is 0; sizes cannot be set.
    private static bool InPane(IPromptPane pane, string member, object?[] args, out object? result)
    {
        result = null;
        switch (member)
        {
            case "get_CursorLeft":
                result = pane.Cursor.Column;
                return true;
            case "get_CursorTop":
                result = pane.Cursor.Row;
                return true;
            case "set_CursorLeft":
                pane.MoveTo(pane.Cursor.Row, (int)args[0]!);
                return true;
            case "set_CursorTop":
                pane.MoveTo((int)args[0]!, pane.Cursor.Column);
                return true;
            case "SetCursorPosition":
                pane.MoveTo((int)args[1]!, (int)args[0]!); // (left, top)
                return true;
            case "get_BufferWidth" or "get_WindowWidth":
                result = pane.Size.Columns;
                return true;
            case "get_BufferHeight" or "get_WindowHeight":
                result = pane.Size.Rows;
                return true;
            case "get_WindowTop":
                result = 0;
                return true;
            case "set_BufferWidth" or "set_BufferHeight" or "set_WindowWidth" or "set_WindowHeight" or "set_WindowTop" or "SetWindowPosition":
                return true;
            case "Write":
                pane.Write((string?)args[0] ?? string.Empty);
                return true;
            case "WriteLine":
                pane.Write(((string?)args[0] ?? string.Empty) + "\n");
                return true;
            case "BlankRestOfLine":
                pane.EraseToEndOfLine();
                return true;
            case "set_CursorVisible":
                pane.ShowCursor((bool)args[0]!);
                return true;
            default:
                return false;
        }
    }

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
            // Not under OutputLock: the pane is drawn by the UI thread, which
            // takes that lock around a frame, and this thread waits for it.
            case var member when !Detached && Pane is { } pane && InPane(pane, member, args ?? [], out var answered):
                return answered;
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
