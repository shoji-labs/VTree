<#
.SYNOPSIS
    Walks ZTreeWin through its windows and command prompts, capturing each.

.DESCRIPTION
    Starts ZTreeWin in a wmux --legacy session on a sandbox tree, then runs a
    list of steps. Each step presses keys, waits for the screen to settle,
    saves it with Save-ZtwScreen.ps1, then presses its reset keys (usually
    Esc) to return to the main screen.

    Steps only open prompts and cancel them; nothing confirms an operation.
    Even so, always pass a throwaway -Root: the command keys include Delete,
    Move, Rename and Prune.

.EXAMPLE
    .\tools\Invoke-ZtwTour.ps1 -Root $sandbox
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateScript({ Test-Path $_ -PathType Container })]
    [string]$Root,

    [string]$ZtwExe = (Join-Path $env:OneDrive 'Apps\ZtreeWin\ZTW64.EXE'),

    [string]$Session = 'ztw',

    [string]$Wmux = $(if ($env:WMUX_EXE) { $env:WMUX_EXE } else { 'wmux.exe' }),

    # Run only steps whose name matches.
    [string]$Filter = '*'
)

$ErrorActionPreference = 'Stop'
$save = Join-Path $PSScriptRoot 'Save-ZtwScreen.ps1'
$wmux = (Get-Command $Wmux -CommandType Application | Select-Object -First 1).Source

function Send-Key([string[]]$Keys) {
    if (-not $Keys) { return }
    Write-Verbose "Keys: $($Keys -join ' ')"
    & $wmux key -t $Session @Keys
    if ($LASTEXITCODE -ne 0) { throw "wmux key failed: $Keys" }
}

# --- start a fresh session on the sandbox --------------------------------------
function Test-Session { [bool](& $wmux ls | Where-Object { $_ -like "$Session`t*" }) }
function Wait-Session([bool]$Running) {
    $deadline = (Get-Date).AddSeconds(20)
    while ((Test-Session) -ne $Running) {
        if ((Get-Date) -gt $deadline) { throw "session '$Session' did not $(if ($Running) { 'start' } else { 'stop' }) within 20s" }
        Start-Sleep -Milliseconds 200
    }
}

# A killed server takes a moment to release its pipe name; starting a new
# session with the same name before then fails.
if (Test-Session) {
    Write-Verbose "Killing existing session '$Session'."
    & $wmux kill $Session *> $null
    Wait-Session $false
}
Write-Verbose "Starting $ZtwExe on $Root"
# Start-Process, not &: `wmux new` leaves a detached server running, and a
# direct call waits on it as if it had hung.
Start-Process $wmux -WindowStyle Hidden -RedirectStandardOutput ([IO.Path]::GetTempFileName()) -ArgumentList @(
    'new', '-d', '-s', $Session, '--legacy', '--', $ZtwExe, '/AUTO', $Root) | Out-Null
Wait-Session $true
& $wmux capture -t $Session --wait-for COMMANDS --timeout 30 | Out-Null

# Each step: Name, Keys to reach the screen, Reset keys to get back.
# Directory Window command letters open a prompt on the bottom lines; Esc
# cancels it. File Window steps start with Enter and end by leaving it.
$steps = @(
    @{ Name = '01-dir-main' ;          Keys = @() ;                 Reset = @() }
    @{ Name = '02-dir-expand-all' ;    Keys = @('*') ;              Reset = @() }
    @{ Name = '03-dir-cursor-src' ;    Keys = @('Down', 'Down', 'Down', 'Down', 'Down', 'Down', 'Down', 'Down', 'Down', 'Down') ; Reset = @('Home') }
    @{ Name = '04-file-window' ;       Keys = @('Enter') ;          Reset = @('Esc') }
    @{ Name = '05-file-window-big' ;   Keys = @('Enter', 'Enter') ; Reset = @('Esc', 'Esc') }
    @{ Name = '06-file-showall' ;      Keys = @('s') ;              Reset = @('Esc') }
    @{ Name = '07-file-branch' ;       Keys = @('b') ;              Reset = @('Esc') }
    @{ Name = '08-split' ;             Keys = @('F8') ;             Reset = @('F8') }
    @{ Name = '09-help' ;              Keys = @('F1') ;             Reset = @('Esc') }
    @{ Name = '10-filespec-prompt' ;   Keys = @('f') ;              Reset = @('Esc') }
    @{ Name = '11-log-prompt' ;        Keys = @('l') ;              Reset = @('Esc') }
    @{ Name = '12-avail' ;             Keys = @('a') ;              Reset = @('Esc') }
    @{ Name = '13-compare-prompt' ;    Keys = @('c') ;              Reset = @('Esc') }
    @{ Name = '14-make-prompt' ;       Keys = @('m') ;              Reset = @('Esc') }
    @{ Name = '15-rename-prompt' ;     Keys = @('r') ;              Reset = @('Esc') }
    @{ Name = '16-delete-prompt' ;     Keys = @('d') ;              Reset = @('Esc') }
    @{ Name = '17-execute-prompt' ;    Keys = @('x') ;              Reset = @('Esc') }
    @{ Name = '18-newdate-prompt' ;    Keys = @('n') ;              Reset = @('Esc') }
    @{ Name = '19-print-prompt' ;      Keys = @('p') ;              Reset = @('Esc') }
    @{ Name = '20-tag-branch' ;        Keys = @('t') ;              Reset = @('u') }
    @{ Name = '21-stats' ;             Keys = @('?') ;              Reset = @('Esc') }
    @{ Name = '22-menu-f9' ;           Keys = @('F9') ;             Reset = @('Esc') }
    @{ Name = '23-quit-prompt' ;       Keys = @('q') ;              Reset = @('Esc') }
    @{ Name = '24-file-tag-all' ;      Keys = @('Enter', 'Ctrl-t') ; Reset = @('Ctrl-u', 'Esc') }
    @{ Name = '25-file-view' ;         Keys = @('Enter', 'v') ;     Reset = @('Esc', 'Esc') }
    @{ Name = '26-file-copy-prompt' ;  Keys = @('Enter', 'c') ;     Reset = @('Esc', 'Esc') }
    @{ Name = '27-file-sort-prompt' ;  Keys = @('Enter', 'Alt-s') ; Reset = @('Esc', 'Esc') }
    @{ Name = '28-dir-alt-graft' ;     Keys = @('Alt-g') ;          Reset = @('Esc') }
)

$selected = $steps | Where-Object { $_.Name -like $Filter }
$i = 0
foreach ($step in $selected) {
    $i++
    Write-Progress -Activity 'ZTreeWin tour' -Status $step.Name -PercentComplete (100 * $i / $selected.Count)
    Send-Key $step.Keys
    Start-Sleep -Milliseconds 400   # let the redraw finish
    & $save -Name $step.Name -Session $Session -Wmux $wmux | Out-Null
    Send-Key $step.Reset
    Start-Sleep -Milliseconds 200
}
Write-Progress -Activity 'ZTreeWin tour' -Completed
Get-ChildItem (Join-Path $PSScriptRoot '..\reference\screens') -Filter *.txt | Select-Object Name, Length
