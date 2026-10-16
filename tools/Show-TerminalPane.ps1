<#
.SYNOPSIS
    Proof of concept of the terminal pane: a program (vim by default) running
    inside a framed rectangle of this terminal.

.DESCRIPTION
    The program runs on a pseudo console (PwrZTree.Pty: ConPTY here) the size
    of the pane. Its output goes through ViewportProxy (PwrZTree.Terminal),
    which maps its viewport onto the pane: every position, scroll region and
    erase lands inside the frame, queries are answered from the pane's size,
    and modes that would change this terminal (mouse, focus, alternate
    screen) are kept for the program. All input goes through the proxy too:
    mouse reports are moved into the program's viewport, cursor keys follow
    its mode. The program's title and progress (OSC 9;4) show on the frame.

    Keys while the pane has focus: everything goes to the program, except
      F12 Esc / F12 Tab   leave the pane (focus to the list above)
      F12 m               minimise to one line / restore
      F12 z               maximise / restore
      F12 k               kill the program
      F12 F12             send F12 to the program
    In the list: Up/Down move, Enter or Tab focuses the pane, q quits.
    A click focuses what was clicked.

    Windows only for now (it reads raw VT input through Console.ReadKey with
    VT input mode); the libraries themselves run on Linux and macOS too.

.EXAMPLE
    pwsh -NoProfile -File tools\Show-TerminalPane.ps1

.EXAMPLE
    # A program that reports progress through OSC 9;4.
    pwsh -NoProfile -File tools\Show-TerminalPane.ps1 -Program pwsh -Arguments '-NoProfile', '-Command', '$PSStyle.Progress.UseOSCIndicator = $true; 1..100 | % { Write-Progress -Activity Work -PercentComplete $_; Start-Sleep -m 50 }'
#>
[CmdletBinding()]
param(
    [string]$Bin = (Join-Path $PSScriptRoot '..\src\PwrZTree.Terminal\bin\Debug\net10.0'),
    [string]$PtyBin = (Join-Path $PSScriptRoot '..\src\PwrZTree.Pty\bin\Debug\net10.0'),
    [string]$Program = '',
    [string[]]$Arguments = @()
)

if (-not $IsWindows) { throw 'The demo host is Windows-only for now (raw VT input through ReadKey).' }

if (-not $Program) {
    $vim = Get-Command vim, vim.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $vim) { $vim = Get-Item 'C:\Program Files\Vim\vim*\vim.exe' -ErrorAction SilentlyContinue | Select-Object -Last 1 }
    if (-not $vim) { throw 'vim not found; pass -Program.' }
    $Program = $vim.Source ?? $vim.FullName
    $file = Join-Path ([IO.Path]::GetTempPath()) 'PwrZTree.Pane.md'
    Set-Content $file @(
        '# PwrZTree terminal pane', '',
        'This is vim, running on a pseudo console inside the frame.', '',
        '- Everything it draws stays inside the frame: try :split, :vsplit, Ctrl-F, Ctrl-B.',
        '- Its viewport is translated onto the pane: positions, scroll regions, erases.',
        '- F12 Esc leaves the pane, F12 m minimises, F12 z maximises, F12 k kills.', '',
        (1..40 | ForEach-Object { "line $_ of some text to scroll through" })
    )
    $Arguments = @('-n', $file)   # no swap file: a killed demo leaves nothing behind
}
Write-Verbose "Running $Program $Arguments"

$shadow = Join-Path ([IO.Path]::GetTempPath()) ("PwrZTree.Pane-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $shadow | Out-Null
Copy-Item (Join-Path $Bin 'PwrZTree.Terminal.dll'), (Join-Path $PtyBin 'PwrZTree.Pty.dll') $shadow
$dlls = 'PwrZTree.Terminal.dll', 'PwrZTree.Pty.dll' | ForEach-Object { Join-Path $shadow $_ }
Add-Type -Path $dlls

$references = $dlls + @('System.Runtime', 'System.Console', 'System.Memory', 'System.Linq', 'System.Collections', 'System.Threading', 'System.Runtime.InteropServices', 'System.Text.Encoding.Extensions', 'System.Text.RegularExpressions')
Add-Type -ReferencedAssemblies $references -TypeDefinition @'
using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PwrZTree.Pty;
using PwrZTree.Terminal;

public static class PaneDemo
{
    const string E = "\u001b";
    static readonly object Gate = new();
    static Stream _out;
    static ViewportProxy _proxy;
    static PseudoConsole _pty;
    static int _width, _height;
    static bool _focused = true, _minimised, _maximised, _prefix, _exited, _frameChanged;
    static int _exitCode, _listCursor;
    static string _status = "";
    static string _name;
    static readonly string[] List = { "src", "tests", "tools", "docs", "README.md", "CLAUDE.md" };

    [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int n);
    [DllImport("kernel32.dll")] static extern bool GetConsoleMode(IntPtr h, out uint m);
    [DllImport("kernel32.dll")] static extern bool SetConsoleMode(IntPtr h, uint m);

    public static int Run(string program, string[] arguments)
    {
        _name = Path.GetFileNameWithoutExtension(program) + (arguments.Length > 0 ? " " + Path.GetFileName(arguments[^1]) : "");
        _width = Console.WindowWidth;
        _height = Console.WindowHeight;
        var input = GetStdHandle(-10);
        GetConsoleMode(input, out var mode);
        var encoding = Console.OutputEncoding;
        Console.OutputEncoding = Encoding.UTF8;
        Console.TreatControlCAsInput = true;
        SetConsoleMode(input, mode | 0x0200); // VT input: keys and mouse arrive as VT text
        _out = Console.OpenStandardOutput();
        try
        {
            Send(E + "[?1049h" + E + "[?25l" + E + "[?1000h" + E + "[?1002h" + E + "[?1006h" + E + "[?2004h" + E + "[2J");
            var (top, left, rows, columns) = PaneArea();
            _proxy = new ViewportProxy(top, left, rows, columns) { HorizontalMargins = left > 0 || columns < _width };
            _proxy.Changed += (s, e) => _frameChanged = true; // drawn after End: never while the pane's margins are set
            _pty = PseudoConsole.Start(new PtyStartInfo(program, arguments) { Columns = columns, Rows = rows });
            lock (Gate) { DrawAll(); }
            var reader = Task.Run(ReadProgram);
            var waiter = _pty.WaitForExitAsync().ContinueWith(t => { _exitCode = t.Result; _exited = true; lock (Gate) { _status = $"{_name} exited with code {_exitCode}: any key quits"; DrawMenu(); } });
            ReadInput();
            return _exitCode;
        }
        finally
        {
            _pty?.Dispose();
            Send(E + "[0m" + E + "[r" + E + "[?69l" + E + "[?7h" + E + "[0 q" + E + "[?2004l" + E + "[?1006l" + E + "[?1002l" + E + "[?1000l" + E + "[?25h" + E + "[?1049l");
            SetConsoleMode(input, mode);
            Console.OutputEncoding = encoding;
        }
    }

    // The pane's inside: below the list, above the menu; the whole area when maximised.
    static (int Top, int Left, int Rows, int Columns) PaneArea()
    {
        var frameTop = _maximised ? 1 : 9;   // 0-based row of the pane's top border
        var frameBottom = _height - 3;
        return (frameTop + 1, 1, frameBottom - frameTop - 1, _width - 2);
    }

    static void ReadProgram()
    {
        var buffer = new byte[16384];
        int read;
        while ((read = _pty.Output.Read(buffer, 0, buffer.Length)) > 0)
        {
            var console = new ArrayBufferWriter<byte>();
            var replies = new ArrayBufferWriter<byte>();
            lock (Gate)
            {
                if (_minimised)
                {
                    _proxy.Output(buffer.AsSpan(0, read), new ArrayBufferWriter<byte>(), replies); // kept up to date, not shown
                }
                else
                {
                    _proxy.Begin(console);
                    _proxy.Output(buffer.AsSpan(0, read), console, replies);
                    _proxy.End(console, _focused);
                    _out.Write(console.WrittenSpan);
                    _out.Flush();
                }

                if (_frameChanged)
                {
                    _frameChanged = false;
                    DrawFrame();
                }
            }

            if (replies.WrittenCount > 0)
            {
                ToProgram(replies.WrittenSpan.ToArray());
            }
        }
    }

    static readonly string Log = Environment.GetEnvironmentVariable("PWRZTREE_PANE_LOG");

    static void ToProgram(byte[] bytes)
    {
        if (Log is not null) { File.AppendAllText(Log, "-> " + Encoding.UTF8.GetString(bytes).Replace(E, "^[") + Environment.NewLine); }
        lock (_pty) { try { _pty.Input.Write(bytes, 0, bytes.Length); } catch (IOException) { } }
    }

    static void ReadInput()
    {
        var batch = new StringBuilder();
        while (true)
        {
            batch.Clear();
            batch.Append(Console.ReadKey(true).KeyChar);
            while (Console.KeyAvailable) { batch.Append(Console.ReadKey(true).KeyChar); }
            if (_exited) { return; }
            if (Log is not null) { File.AppendAllText(Log, "<- " + batch.ToString().Replace(E, "^[") + Environment.NewLine); }
            foreach (var token in ViewportProxy.InputTokens(batch.ToString()))
            {
                if (!Key(token)) { return; }
            }
        }
    }

    // One key or report. False: quit.
    static bool Key(string token)
    {
        const string F12 = E + "[24~";
        lock (Gate)
        {
            if (_prefix)
            {
                _prefix = false;
                _status = "";
                switch (token)
                {
                    case F12: break; // sent below
                    case E: case "\t": SetFocus(false); DrawAll(); return true;
                    case "m": _minimised = !_minimised; Relayout(); return true;
                    case "z": _maximised = !_maximised; _minimised = false; Relayout(); return true;
                    case "k": _pty.Kill(); return true;
                    default: _status = "F12 then Esc, m, z, k or F12"; DrawMenu(); return true;
                }
            }
            else if (token == F12 && _focused)
            {
                _prefix = true;
                _status = "F12: Esc leave · m minimise · z maximise · k kill · F12 send F12";
                DrawMenu();
                return true;
            }

            if (token.StartsWith(E + "[<"))
            {
                var parts = token.Substring(3, token.Length - 4).Split(';');
                var press = token.EndsWith("M") && (int.Parse(parts[0]) & ~(4 | 8 | 16)) is 0 or 1 or 2;
                var y = int.Parse(parts[2]) - 1;
                var (top, _, rows, _) = PaneArea();
                var inPane = !_minimised ? y >= top - 1 && y <= top + rows : y == top - 1;
                if (press && inPane != _focused)
                {
                    if (_minimised) { _minimised = false; Relayout(); }
                    SetFocus(inPane);
                    DrawAll();
                    return true;
                }
            }

            if (!_focused)
            {
                switch (token)
                {
                    case "q": return false;
                    case "\r": case "\t": SetFocus(true); DrawAll(); return true;
                    case E + "[A": _listCursor = Math.Max(0, _listCursor - 1); DrawList(); return true;
                    case E + "[B": _listCursor = Math.Min(List.Length - 1, _listCursor + 1); DrawList(); return true;
                    default: return true;
                }
            }

            if (_minimised) { return true; }
            var program = new ArrayBufferWriter<byte>();
            _proxy.Input(token, program);
            if (program.WrittenCount > 0) { ToProgram(program.WrittenSpan.ToArray()); }
            return true;
        }
    }

    static void SetFocus(bool focused)
    {
        _focused = focused;
        var program = new ArrayBufferWriter<byte>();
        _proxy.Focus(focused, program);
        if (program.WrittenCount > 0) { ToProgram(program.WrittenSpan.ToArray()); }
    }

    // A new geometry: the proxy and the pseudo console change size, and the
    // program redraws (we keep no copy of what it drew).
    static void Relayout()
    {
        var (top, left, rows, columns) = PaneArea();
        _proxy.Move(top, left, rows, columns);
        Send(E + "[2J");
        DrawAll();
        if (_minimised) { return; }
        var console = new ArrayBufferWriter<byte>();
        _proxy.Clear(console);
        _out.Write(console.WrittenSpan);
        // Same size again (a restore): nudge it, so the program repaints.
        if (_pty.Columns == columns && _pty.Rows == rows) { _pty.Resize(columns, rows - 1); }
        _pty.Resize(columns, rows);
    }

    static void DrawAll()
    {
        var sb = new StringBuilder(E + "[0m" + E + "[?25l");
        sb.Append(At(0, 0) + E + "[2K" + E + "[94m PwrZTree terminal pane (proof of concept)" + E + "[0m");
        sb.Append(At(0, _width - 21) + E + "[93m" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + E + "[0m");
        Send(sb.ToString());
        if (!_maximised) { DrawList(); }
        DrawFrame();
        DrawMenu();
        PlaceCursor();
    }

    static void DrawList()
    {
        var sb = new StringBuilder(E + "[0m");
        var w = _width - 2;
        sb.Append(At(1, 0) + E + "[94m┌" + Label(" list ", w, '─') + "┐");
        for (var i = 0; i < 6; i++)
        {
            var text = (" " + List[i]).PadRight(w);
            var style = i == _listCursor ? (_focused ? E + "[96m" : E + "[30;106m") : E + "[96m";
            sb.Append(At(2 + i, 0) + E + "[94m│" + style + text + E + "[0;94m│");
        }

        sb.Append(At(8, 0) + E + "[94m└" + new string('─', w) + "┘" + E + "[0m");
        Send(sb.ToString());
        PlaceCursor();
    }

    // The pane's frame: title (the program's, else its name), focus and progress on the border.
    static void DrawFrame()
    {
        var (top, _, rows, columns) = PaneArea();
        var sb = new StringBuilder(E + "[0m");
        var title = " " + (_proxy?.Title is { Length: > 0 } t ? t : _name) + " ";
        if (title.Length > columns - 30) { title = title.Substring(0, Math.Max(0, columns - 31)) + "… "; }
        var colour = _focused ? E + "[97m" : E + "[94m";
        var progress = Progress();
        var right = (_focused ? " focused " : " F12 · click ") + progress;
        // ┌─┤ title ├ fill ┤ right ├┐ is exactly the terminal's width (escape codes take no cells).
        var visibleRight = System.Text.RegularExpressions.Regex.Replace(right, "\u001b\\[[0-9;]*m", "").Length;
        var fill = Math.Max(0, columns - title.Length - visibleRight - 5);
        if (_minimised)
        {
            sb.Append(At(top - 1, 0) + E + "[2K" + E + "[94m▸" + colour + title + E + "[94m· running · " + progress + E + "[94m · F12 m to restore" + E + "[0m");
            Send(sb.ToString());
            return;
        }

        sb.Append(At(top - 1, 0) + E + "[94m┌─┤" + colour + title + E + "[94m├" + new string('─', fill) + "┤" + E + "[92m" + right + E + "[94m├┐");
        for (var r = 0; r < rows; r++) { sb.Append(At(top + r, 0) + "│" + At(top + r, _width - 1) + "│"); }
        sb.Append(At(top + rows, 0) + "└" + new string('─', _width - 2) + "┘" + E + "[0m");
        Send(sb.ToString());
        PlaceCursor();
    }

    static string Progress()
    {
        if (_proxy is null || _proxy.Progress == ProgressState.Hidden) { return ""; }
        var colour = _proxy.Progress switch { ProgressState.Error => E + "[91m", ProgressState.Warning => E + "[93m", _ => E + "[92m" };
        if (_proxy.Progress == ProgressState.Indeterminate) { return colour + "⠿ working" + E + "[0m "; }
        var filled = _proxy.ProgressPercent / 10;
        return colour + new string('█', filled) + new string('░', 10 - filled) + $" {_proxy.ProgressPercent,3}%" + E + "[0m ";
    }

    static void DrawMenu()
    {
        var keys = _focused
            ? E + "[94mPANE  " + E + "[93mF12 Esc" + E + "[94m Leave  " + E + "[93mF12 m" + E + "[94m Minimise  " + E + "[93mF12 z" + E + "[94m Maximise  " + E + "[93mF12 k" + E + "[94m Kill  " + E + "[93mF12 F12" + E + "[94m Send F12"
            : E + "[94mLIST  " + E + "[93m↑↓" + E + "[94m Move  " + E + "[93mEnter" + E + "[94m Pane  " + E + "[93mq" + E + "[94m Quit  " + E + "[90m(click the pane to focus it)";
        Send(E + "[0m" + At(_height - 2, 0) + E + "[2K" + keys + At(_height - 1, 0) + E + "[2K" + E + "[90m " + _status + E + "[0m");
        PlaceCursor();
    }

    // The real cursor: on the program's, when the pane has focus.
    static void PlaceCursor()
    {
        if (_proxy is null) { return; }
        var console = new ArrayBufferWriter<byte>();
        if (_focused && !_minimised)
        {
            var (row, column) = _proxy.TerminalCursor;
            Send(At(row, column) + E + "[" + _proxy.CursorShape + " q" + (_proxy.CursorVisible ? E + "[?25h" : ""));
        }
        else
        {
            Send(E + "[?25l");
        }
    }

    static string Label(string text, int width, char fill) => text + new string(fill, Math.Max(0, width - text.Length));

    static string At(int row, int column) => E + "[" + (row + 1) + ";" + (column + 1) + "H";

    static void Send(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        _out.Write(bytes, 0, bytes.Length);
        _out.Flush();
    }
}
'@

try {
    [PaneDemo]::Run($Program, [string[]]$Arguments)
}
finally {
    Remove-Item $shadow -Recurse -Force -ErrorAction SilentlyContinue
}
