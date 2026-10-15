<#
.SYNOPSIS
    Windows probe: with ENABLE_VIRTUAL_TERMINAL_INPUT on, does Console.ReadKey
    deliver mouse-wheel reports as characters?

.DESCRIPTION
    Turns on VT input mode for stdin, enables SGR mouse reporting, then shows
    what Console.ReadKey returns for each key or wheel notch: the character
    code, the ConsoleKey, and the text assembled so far. A wheel notch should
    show up as ESC [ < 64 ; x ; y M (up) or 65 (down).
    Everything is restored on exit. Prototype; not part of the library.
#>
[CmdletBinding()]
param([int]$Seconds = 15)

if (-not $IsWindows) { 'Windows only: Linux and macOS terminals already send VT input.'; return }

Add-Type -Namespace Probe -Name Con -MemberDefinition @'
[DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr GetStdHandle(int n);
[DllImport("kernel32.dll", SetLastError = true)] public static extern bool GetConsoleMode(IntPtr h, out uint mode);
[DllImport("kernel32.dll", SetLastError = true)] public static extern bool SetConsoleMode(IntPtr h, uint mode);
'@

$ENABLE_VIRTUAL_TERMINAL_INPUT = 0x0200
$stdin = [Probe.Con]::GetStdHandle(-10)
$mode = 0
if (-not [Probe.Con]::GetConsoleMode($stdin, [ref]$mode)) { throw "GetConsoleMode failed: $([Runtime.InteropServices.Marshal]::GetLastWin32Error())" }
"stdin mode before: 0x{0:X4}  (VT input {1})" -f $mode, [bool]($mode -band $ENABLE_VIRTUAL_TERMINAL_INPUT)

$e = [char]27
try {
    if (-not [Probe.Con]::SetConsoleMode($stdin, $mode -bor $ENABLE_VIRTUAL_TERMINAL_INPUT)) { throw "SetConsoleMode failed: $([Runtime.InteropServices.Marshal]::GetLastWin32Error())" }
    $now = 0; [void][Probe.Con]::GetConsoleMode($stdin, [ref]$now)
    "stdin mode now:    0x{0:X4}" -f $now
    [Console]::Out.Write("$e[?1000h$e[?1006h")
    "Scroll the wheel (and press a few keys) for $Seconds seconds..."
    $deadline = (Get-Date).AddSeconds($Seconds)
    $text = ''
    while ((Get-Date) -lt $deadline) {
        if (-not [Console]::KeyAvailable) { Start-Sleep -Milliseconds 10; continue }
        $k = [Console]::ReadKey($true)
        $text += $k.KeyChar
        $shown = ($text -replace "$e", 'ESC')
        "  char 0x{0:X2}  key {1,-12} so far: {2}" -f [int]$k.KeyChar, $k.Key, $shown.Substring([Math]::Max(0, $shown.Length - 40))
    }
}
finally {
    [Console]::Out.Write("$e[?1006l$e[?1000l")
    [void][Probe.Con]::SetConsoleMode($stdin, $mode)
    "stdin mode restored: 0x{0:X4}" -f $mode
}
