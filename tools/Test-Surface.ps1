<#
.SYNOPSIS
    Smoke test of the Surface layer in a real terminal: draw a ZTW-like frame,
    render it, change part of it, render again (diff only), report bytes sent.
#>
[CmdletBinding()]
param(
    [string]$Assembly = (Join-Path $PSScriptRoot '..\src\PwrZTree.Terminal\bin\Debug\net10.0\PwrZTree.Terminal.dll')
)

# Load a private copy of the library: Add-Type locks the DLL for the life of
# the session, which would block the next build. Best run in a child pwsh
# (pwsh -NoProfile -File <script>) so nothing stays loaded afterwards.
$shadowDir = Join-Path ([IO.Path]::GetTempPath()) ("PwrZTree.Terminal-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $shadowDir | Out-Null
Copy-Item (Resolve-Path $Assembly) $shadowDir
Add-Type -Path (Join-Path $shadowDir 'PwrZTree.Terminal.dll')
$output = [PwrZTree.Terminal.ConsoleTerminalOutput]::new()
$term = [PwrZTree.Terminal.Terminal]::new($output, [PwrZTree.Terminal.TerminalSize]::new([Console]::WindowWidth, [Console]::WindowHeight), $null)
$renderer = [PwrZTree.Terminal.SurfaceRenderer]::new($term)

$h = 8; $w = 40
$surface = [PwrZTree.Terminal.Surface]::new($h, $w)
$frame = [PwrZTree.Terminal.Style]::Colors([PwrZTree.Terminal.Color]::BrightCyan, [PwrZTree.Terminal.Color]::Blue)
$text = [PwrZTree.Terminal.Style]::Colors([PwrZTree.Terminal.Color]::BrightYellow, [PwrZTree.Terminal.Color]::Blue)
$bar = [PwrZTree.Terminal.Style]::Colors([PwrZTree.Terminal.Color]::Black, [PwrZTree.Terminal.Color]::White)

$c = $surface.Canvas
$c.Clear($text)
$c.Write(0, 0, ('┌' + ('─' * ($w - 2)) + '┐'), $frame) | Out-Null
for ($r = 1; $r -lt $h - 1; $r++) { $c.Write($r, 0, '│', $frame) | Out-Null; $c.Write($r, $w - 1, '│', $frame) | Out-Null }
$c.Write($h - 1, 0, ('└' + ('─' * ($w - 2)) + '┘'), $frame) | Out-Null
$inner = $c.Sub([PwrZTree.Terminal.Rect]::new(1, 1, $h - 2, $w - 2))
$names = 'src', 'docs', 'build', 'assets', 'archive', 'tmp'
for ($i = 0; $i -lt $names.Count; $i++) { $inner.Write($i, 1, "├──$($names[$i])", $text) | Out-Null }
$inner.Fill([PwrZTree.Terminal.Rect]::new(0, 0, 1, $w - 2), ' ', $bar)
$inner.Write(0, 1, '├──src', $bar) | Out-Null

$tx = $term.BeginWrite(); try { $tx.MoveTo(0, 0); $tx.EraseScreen() } finally { $tx.Dispose() }
$renderer.Render($surface, [PwrZTree.Terminal.CellPosition]::new(1, 2))

# Move the highlight bar down one row: only two rows should be resent.
$inner.Fill([PwrZTree.Terminal.Rect]::new(0, 0, 1, $w - 2), ' ', $text)
$inner.Write(0, 1, '├──src', $text) | Out-Null
$inner.Fill([PwrZTree.Terminal.Rect]::new(1, 0, 1, $w - 2), ' ', $bar)
$inner.Write(1, 1, '├──docs', $bar) | Out-Null
$renderer.Render($surface, [PwrZTree.Terminal.CellPosition]::new(1, 2))

$tx = $term.BeginWrite(); try { $tx.MoveTo($h + 2, 0); $tx.Write('SURFACE-DONE') } finally { $tx.Dispose() }
$term.Dispose() # restores the console's output encoding
