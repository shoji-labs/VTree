<#
.SYNOPSIS
    Smoke test of the Surface layer in a real terminal: draw a ZTW-like frame,
    render it, change part of it, render again (diff only), report bytes sent.
#>
[CmdletBinding()]
param(
    [string]$Assembly = (Join-Path $PSScriptRoot '..\src\ShojiTty.Terminal\bin\Debug\net10.0\ShojiTty.Terminal.dll')
)

# Load a private copy of the library: Add-Type locks the DLL for the life of
# the session, which would block the next build. Best run in a child pwsh
# (pwsh -NoProfile -File <script>) so nothing stays loaded afterwards.
$shadowDir = Join-Path ([IO.Path]::GetTempPath()) ("ShojiTty.Terminal-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $shadowDir | Out-Null
Copy-Item (Resolve-Path $Assembly) $shadowDir
Add-Type -Path (Join-Path $shadowDir 'ShojiTty.Terminal.dll')
$output = [ShojiTty.Terminal.ConsoleTerminalOutput]::new()
$term = [ShojiTty.Terminal.Terminal]::new($output, [ShojiTty.Terminal.TerminalSize]::new([Console]::WindowWidth, [Console]::WindowHeight), $null)
$renderer = [ShojiTty.Terminal.SurfaceRenderer]::new($term)

$h = 8; $w = 40
$surface = [ShojiTty.Terminal.Surface]::new($h, $w)
$frame = [ShojiTty.Terminal.Style]::Colors([ShojiTty.Terminal.Color]::BrightCyan, [ShojiTty.Terminal.Color]::Blue)
$text = [ShojiTty.Terminal.Style]::Colors([ShojiTty.Terminal.Color]::BrightYellow, [ShojiTty.Terminal.Color]::Blue)
$bar = [ShojiTty.Terminal.Style]::Colors([ShojiTty.Terminal.Color]::Black, [ShojiTty.Terminal.Color]::White)

$c = $surface.Canvas
$c.Clear($text)
$c.Write(0, 0, ('┌' + ('─' * ($w - 2)) + '┐'), $frame) | Out-Null
for ($r = 1; $r -lt $h - 1; $r++) { $c.Write($r, 0, '│', $frame) | Out-Null; $c.Write($r, $w - 1, '│', $frame) | Out-Null }
$c.Write($h - 1, 0, ('└' + ('─' * ($w - 2)) + '┘'), $frame) | Out-Null
$inner = $c.Sub([ShojiTty.Terminal.Rect]::new(1, 1, $h - 2, $w - 2))
$names = 'src', 'docs', 'build', 'assets', 'archive', 'tmp'
for ($i = 0; $i -lt $names.Count; $i++) { $inner.Write($i, 1, "├──$($names[$i])", $text) | Out-Null }
$inner.Fill([ShojiTty.Terminal.Rect]::new(0, 0, 1, $w - 2), ' ', $bar)
$inner.Write(0, 1, '├──src', $bar) | Out-Null

$tx = $term.BeginWrite(); try { $tx.MoveTo(0, 0); $tx.EraseScreen() } finally { $tx.Dispose() }
$renderer.Render($surface, [ShojiTty.Terminal.CellPosition]::new(1, 2))

# Move the highlight bar down one row: only two rows should be resent.
$inner.Fill([ShojiTty.Terminal.Rect]::new(0, 0, 1, $w - 2), ' ', $text)
$inner.Write(0, 1, '├──src', $text) | Out-Null
$inner.Fill([ShojiTty.Terminal.Rect]::new(1, 0, 1, $w - 2), ' ', $bar)
$inner.Write(1, 1, '├──docs', $bar) | Out-Null
$renderer.Render($surface, [ShojiTty.Terminal.CellPosition]::new(1, 2))

$tx = $term.BeginWrite(); try { $tx.MoveTo($h + 2, 0); $tx.Write('SURFACE-DONE') } finally { $tx.Dispose() }
$term.Dispose() # restores the console's output encoding
