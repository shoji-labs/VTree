<#
.SYNOPSIS
    Demonstrates a VT scrolling region (DECSTBM) under a fixed UI.

.DESCRIPTION
    Draws a fixed mock "tree" panel at the top of the alternate screen, sets
    the scrolling region (ESC [ top ; bottom r) to the rows below it, and
    streams output into the region. The panel never moves while the region
    scrolls.

    Keys while running:
      M  maximise the output region (UI collapses to one title row)
      R  restore the region below the UI
      Q  quit (always restores margins, cursor and the main screen)

    Works in any VT terminal: Windows Terminal, conhost, over SSH, Linux,
    macOS. Prototype for PwrZTree's output region; not part of the module.
#>
[CmdletBinding()]
param(
    # Rows reserved for the fixed UI when the region is restored.
    [ValidateRange(3, 40)]
    [int]$UiRows = 12,

    # Lines of output to stream.
    [int]$Lines = 400,

    # Delay between lines, to watch it scroll.
    [int]$DelayMs = 15
)

$e = [char]27
$out = [Console]::Out
function Emit([string]$s) { $out.Write($s); $out.Flush() }

function Draw-Ui([int]$rows, [int]$width) {
    # Absolute positioning (CUP) is not limited by the scrolling region, so
    # the UI can be drawn anywhere while the region keeps scrolling.
    $bar = '─' * ($width - 2)
    Emit "$e[s$e[?25l$e[1;1H$e[0;96;44m┌$bar┐"
    for ($r = 2; $r -lt $rows; $r++) {
        $text = if ($r -eq 2) { ' PwrZTree scroll-region demo   M maximise   R restore   Q quit' } else { " │  ├──folder$($r - 2)" }
        Emit "$e[$r;1H$e[0;93;44m│$($text.PadRight($width - 2).Substring(0, $width - 2))│"
    }
    if ($rows -ge 2) { Emit "$e[$rows;1H$e[0;96;44m└$bar┘" }
    Emit "$e[0m$e[u$e[?25h"
}

function Set-Region([int]$top, [int]$height) {
    # DECSTBM: rows top..bottom (1-based, inclusive) scroll; the rest is fixed.
    Emit "$e[$top;${height}r"
    # Setting margins homes the cursor; put it at the bottom of the region.
    Emit "$e[$height;1H"
}

$width = [Console]::WindowWidth
$height = [Console]::WindowHeight
$top = $UiRows + 1

Emit "$e[?1049h$e[2J"          # alternate screen, cleared
try {
    Draw-Ui $UiRows $width
    Set-Region $top $height

    for ($i = 1; $i -le $Lines; $i++) {
        if ([Console]::KeyAvailable) {
            $k = [Console]::ReadKey($true).Key
            if ($k -eq 'Q') { break }
            if ($k -eq 'M') { $top = 2;            Emit "$e[2J"; Draw-Ui 1 $width;       Set-Region $top $height }
            if ($k -eq 'R') { $top = $UiRows + 1;  Emit "$e[2J"; Draw-Ui $UiRows $width; Set-Region $top $height }
        }
        # A plain newline at the bottom margin scrolls only the region.
        Emit ("{0:000}  {1}  region rows {2}-{3} of {4}`n" -f $i, (Get-Date -Format 'HH:mm:ss.fff'), $top, $height, $height)
        Start-Sleep -Milliseconds $DelayMs
    }
    Emit "`n-- done; press any key --"
    [void][Console]::ReadKey($true)
}
finally {
    # Always undo: full-screen margins (ESC [ r), visible cursor, colours,
    # main screen. Margins are per buffer, so the main screen's are untouched.
    Emit "$e[r$e[0m$e[?25h$e[?1049l"
}
