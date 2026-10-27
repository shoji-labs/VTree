<#
.SYNOPSIS
    Records the README's demo GIF: Show-LiveTree playing tools\demo.play in a
    real Windows Terminal window, captured frame by frame.

.DESCRIPTION
    Opens a full-screen Windows Terminal window running the demo on a throwaway
    sandbox, without your profile, theme or history (its own history file),
    and with -PlayFile, so the keys are played inside PwrZTree: nothing is sent
    to the desktop and your mouse is never touched. Meanwhile the window is
    captured with PrintWindow (it may be behind other windows, not minimised)
    at -Fps, each frame scaled to -Width, until the demo quits and the window
    closes. ffmpeg then makes the GIF with one palette for the whole film.
    The frames before PwrZTree draws and after it quits are left out.
    Windows only; ffmpeg must be on PATH. Build first (dotnet build with the
    artifacts path below, or -Bin).

.EXAMPLE
    .\tools\Record-Demo.ps1 -Out docs\design\demo.gif
#>
[CmdletBinding()]
param(
    [string]$Out = (Join-Path $PSScriptRoot '..\docs\design\demo.gif'),
    [string]$PlayFile = (Join-Path $PSScriptRoot 'demo.play'),
    [string]$Bin = (Join-Path ([IO.Path]::GetTempPath()) 'pwrztree-artifacts\bin\PwrZTree\debug'),
    # Frames a second, captured and in the GIF.
    [int]$Fps = 8,
    # The GIF's width in pixels (the height follows the window's shape).
    [int]$Width = 1600,
    # The frames' width, and so the MP4's (sharper than the GIF).
    [int]$FrameWidth = 2560,
    # Files of 1 MB at the sandbox's root, so the copy runs long enough to see.
    [int]$Bulk = 1500,
    # Stops recording after this long, whatever happens.
    [int]$MaxSeconds = 240,
    [string]$Title = 'PwrZTree demo',
    # Also a full-colour MP4 here (H.264, for sharing; the GIF has 128 colours).
    [string]$Mp4,
    # Keeps the generated scripts and frames (and the stage) to look into a failed run.
    [switch]$KeepWork,
    # Records PwrZTree on Linux instead: the window runs it in WSL (Ubuntu, as root, so
    # no user name shows), playing -PlayFile (default: tools\demo-linux.play).
    [switch]$Linux
)

if ($Linux -and -not $PSBoundParameters.ContainsKey('PlayFile')) { $PlayFile = Join-Path $PSScriptRoot 'demo-linux.play' }
if (-not (Get-Command ffmpeg -CommandType Application -ErrorAction SilentlyContinue)) { throw 'ffmpeg is not on PATH (winget install Gyan.FFmpeg).' }
if (-not (Test-Path (Join-Path $Bin 'PwrZTree.dll'))) { throw "No build in '$Bin': dotnet build PwrZTree.slnx --artifacts-path `$env:TEMP\pwrztree-artifacts" }

Add-Type -AssemblyName System.Drawing
$native = @(
    '[DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);'
    '[DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);'
    '[DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);'
    '[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int command);'
    '[DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);'
    '[DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);'
    'public struct RECT { public int Left, Top, Right, Bottom; }'
) -join "`n"
Add-Type -Namespace PwrZTreeDemo -Name Win -MemberDefinition $native

$work = Join-Path ([IO.Path]::GetTempPath()) "pwrztree-demo-$(Get-Random)"
$frames = New-Item -ItemType Directory (Join-Path $work 'frames')
# What the film shows must be nobody's: the sandbox and the demo's home are
# under C:\Users\Public (no user name in a path), the environment (Env: is
# browsed) is made up, and the registry is a key of its own, mounted as Reg:.
$stage = Join-Path $env:PUBLIC 'PwrZTreeDemo'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
$sandbox = Join-Path $stage 'sandbox'
$demoHome = New-Item -ItemType Directory (Join-Path $stage 'home')
$demoKey = 'HKCU:\Software\PwrZTreeDemo'
# -Linux: the same build (one portable assembly) runs in WSL, from the stage.
$linuxStage = '/mnt/' + $stage.Substring(0, 1).ToLowerInvariant() + ($stage.Substring(2) -replace '\\', '/')
Copy-Item $Bin (Join-Path $stage 'module') -Recurse
Copy-Item (Join-Path $PSScriptRoot 'Show-LiveTree.ps1') $stage
Copy-Item $PlayFile (Join-Path $stage 'demo.play')
@"
# PwrZTree on Linux (WSL), started from the demo's console. Under wsl -e there
# is no /run/user/<uid>, where .NET's named mutexes live: a folder of its own.
`$env:XDG_RUNTIME_DIR = (New-Item -ItemType Directory "/tmp/pwrztree-demo-run-`$PID" -Force).FullName
`$global:PwrZTreeHistoryPath = "/tmp/pwrztree-demo-`$PID.HST"
& '$linuxStage/Show-LiveTree.ps1' -Bin '$linuxStage/module' -Sandbox "/tmp/pwrztree-demo-`$PID" -NoConsoleProfile -NoRepositories -PlayFile '$linuxStage/demo.play'
"@ | Set-Content (Join-Path $stage 'linux.ps1')
$signals = New-Item -ItemType Directory (Join-Path $work 'signals')   # the play's 'signal' steps (resize the window)
$launch = Join-Path $work 'launch.ps1'
$inner = Join-Path $work 'inner.ps1'
$pwsh = (Get-Process -Id $PID).Path
$git = (Get-Command git -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
$vim = Get-ChildItem "$env:ProgramFiles\Vim" -Recurse -Filter vim.exe -ErrorAction SilentlyContinue | Select-Object -First 1
$claude = (Get-Command claude -CommandType Application -ErrorAction SilentlyContinue | Where-Object Extension -eq '.cmd' | Select-Object -First 1).Source
$claudeExe = if ($claude) { Join-Path (Split-Path $claude) 'node_modules\@anthropic-ai\claude-code\bin\claude.exe' }
$demoBin = New-Item -ItemType Directory (Join-Path $demoHome 'bin')
$path = @($demoBin.FullName, (Split-Path $pwsh), "$env:SystemRoot\System32", $env:SystemRoot, "$env:SystemRoot\System32\WindowsPowerShell\v1.0") + @(if ($git) { Split-Path $git }) + @(if ($vim) { $vim.DirectoryName })
if ($claudeExe -and (Test-Path $claudeExe)) {
    # Claude Code signed in as whoever records: only its own process gets their
    # profile folders back (its sign-in and settings are there); the demo's
    # environment is put back when it exits, before Env: is shown.
    @"
`$names = 'USERPROFILE', 'HOME', 'APPDATA', 'LOCALAPPDATA'
`$saved = @{}; foreach (`$name in `$names) { `$saved[`$name] = [Environment]::GetEnvironmentVariable(`$name) }
`$env:USERPROFILE = `$env:HOME = '$env:USERPROFILE'; `$env:APPDATA = '$env:APPDATA'; `$env:LOCALAPPDATA = '$env:LOCALAPPDATA'
try { & '$claudeExe' @args }
finally { foreach (`$name in `$names) { [Environment]::SetEnvironmentVariable(`$name, `$saved[`$name]) } }
"@ | Set-Content (Join-Path $demoBin 'claude.ps1')
}
else { Write-Warning 'Claude Code is not installed: the demo''s claude step will stop the play.' }
@"
# The demo's environment: only what pwsh needs, plus a few to look at.
`$keep = 'ComSpec', 'PATHEXT', 'OS', 'PROCESSOR_ARCHITECTURE', 'NUMBER_OF_PROCESSORS', 'SystemDrive', 'SystemRoot', 'windir', 'ProgramFiles', 'ProgramFiles(x86)', 'ProgramData', 'CommonProgramFiles', 'PUBLIC', 'ALLUSERSPROFILE'
Get-ChildItem Env: | Where-Object Name -notin `$keep | ForEach-Object { Remove-Item -LiteralPath "Env:\`$(`$_.Name)" }
`$env:PATH = '$($path -join ';')'
`$env:USERPROFILE = `$env:HOME = '$demoHome'
`$env:APPDATA = '$demoHome\AppData\Roaming'; `$env:LOCALAPPDATA = '$demoHome\AppData\Local'
`$env:TEMP = `$env:TMP = '$demoHome\Temp'
`$env:USERNAME = 'demo'; `$env:COMPUTERNAME = 'DEMO'
`$env:EDITOR = 'notepad'; `$env:GREETING = 'Hello from Env:'
New-Item -ItemType Directory `$env:APPDATA, `$env:LOCALAPPDATA, `$env:TEMP -Force | Out-Null
& '$pwsh' -NoProfile -File '$inner'
"@ | Set-Content $launch
@"
`$global:PwrZTreeHistoryPath = '$(Join-Path $demoHome 'ZTW.HST')'
# pwsh adds the personal module folder (Documents, under the user's name) to
# PSModulePath whenever a runspace opens, and PwrZTree opens them as it goes
# (consoles, thread jobs). Env: is in the film: a timer keeps taking it out.
Add-Type -TypeDefinition @'
public static class DemoModulePath
{
    private static System.Threading.Timer s_timer;
    public static void KeepOut(string prefix, string allowed)
    {
        s_timer = new System.Threading.Timer(_ =>
        {
            var parts = (System.Environment.GetEnvironmentVariable("PSModulePath") ?? "").Split(';');
            var kept = System.Array.FindAll(parts, p => !p.StartsWith(prefix, System.StringComparison.OrdinalIgnoreCase) || p.StartsWith(allowed, System.StringComparison.OrdinalIgnoreCase));
            if (kept.Length != parts.Length) { System.Environment.SetEnvironmentVariable("PSModulePath", string.Join(";", kept)); }
        }, null, 0, 50);
    }
}
'@
[DemoModulePath]::KeepOut('C:\Users\', '$env:PUBLIC')
# A registry of its own: keys and values to browse, mounted as Reg:.
New-Item -Path '$demoKey\Editor\Settings', '$demoKey\Plugins\Git', '$demoKey\Plugins\Images', '$demoKey\Theme' -Force | Out-Null
Set-ItemProperty '$demoKey\Editor\Settings' -Name TabWidth -Value 4 -Type DWord
Set-ItemProperty '$demoKey\Editor\Settings' -Name Font -Value 'Cascadia Mono'
Set-ItemProperty '$demoKey\Editor\Settings' -Name WordWrap -Value 1 -Type DWord
Set-ItemProperty '$demoKey\Plugins\Git' -Name Enabled -Value 1 -Type DWord
Set-ItemProperty '$demoKey\Theme' -Name Name -Value 'XTreeGold'
New-PSDrive -Name Reg -PSProvider Registry -Root '$demoKey' -Scope Global | Out-Null
try { & '$(Join-Path $PSScriptRoot 'Show-LiveTree.ps1')' -Bin '$Bin' -Sandbox '$sandbox' -NoConsoleProfile -NoRepositories -Bulk $Bulk -PlayFile '$((Resolve-Path $PlayFile).Path)' -PlaySignals '$signals' }
finally { Remove-PSDrive Reg -ErrorAction SilentlyContinue; Remove-Item '$demoKey' -Recurse -Force }
"@ | Set-Content $inner

# Physical pixels: without per-monitor DPI awareness, window rectangles and
# PrintWindow are scaled down on a high-DPI screen, and the frames come out soft.
[PwrZTreeDemo.Win]::SetThreadDpiAwarenessContext([IntPtr]::new(-4)) | Out-Null   # DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2
$program = if ($Linux) { @('wsl', '-d', 'Ubuntu', '-u', 'root', '-e', 'pwsh', '-NoProfile', '-File', "$linuxStage/linux.ps1") } else { @('pwsh', '-NoProfile', '-File', $launch) }
Start-Process wt.exe -ArgumentList (@('-w', 'new', '--fullscreen', 'new-tab', '--title', "`"$Title`"", '--suppressApplicationTitle') + $program)
$h = [IntPtr]::Zero
for ($i = 0; $i -lt 160 -and $h -eq [IntPtr]::Zero; $i++) {
    Start-Sleep -Milliseconds 250
    $window = Get-Process WindowsTerminal -ErrorAction SilentlyContinue | Where-Object MainWindowTitle -eq $Title | Select-Object -First 1
    if ($window) { $h = $window.MainWindowHandle }
}
if ($h -eq [IntPtr]::Zero) { throw "No Windows Terminal window titled '$Title' appeared." }

# Capture until the window closes (the demo quits) or time runs out.
$clock = [Diagnostics.Stopwatch]::StartNew()
$interval = 1000 / $Fps
$index = 0
$times = [Collections.Generic.List[double]]::new()
# Every frame is the maximised window's size: a smaller window (the play's
# 'signal resize 0.6') is drawn in its corner, on a dark desktop.
$first = New-Object PwrZTreeDemo.Win+RECT
[PwrZTreeDemo.Win]::GetWindowRect($h, [ref]$first) | Out-Null
$canvasWidth = $first.Right - $first.Left; $canvasHeight = $first.Bottom - $first.Top
$desktop = [Drawing.Color]::FromArgb(0x1E, 0x1E, 0x1E)
$resize = Join-Path $signals 'resize'
$zoomSignal = Join-Path $signals 'zoom'
$zooms = [Collections.Generic.List[object]]::new()   # when the play said what to magnify (rectangles in cells, or off)
while ([PwrZTreeDemo.Win]::IsWindow($h) -and $clock.Elapsed.TotalSeconds -lt $MaxSeconds) {
    if (Test-Path $zoomSignal) {
        $zooms.Add([pscustomobject]@{ Time = $clock.Elapsed.TotalSeconds; Text = (Get-Content $zoomSignal -Raw).Trim() })
        Remove-Item -LiteralPath $zoomSignal
    }
    if (Test-Path $resize) {
        $fraction = [double]::Parse((Get-Content $resize -Raw), [Globalization.CultureInfo]::InvariantCulture)
        Remove-Item -LiteralPath $resize
        if ($fraction -ge 1) { [PwrZTreeDemo.Win]::SetWindowPos($h, [IntPtr]::Zero, $first.Left, $first.Top, $canvasWidth, $canvasHeight, 0x0004) | Out-Null }   # the whole screen again
        else {
            [PwrZTreeDemo.Win]::ShowWindow($h, 9) | Out-Null                       # SW_RESTORE
            [PwrZTreeDemo.Win]::SetWindowPos($h, [IntPtr]::Zero, $first.Left, $first.Top, [int]($canvasWidth * $fraction), [int]($canvasHeight * $fraction), 0x0004) | Out-Null   # SWP_NOZORDER
        }
    }
    $r = New-Object PwrZTreeDemo.Win+RECT
    [PwrZTreeDemo.Win]::GetWindowRect($h, [ref]$r) | Out-Null
    $w = $r.Right - $r.Left; $hgt = $r.Bottom - $r.Top
    if ($w -gt 0 -and $hgt -gt 0) {
        $full = [Drawing.Bitmap]::new($canvasWidth, $canvasHeight)
        $g = [Drawing.Graphics]::FromImage($full)
        $g.Clear($desktop)
        $window = [Drawing.Bitmap]::new($w, $hgt)
        $wg = [Drawing.Graphics]::FromImage($window)
        $hdc = $wg.GetHdc()
        $printed = [PwrZTreeDemo.Win]::PrintWindow($h, $hdc, 2)   # PW_RENDERFULLCONTENT
        $wg.ReleaseHdc($hdc); $wg.Dispose()
        $g.DrawImageUnscaled($window, 0, 0); $g.Dispose(); $window.Dispose()
        if ($printed) {
            $height = [int]($canvasHeight * $FrameWidth / $canvasWidth) -band -2   # even, for the MP4
            $small = [Drawing.Bitmap]::new($FrameWidth, $height)
            $s = [Drawing.Graphics]::FromImage($small)
            $s.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $s.DrawImage($full, 0, 0, $FrameWidth, $height); $s.Dispose()
            $small.Save((Join-Path $frames ('{0:d5}.png' -f $index)), [Drawing.Imaging.ImageFormat]::Png); $small.Dispose()
            $times.Add($clock.Elapsed.TotalSeconds)
            $index++
        }
        $full.Dispose()
    }
    $next = $index * $interval - $clock.Elapsed.TotalMilliseconds
    if ($next -gt 0) { Start-Sleep -Milliseconds $next }
}
Write-Verbose "Captured $index frames in $([int]$clock.Elapsed.TotalSeconds) s."

# Magnify what the play pointed at ('zoom'): each frame while a zoom holds is
# the area (widened to the screen's shape, at most $MaxZoom times), easing in
# and out over $ZoomEase seconds. The frames are the screen's real pixels, so
# the area is redrawn from them, not from a scaled-down copy.
$MaxZoom = 2.5
$ZoomEase = 0.6
$frameFiles = Get-ChildItem $frames -Filter *.png | Sort-Object Name
function Get-ZoomTarget([string] $text, [int] $frameWidth, [int] $frameHeight) {
    $row, $column, $rows, $columns, $screenRows, $screenColumns = $text -split ' ' | ForEach-Object { [double]$_ }
    $cellWidth = $frameWidth / $screenColumns; $cellHeight = $frameHeight / $screenRows
    # The area and a cell around it.
    $x = ($column - 1) * $cellWidth; $y = ($row - 1) * $cellHeight
    $w = ($columns + 2) * $cellWidth; $hh = ($rows + 2) * $cellHeight
    $aspect = $frameWidth / $frameHeight
    if ($w / $hh -lt $aspect) { $grow = $hh * $aspect; $x -= ($grow - $w) / 2; $w = $grow } else { $grow = $w / $aspect; $y -= ($grow - $hh) / 2; $hh = $grow }
    if ($w -lt $frameWidth / $MaxZoom) { $grow = $frameWidth / $MaxZoom; $x -= ($grow - $w) / 2; $y -= ($grow / $aspect - $hh) / 2; $w = $grow; $hh = $grow / $aspect }
    $w = [Math]::Min($w, $frameWidth); $hh = [Math]::Min($hh, $frameHeight)
    $x = [Math]::Clamp($x, 0, $frameWidth - $w); $y = [Math]::Clamp($y, 0, $frameHeight - $hh)
    [Drawing.RectangleF]::new($x, $y, $w, $hh)
}
for ($i = 0; $i -lt $frameFiles.Count -and $zooms.Count -gt 0; $i++) {
    $t = $times[$i]
    $at = -1
    for ($z = 0; $z -lt $zooms.Count; $z++) { if ($zooms[$z].Time -le $t) { $at = $z } }
    if ($at -lt 0 -or $zooms[$at].Text -eq 'off') { continue }
    $start = $zooms[$at].Time
    $end = if ($at + 1 -lt $zooms.Count) { $zooms[$at + 1].Time } else { [double]::MaxValue }
    $p = [Math]::Min(1, [Math]::Min(($t - $start) / $ZoomEase, ($end - $t) / $ZoomEase))
    $f = $p * $p * (3 - 2 * $p)   # smoothstep: eases in and out
    if ($f -le 0) { continue }
    $source = [Drawing.Image]::FromStream([IO.MemoryStream]::new([IO.File]::ReadAllBytes($frameFiles[$i].FullName)))
    $target = Get-ZoomTarget $zooms[$at].Text $source.Width $source.Height
    $area = [Drawing.RectangleF]::new($target.X * $f, $target.Y * $f, $source.Width + ($target.Width - $source.Width) * $f, $source.Height + ($target.Height - $source.Height) * $f)
    $zoomed = [Drawing.Bitmap]::new($source.Width, $source.Height)
    $g = [Drawing.Graphics]::FromImage($zoomed)
    $g.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.DrawImage($source, [Drawing.RectangleF]::new(0, 0, $source.Width, $source.Height), $area, [Drawing.GraphicsUnit]::Pixel)
    $g.Dispose(); $source.Dispose()
    $zoomed.Save($frameFiles[$i].FullName, [Drawing.Imaging.ImageFormat]::Png); $zoomed.Dispose()
}
Write-Verbose "Zoomed on $(@($zooms | Where-Object Text -ne 'off').Count) areas."

# Leave out the frames before PwrZTree draws (no XTreeGold blue in the middle
# of the window yet) and the plain console after it quits (frames equal to
# the last one).
$files = Get-ChildItem $frames -Filter *.png | Sort-Object Name
function Test-Blue([string] $path) {
    $bitmap = [Drawing.Bitmap]::new($path)
    try { $pixel = $bitmap.GetPixel([int]($bitmap.Width / 3), [int]($bitmap.Height / 2)); $pixel.R -lt 30 -and $pixel.G -lt 30 -and $pixel.B -gt 140 }
    finally { $bitmap.Dispose() }
}
$first = 0
while ($first -lt $files.Count - 1 -and -not (Test-Blue $files[$first].FullName)) { $first++ }
$lastHash = (Get-FileHash $files[-1].FullName).Hash
$last = $files.Count - 1
while ($last -gt $first -and (Get-FileHash $files[$last].FullName).Hash -eq $lastHash) { $last-- }

# Each frame lasts until the next one was taken: the concat demuxer's list.
$list = Join-Path $work 'frames.txt'
$lines = for ($i = $first; $i -le $last; $i++) {
    "file '$($files[$i].FullName -replace "'", "'\''")'"
    $duration = if ($i -lt $last) { $times[$i + 1] - $times[$i] } else { 2 }
    'duration {0}' -f $duration.ToString([Globalization.CultureInfo]::InvariantCulture)
}
($lines + "file '$($files[$last].FullName -replace "'", "'\''")'") | Set-Content $list -Encoding utf8NoBOM

# A full-colour MP4 from the same frames (for sharing), then the GIF.
if ($Mp4) {
    ffmpeg -hide_banner -loglevel error -y -f concat -safe 0 -i $list -vf "fps=30,format=yuv420p" -c:v libx264 -preset slow -crf 18 -tune animation -movflags +faststart $Mp4
    if ($LASTEXITCODE -ne 0) { throw "ffmpeg failed making the MP4 ($LASTEXITCODE); the frames are in $frames" }
}
$filter = "fps=$Fps,scale=${Width}:-1:flags=lanczos,split[a][b];[a]palettegen=max_colors=128:stats_mode=diff[p];[b][p]paletteuse=dither=none:diff_mode=rectangle"
ffmpeg -hide_banner -loglevel error -y -f concat -safe 0 -i $list -vf $filter -loop 0 $Out
if ($LASTEXITCODE -ne 0) { throw "ffmpeg failed ($LASTEXITCODE); the frames are in $frames" }
$size = (Get-Item $Out).Length
Write-Verbose "Wrote '$Out': $($last - $first + 1) frames, $([math]::Round($size / 1MB, 1)) MB."
if ($KeepWork) { Write-Verbose "Kept '$work' and '$stage'." } else { Remove-Item $work, $stage -Recurse -Force -ErrorAction SilentlyContinue }
if (Test-Path $demoKey) { Remove-Item $demoKey -Recurse -Force }
Get-Item $Out
