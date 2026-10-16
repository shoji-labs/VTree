using System.Buffers;
using PwrZTree.Pty;
using PwrZTree.Terminal;
using PwrZTree.Widgets;

namespace PwrZTree;

/// <summary>
/// Runs programs inside a <see cref="TerminalPane"/> (CLAUDE.md, "Terminal
/// pane"): each on a pseudo console the size of the pane's interior, its
/// output moved into the pane by a <see cref="ViewportProxy"/> inside the
/// UI thread's transactions, its input the pane's keys and mouse events.
/// </summary>
/// <remarks>
/// <see cref="Run"/> is called on the UI thread (in session mode, the
/// pipeline thread, from a command such as <c>ef</c>) and returns when the
/// program ends; meanwhile it pumps the UI (<see cref="UiThread.RunUntil"/>),
/// so the screen stays alive, the pane can be left, minimised or
/// maximised, and the rest of the UI keeps working.
/// </remarks>
public sealed class PaneSession : IDisposable
{
    private readonly Terminal.Terminal _terminal;
    private readonly UiThread _ui;
    private readonly TerminalPaneController _controller;
    private readonly ViewportProxy _proxy;
    private readonly Lock _inputGate = new();
    private PseudoConsole? _program;

    /// <summary>A session drawing through <paramref name="terminal"/> into the pane <paramref name="controller"/> controls.</summary>
    public PaneSession(Terminal.Terminal terminal, UiThread ui, TerminalPaneController controller)
    {
        _terminal = terminal ?? throw new ArgumentNullException(nameof(terminal));
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        var area = Viewport();
        _proxy = new ViewportProxy(area.Row, area.Column, area.Height, area.Width);
        _proxy.Changed += (_, _) => ShowState();
        controller.ProgramInput += OnInput;
        Pane.GotFocus += (_, _) => FocusChanged(true);
        Pane.LostFocus += (_, _) => FocusChanged(false);
    }

    /// <summary>The pane.</summary>
    public TerminalPane Pane => _controller.Pane;

    /// <summary>Whether a program is running in the pane.</summary>
    public bool IsRunning => _program is not null;

    /// <summary>
    /// Runs <paramref name="fileName"/> in the pane and returns its exit code
    /// once it ends, pumping the UI meanwhile. On the UI thread.
    /// </summary>
    public int Run(string fileName, IReadOnlyList<string> arguments, string? workingDirectory)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        ArgumentNullException.ThrowIfNull(arguments);
        _ui.VerifyAccess();
        if (_program is not null)
        {
            throw new InvalidOperationException("A program is already running in this pane.");
        }

        Pane.Title = Path.GetFileNameWithoutExtension(fileName) + (arguments.Count > 0 ? " " + Path.GetFileName(arguments[^1]) : string.Empty);
        var area = Viewport();
        _proxy.Move(area.Row, area.Column, Math.Max(1, area.Height), Math.Max(1, area.Width));
        _proxy.HorizontalMargins = area.Column > 0 || area.Width < _terminal.Size.Width;
        using var program = PseudoConsole.Start(new PtyStartInfo(fileName, arguments)
        {
            Columns = _proxy.Columns,
            Rows = _proxy.Rows,
            WorkingDirectory = workingDirectory,
        });
        _program = program;
        try
        {
            ClearPane();
            var reading = Task.Factory.StartNew(() => Read(program), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            var exit = program.WaitForExitAsync();
            _ui.RunUntil(exit);
            if (!exit.IsCompleted)
            {
                program.Kill(); // the UI is closing: do not leave the program behind
            }

            var code = exit.Wait(TimeSpan.FromSeconds(5)) ? exit.Result : -1;
            program.Dispose(); // ends the output (ConPTY keeps it open until closed)
            reading.Wait(TimeSpan.FromSeconds(2));
            return code;
        }
        finally
        {
            _program = null;
        }
    }

    /// <summary>The pane moved, was resized, minimised or restored: the program gets the new size and redraws.</summary>
    public void Relayout()
    {
        _ui.VerifyAccess();
        if (Pane.IsMinimised)
        {
            return; // keeps its size, unseen; output is tracked, not shown
        }

        var area = Viewport();
        _proxy.Move(area.Row, area.Column, Math.Max(1, area.Height), Math.Max(1, area.Width));
        _proxy.HorizontalMargins = area.Column > 0 || area.Width < _terminal.Size.Width;
        ClearPane();
        if (_program is { } program)
        {
            // The same size again (a restore) does not make a program
            // redraw: nudge it, since the pane keeps no copy of its screen.
            if (program.Columns == _proxy.Columns && program.Rows == _proxy.Rows && _proxy.Rows > 1)
            {
                program.Resize(_proxy.Columns, _proxy.Rows - 1);
            }

            program.Resize(_proxy.Columns, _proxy.Rows);
        }
    }

    /// <summary>Ends the running program.</summary>
    public void Kill() => _program?.Kill();

    /// <inheritdoc/>
    public void Dispose()
    {
        _controller.ProgramInput -= OnInput;
        _program?.Kill();
    }

    private Rect Viewport() => Pane.ScreenInterior;

    // The reader thread: each chunk goes to the UI thread, which writes it in
    // a transaction between UI frames.
    private void Read(PseudoConsole program)
    {
        var buffer = new byte[16384];
        int read;
        while ((read = program.Output.Read(buffer, 0, buffer.Length)) > 0)
        {
            var chunk = buffer.AsSpan(0, read).ToArray();
            _ui.Post(() => Show(chunk));
        }
    }

    private void Show(byte[] chunk)
    {
        var replies = new ArrayBufferWriter<byte>();
        if (Pane.IsMinimised || !Pane.IsEffectivelyVisible)
        {
            _proxy.Output(chunk, new ArrayBufferWriter<byte>(), replies); // followed, not shown
        }
        else
        {
            using var tx = _terminal.BeginWrite();
            tx.WritePane(_proxy, chunk, replies, Pane.IsFocused);
        }

        ToProgram(replies.WrittenSpan);
    }

    private void ClearPane()
    {
        if (!Pane.IsMinimised)
        {
            using var tx = _terminal.BeginWrite();
            tx.ClearPane(_proxy, Pane.IsFocused);
        }
    }

    private void OnInput(object? sender, PaneInputEventArgs e)
    {
        var program = new ArrayBufferWriter<byte>();
        switch (e.Input)
        {
            case KeyInput key:
                _proxy.Key(key, program);
                break;
            case MouseInput mouse:
                _proxy.Mouse(mouse, program);
                break;
        }

        ToProgram(program.WrittenSpan);
    }

    private void FocusChanged(bool focused)
    {
        var program = new ArrayBufferWriter<byte>();
        _proxy.Focus(focused, program);
        ToProgram(program.WrittenSpan);
        if (_program is not null && !Pane.IsMinimised)
        {
            // Hand the cursor over: on the program's when focused, hidden otherwise.
            using var tx = _terminal.BeginWrite();
            tx.WritePane(_proxy, ReadOnlySpan<byte>.Empty, new ArrayBufferWriter<byte>(), focused);
        }
    }

    private void ShowState()
    {
        if (_proxy.Title is { Length: > 0 } title)
        {
            Pane.Title = title;
        }

        Pane.Progress = _proxy.Progress;
        Pane.ProgressPercent = _proxy.ProgressPercent;
    }

    private void ToProgram(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty || _program is not { } program)
        {
            return;
        }

        lock (_inputGate)
        {
            try
            {
                program.Input.Write(bytes);
            }
            catch (IOException)
            {
                // The program is gone; its exit ends the session.
            }
        }
    }
}
