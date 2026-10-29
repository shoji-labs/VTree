<#
.SYNOPSIS
    Smoke test of ShojiTty.Terminal in a real terminal: fixed header,
    scrolling region, streamed output, cursor model checked against reality.

.DESCRIPTION
    Uses only the library's high-level API (no escape sequences here).
    Prints MODEL-CURSOR=<row>,<col> on the last line so a driver (e.g. wmux
    capture) can compare the model with where the terminal actually put the
    text. Leaves the region and attributes as the library restores them.
#>
[CmdletBinding()]
param(
    [string]$Assembly = (Join-Path $PSScriptRoot '..\src\ShojiTty.Terminal\bin\Debug\net10.0\ShojiTty.Terminal.dll'),
    [int]$Lines = 50,
    [int]$HeaderRows = 3
)

# Load a private copy of the library: Add-Type locks the DLL for the life of
# the session, which would block the next build. Best run in a child pwsh
# (pwsh -NoProfile -File <script>) so nothing stays loaded afterwards.
$shadowDir = Join-Path ([IO.Path]::GetTempPath()) ("ShojiTty.Terminal-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $shadowDir | Out-Null
Copy-Item (Resolve-Path $Assembly) $shadowDir
Add-Type -Path (Join-Path $shadowDir 'ShojiTty.Terminal.dll')
$term = [ShojiTty.Terminal.Terminal]::ForConsole()
try {
    $height = $term.Size.Height
    $style = [ShojiTty.Terminal.Style]::Colors([ShojiTty.Terminal.Color]::BrightYellow, [ShojiTty.Terminal.Color]::Blue)

    $tx = $term.BeginWrite()
    try {
        $tx.MoveTo(0, 0); $tx.EraseScreen()
        $s = $tx.PushStyle($style)
        for ($r = 0; $r -lt $HeaderRows; $r++) {
            $tx.MoveTo($r, 0)
            $tx.Write(("HEADER ROW $r (must stay fixed)").PadRight($term.Size.Width))
        }
        $s.Dispose()
    } finally { $tx.Dispose() }

    $region = $term.SetScrollRegion($HeaderRows, $height - 1)
    $tx = $term.BeginWrite()
    try {
        $tx.MoveTo($height - 1, 0)
        for ($i = 1; $i -le $Lines; $i++) {
            $tx.NewLine()
            $tx.Write("line $i")
        }
        
        $model = $tx.Cursor
    } finally { $tx.Dispose() }

    $region.Dispose()
    $tx = $term.BeginWrite()
    try {
        $tx.MoveTo($height - 1, 0)
        $tx.Write("MODEL-CURSOR-AFTER-LINES=$($model.Row),$($model.Column)")
    } finally { $tx.Dispose() }
}
finally {
    $term.Dispose() # closes session scopes and restores the console encoding
}
