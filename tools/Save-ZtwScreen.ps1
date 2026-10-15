<#
.SYNOPSIS
    Saves the current screen of a wmux session as JSON, ANSI and plain text.

.DESCRIPTION
    Used to record ZTreeWin's screens for the clean-room spec. Writes
    <Name>.json (text plus one console attribute per cell), <Name>.ans
    (redraws in colour: Get-Content -Raw <Name>.ans | Write-Host) and
    <Name>.txt into OutDir, which defaults to the gitignored reference folder.

.EXAMPLE
    .\tools\Save-ZtwScreen.ps1 -Name 01-main
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^[\w.-]+$')]
    [string]$Name,

    [string]$Session = 'ztw',

    [string]$OutDir = (Join-Path $PSScriptRoot '..\reference\screens'),

    # wmux 0.4+ is required for --format json/ansi. WMUX_EXE overrides PATH.
    [string]$Wmux = $(if ($env:WMUX_EXE) { $env:WMUX_EXE } else { 'wmux.exe' })
)

$exe = Get-Command $Wmux -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $exe) {
    Write-Error "wmux not found ('$Wmux'). Install wmux 0.4+ or set `$env:WMUX_EXE."
    return
}
New-Item -ItemType Directory -Force $OutDir | Out-Null
$base = Join-Path (Resolve-Path $OutDir) $Name

foreach ($format in 'json', 'ansi', 'text') {
    $ext = @{ json = 'json'; ansi = 'ans'; text = 'txt' }[$format]
    Write-Verbose "Capturing $Session as $format -> $base.$ext"
    $out = & $exe.Source capture -t $Session --format $format
    if ($LASTEXITCODE -ne 0) {
        Write-Error "wmux capture failed for session '$Session' ($format)."
        return
    }
    [IO.File]::WriteAllText("$base.$ext", ($out -join "`n"), [Text.UTF8Encoding]::new($false))
}
Get-Item "$base.json", "$base.ans", "$base.txt"
