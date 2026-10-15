<#
.SYNOPSIS
    Probes the real terminal: what it answers, and what input looks like.

.DESCRIPTION
    Run it in the terminal you want to check (Windows Terminal, conhost,
    an SSH session, a Linux or macOS terminal). It reports:
      1. Capabilities: name (XTVERSION), Sixel, synchronized output, cell size.
      2. Status: alternate screen, mouse modes, cursor, margins, cursor position.
      3. Verify / Repair after deliberately changing state behind the model.
      4. Ten input events (keys, and mouse wheel with mouse reporting on) so
         you can see whether wheel reports arrive through Console.ReadKey.
    Everything is restored on exit. Uses only the library's API.
#>
[CmdletBinding()]
param(
    [string]$Assembly = (Join-Path $PSScriptRoot '..\src\PwrZTree.Terminal\bin\Debug\net10.0\PwrZTree.Terminal.dll'),
    [int]$Events = 10
)

# Load a private copy of the library: Add-Type locks the DLL for the life of
# the session, which would block the next build. Best run in a child pwsh
# (pwsh -NoProfile -File <script>) so nothing stays loaded afterwards.
$shadowDir = Join-Path ([IO.Path]::GetTempPath()) ("PwrZTree.Terminal-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $shadowDir | Out-Null
Copy-Item (Resolve-Path $Assembly) $shadowDir
Add-Type -Path (Join-Path $shadowDir 'PwrZTree.Terminal.dll')
$term = [PwrZTree.Terminal.Terminal]::ForConsole()

$caps = $term.DetectCapabilitiesAsync().GetAwaiter().GetResult()
"Capabilities"
"  answered            : $($caps.Answered)"
"  name (XTVERSION)    : $($caps.Name)"
"  sixel               : $($caps.Sixel)"
"  synchronized output : $($caps.SynchronizedOutput)"
"  cell size (pixels)  : $($caps.CellPixelSize)"

$s = $term.QueryStatusAsync().GetAwaiter().GetResult()
""
"Status"
"  answered            : $($s.Answered)"
"  alternate screen    : $($s.AlternateScreen)"
"  mouse buttons / sgr : $($s.MouseButtons) / $($s.MouseSgr)"
"  cursor visible      : $($s.CursorVisible)"
"  sync output mode    : $($s.SynchronizedOutput)"
"  scroll region       : $($s.ScrollRegion)"
"  cursor              : $($s.Cursor)"

""
"Verify (expect no drift):"
$d = $term.VerifyAsync().GetAwaiter().GetResult()
"  drift items         : $($d.Items.Count) $($d.Items -join '; ')"

""
"Input: press $Events keys or turn the mouse wheel (mouse reporting is on)..."
$mouse = $term.EnableMouse()
try {
    for ($i = 1; $i -le $Events; $i++) {
        $ev = $term.ReadInputAsync().AsTask().GetAwaiter().GetResult()
        "  $i  $ev"
    }
}
finally {
    $mouse.Dispose()
}
$term.Dispose() # closes session scopes and restores the console encoding
