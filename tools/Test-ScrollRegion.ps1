<#
.SYNOPSIS
    Demonstrates a VT scrolling region (DECSTBM) under a fixed UI, with
    mouse-wheel scrollback.

.DESCRIPTION
    Draws a fixed mock "tree" panel at the top of the alternate screen, sets
    the scrolling region (ESC [ top ; bottom r) to the rows below it, and
    streams output into the region. The panel never moves while the region
    scrolls.

    Every line is also kept in our own buffer, because the terminal keeps no
    scrollback for a region. The mouse wheel (SGR mouse reporting,
    ESC [ ? 1000 h + ESC [ ? 1006 h) scrolls back through that buffer by
    redrawing the region; while scrolled back, new lines are buffered and
    the region stays put until you scroll to the bottom again.

    Keys while running:
      wheel  scroll back / forward
      M      maximise the output region (UI collapses to one title row)
      R      restore the region below the UI
      End    jump back to live output
      Q      quit (always restores margins, mouse mode, cursor, main screen)

    The status row shows the last raw mouse report received, to check that
    the terminal delivers them through [Console]::ReadKey intact.

    Prototype for PwrZTree's output region; not part of the module.
#>
[CmdletBinding()]
param(
    [ValidateRange(3, 40)]
    [int]$UiRows = 12,

    [int]$Lines = 400,

    [int]$DelayMs = 15,

    # Lines moved per wheel notch.
    [int]$WheelStep = 3
)

$e = [char]27
$out = [Console]::Out
function Emit([string]$s) { $out.Write($s); $out.Flush() }

$width = [Console]::WindowWidth
$height = [Console]::WindowHeight
$uiRows = $UiRows
$top = $uiRows + 1
$buffer = [Collections.Generic.List[string]]::new()
$offset = 0            # lines scrolled back from the live bottom
$lastMouse = '(none yet)'

function Draw-Ui {
    $bar = '─' * ($width - 2)
    Emit "$e[?25l$e[1;1H$e[0;96;44m┌$bar┐"
    for ($r = 2; $r -lt $uiRows; $r++) {
        $text = switch ($r) {
            2 { ' Scroll-region demo   wheel scroll   M maximise   R restore   End live   Q quit' }
            3 { " Buffer: $($buffer.Count) lines   scrolled back: $offset   last mouse report: $lastMouse" }
            default { " │  ├──folder$($r - 3)" }
        }
        Emit "$e[$r;1H$e[0;93;44m│$($text.PadRight($width - 2).Substring(0, $width - 2))│"
    }
    if ($uiRows -ge 2) { Emit "$e[$uiRows;1H$e[0;96;44m└$bar┘" }
    if ($uiRows -eq 1) {
        $t = " Scroll-region demo (maximised)  R restore  scrolled back: $offset "
        Emit "$e[1;1H$e[0;30;46m$($t.PadRight($width).Substring(0, $width))"
    }
    Emit "$e[0m"
}

function Set-Region {
    # DECSTBM: rows top..height scroll; everything above stays fixed.
    Emit "$e[$top;${height}r"
}

function Redraw-Region {
    # Paint the region from our buffer, `$offset` lines back from the end.
    $rows = $height - $top + 1
    $end = $buffer.Count - $offset
    $start = [Math]::Max(0, $end - $rows)
    for ($i = 0; $i -lt $rows; $i++) {
        $line = if ($start + $i -lt $end) { $buffer[$start + $i] } else { '' }
        Emit "$e[$($top + $i);1H$e[2K$($line.Substring(0, [Math]::Min($line.Length, $width)))"
    }
    Emit "$e[$height;1H"
}

function Read-Input {
    # Returns a hashtable describing one key or mouse event, or $null.
    if (-not [Console]::KeyAvailable) { return $null }
    $k = [Console]::ReadKey($true)
    if ($k.KeyChar -ne $e) { return @{ Key = $k.Key } }
    # An ESC: collect the rest of the sequence that arrived with it.
    $seq = ''
    $deadline = [DateTime]::UtcNow.AddMilliseconds(30)
    while ([DateTime]::UtcNow -lt $deadline) {
        if ([Console]::KeyAvailable) {
            $c = [Console]::ReadKey($true).KeyChar
            $seq += $c
            if ($c -match '[A-Za-z~]') { break }
        }
    }
    if ($seq -match '^\[<(\d+);(\d+);(\d+)([Mm])$') {
        $script:lastMouse = "ESC$seq"
        return @{ Mouse = [int]$Matches[1]; X = [int]$Matches[2]; Y = [int]$Matches[3] }
    }
    return @{ Key = 'Escape'; Sequence = $seq }
}

function Scroll([int]$delta) {
    $max = [Math]::Max(0, $buffer.Count - ($height - $top + 1))
    $script:offset = [Math]::Min($max, [Math]::Max(0, $offset + $delta))
    Draw-Ui; Redraw-Region
}

function Set-Layout([int]$rows) {
    $script:uiRows = $rows
    $script:top = $rows + 1
    Emit "$e[2J"; Draw-Ui; Set-Region; Redraw-Region
}

# Alternate screen, cleared; SGR mouse reporting on.
Emit "$e[?1049h$e[2J$e[?1000h$e[?1006h"
try {
    Draw-Ui; Set-Region; Emit "$e[$height;1H"
    $i = 0
    $done = $false
    while (-not $done) {
        while ($ev = Read-Input) {
            if ($ev.Mouse -eq 64) { Scroll $WheelStep }
            elseif ($ev.Mouse -eq 65) { Scroll (-$WheelStep) }
            elseif ($ev.Key -eq 'Q') { $done = $true; break }
            elseif ($ev.Key -eq 'M') { Set-Layout 1 }
            elseif ($ev.Key -eq 'R') { Set-Layout $UiRows }
            elseif ($ev.Key -eq 'End') { Scroll (-$offset) }
        }
        if ($done) { break }
        if ($i -lt $Lines) {
            $i++
            $line = '{0:000}  {1}' -f $i, (Get-Date -Format 'HH:mm:ss.fff')
            $buffer.Add($line)
            if ($offset -eq 0) {
                # Live: a newline at the bottom margin scrolls only the region.
                Emit "$e[$height;1H`n$line"
            } else {
                $offset++   # keep the scrolled-back view where it is
            }
            if ($i % 25 -eq 0) { Draw-Ui; Emit "$e[$height;1H" }
            Start-Sleep -Milliseconds $DelayMs
        } else {
            Start-Sleep -Milliseconds 20
        }
    }
}
finally {
    # Undo everything, on every exit path: mouse reporting, margins,
    # colours, cursor, main screen. Margins are per buffer.
    Emit "$e[?1006l$e[?1000l$e[r$e[0m$e[?25h$e[?1049l"
}
