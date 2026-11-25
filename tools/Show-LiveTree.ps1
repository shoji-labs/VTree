<#
.SYNOPSIS
    Runs PwrZTree's session mode on a throwaway sandbox (never your data).

.DESCRIPTION
    Builds a sandbox under %TEMP%, mounts it as the drive Demo:, goes to the
    selected folder and runs the module's session mode there, exactly as the
    hotkey (Alt+z) does in your own pwsh: this pwsh's pipeline thread is the
    UI thread, the tree reads through PowerShell providers, and $PWD follows
    the UI.

    Keys:
      arrows, Home/End, PgUp/PgDn, + * -   move, log, log branch, release
      double-click / click on + or ·       expand or collapse
      right click / Shift+F10              context menu
      L         log another drive (Get-PSDrive)
      Enter     the expanded file window (the folder's items); Enter or Esc: back
      Alt+F     file display format: name, name+size, details, long name
      t / u     tag / untag: in the file window the current file (then down),
                in the tree every file of the folder (then the next folder)
      Space     flip the tag the same way
      i         file window: flip the current file's tag
      Ctrl+T / Ctrl+U   file window: tag / untag every file listed
      e         file window: edit the file with `ef` (your Edit-File); the
                program it starts runs in a terminal pane (F12 is its prefix)
      v         file window: view the file (any size; Esc or q closes): a/w/h/d
                modes, f/b/ / \ search, + - next, g or digits go to a line
      x / X     eXecute: the drive's console (your profile, PSReadLine,
                history); X opens another one on the same drive
      q / Esc   leave (the sandbox is deleted)

    Folders are decorated by your own prompt (oh-my-posh, Starship,
    posh-git...): the sandbox's git repositories src\alpha and src\beta show
    the difference next to their names. So run it with your profile.

    Build first (dotnet build), then run it in a child pwsh so the libraries
    are not left loaded:
      pwsh -File tools\Show-LiveTree.ps1
#>
[CmdletBinding()]
param(
    [string]$Bin = (Join-Path $PSScriptRoot '..\src\PwrZTree\bin\Debug\net10.0'),
    [string]$Sandbox = (Join-Path ([IO.Path]::GetTempPath()) 'PwrZTree.LiveDemo'),
    # Start with the cursor on this folder (relative to the sandbox), e.g. src\alpha.
    [string]$Select = '',
    # Start in the expanded file window (for screenshots).
    [switch]$Expand,
    # Tag these files of the selected folder at the start (wildcards, e.g. *.md).
    [string[]]$Tag = @(),
    # Open the eXecute prompt at the start (for screenshots).
    [switch]$Execute,
    # Where the taskbar sits: Top (macOS, the default), BottomCenter, BottomRight (Windows 7).
    [ValidateSet('Top', 'BottomCenter', 'BottomRight')]
    [string]$TaskBar = 'Top',
    # The eXecute console runs your profile, as a new terminal tab would; not with this switch,
    # nor when this pwsh was started with -NoProfile.
    [switch]$NoConsoleProfile,
    # With -Execute: command lines typed at the first prompt, each further one in another console (for screenshots).
    [string[]]$Run = @(),
    # View this file of the selected folder at the start (for screenshots); src\alpha has build.log, a long one.
    [string]$View,
    # With -View: search it for this text.
    [string]$Search,
    # Copy the tagged items (-Tag) here at the start, as Ctrl+C then Enter (for screenshots of progress).
    [string]$CopyTagged,
    # Put this many 1 MB files (bulkNNNN.bin) in the selected folder, so a copy takes a while.
    [int]$Bulk = 0,
    # Keys played into the session as if typed, one step a line (PwrZTree.PlayScript: keys, 'type text',
    # 'wait seconds', 'say caption'); for tools\Record-Demo.ps1.
    [string]$PlayFile,
    # With -PlayFile: the folder where its 'signal' steps write files for the recorder.
    [string]$PlaySignals,
    # No git repositories in the sandbox (they are there for prompt decorations; without
    # a profile there are none, and their .git folders only fill the tree).
    [switch]$NoRepositories,
    # The demo's look, whatever the user chose with Alt+F6 (kept in their Settings.psd1):
    # XTreeGold's, as the README recording shows it.
    [string]$Theme = 'XTreeGold',
    [ValidateSet('MacOS', 'Windows')]
    [string]$WindowStyle = 'MacOS'
)

Write-Verbose "Creating the sandbox at '$Sandbox'."
if (Test-Path $Sandbox) { Remove-Item $Sandbox -Recurse -Force }
foreach ($project in 'alpha', 'beta', 'gamma') {
    foreach ($part in 'docs', 'src', 'tests') {
        $dir = New-Item -ItemType Directory -Force (Join-Path $Sandbox "src\$project\$part")
        1..6 | ForEach-Object { Set-Content -Path (Join-Path $dir "file$_.txt") -Value ("x" * 1000) }
    }
}
New-Item -ItemType Directory (Join-Path $Sandbox 'dst') | Out-Null
# Files of every kind for the file window.
$alpha = Join-Path $Sandbox 'src\alpha'
foreach ($name in 'README.md', 'build.ps1', 'settings.json', 'notes.log', 'LICENSE', '.gitignore', 'app.config', 'a-rather-long-file-name-for-the-columns.txt') {
    Set-Content -Path (Join-Path $alpha $name) -Value ("line`n" * (Get-Random -Minimum 5 -Maximum 400))
}
# A long log for the viewer (V): 200,000 lines, a few errors among them.
$levels = 'INFO ', 'INFO ', 'INFO ', 'DEBUG', 'WARN '
$log = [System.Collections.Generic.List[string]]::new(200000)
$start = [datetime]'2026-10-24 09:00:00'
for ($i = 0; $i -lt 200000; $i++) {
    $level = if ($i % 49999 -eq 4321) { 'ERROR' } else { $levels[$i % 5] }
    $what = if ($level -eq 'ERROR') { "copy of file$($i % 997).txt failed: the network path was not found" } else { "worker $($i % 8): copied file$($i % 997).txt ($(($i * 37) % 65536) bytes)" }
    $log.Add(('{0:yyyy-MM-dd HH:mm:ss.fff} {1} {2}' -f $start.AddMilliseconds($i * 61), $level, $what))
}
[IO.File]::WriteAllLines((Join-Path $alpha 'build.log'), $log)
# Records for the viewer: JSON and XML (V shows a tree, R the raw text), CSV (a grid) and a database (a tree).
$people = foreach ($i in 1..500) { [ordered]@{ Id = $i; Name = "person $i"; City = ('Seattle', 'Madrid', 'San José', 'Lisbon')[$i % 4]; Joined = $start.AddDays(-$i).ToString('yyyy-MM-dd'); Tags = @('team', "group $($i % 7)") } }
$people | ConvertTo-Json | Set-Content (Join-Path $alpha 'people.json')
$people | ForEach-Object { [pscustomobject]@{ Id = $_.Id; Name = $_.Name; City = $_.City; Joined = $_.Joined; Score = ($_.Id * 37) % 1000 } } |
    Export-Csv -Path (Join-Path $alpha 'people.csv') -NoTypeInformation
$books = foreach ($i in 1..40) { "<book id='$i' year='$(1950 + $i)'><title>Book $i</title><author>Author $($i % 9)</author></book>" }
Set-Content (Join-Path $alpha 'books.xml') "<books>$($books -join '')</books>"
if (Get-Command New-SqliteDatabase -ErrorAction SilentlyContinue) {
    $rows = ($people | Select-Object -First 50 | ForEach-Object { "($($_.Id), '$($_.Name)', '$($_.City)')" }) -join ', '
    New-SqliteDatabase -Path (Join-Path $alpha 'people.db') -InitialSql "CREATE TABLE people (id INTEGER PRIMARY KEY, name TEXT, city TEXT); INSERT INTO people VALUES $rows;" | Out-Null
}
# An archive for V: with PwrArchive installed it opens in place, a container of the tree under src\alpha.
Compress-Archive -Path (Join-Path $Sandbox 'src\gamma\*') -DestinationPath (Join-Path $alpha 'gamma.zip')
# Pictures for the image viewer and the Info panel's thumbnail, all made up
# here (never anyone's photos): an SVG drawn by hand, and with ffmpeg a test
# pattern, a Mandelbrot set and a short video zooming into it.
$media = New-Item -ItemType Directory (Join-Path $Sandbox 'media')
Set-Content (Join-Path $media 'badge.svg') @'
<svg xmlns="http://www.w3.org/2000/svg" width="400" height="400" viewBox="0 0 400 400">
  <defs><linearGradient id="sky" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="#1e3c72"/><stop offset="1" stop-color="#2a5298"/></linearGradient></defs>
  <rect width="400" height="400" rx="48" fill="url(#sky)"/>
  <circle cx="200" cy="170" r="90" fill="#ffd166"/>
  <path d="M60 330 L160 210 L230 290 L280 240 L340 330 Z" fill="#06d6a0"/>
  <text x="200" y="378" font-family="Segoe UI, sans-serif" font-size="34" fill="#ffffff" text-anchor="middle">PwrZTree</text>
</svg>
'@
if (Get-Command ffmpeg -CommandType Application -ErrorAction SilentlyContinue) {
    Write-Verbose 'Making pictures and a video with ffmpeg.'
    ffmpeg -v error -f lavfi -i 'testsrc2=size=640x360' -frames:v 1 (Join-Path $media 'pattern.png')
    ffmpeg -v error -f lavfi -i 'mandelbrot=size=640x480' -frames:v 1 (Join-Path $media 'mandelbrot.jpg')
    ffmpeg -v error -f lavfi -i 'mandelbrot=size=480x270:rate=10' -t 8 -pix_fmt yuv420p (Join-Path $media 'zoom.mp4')
}
else {
    Write-Warning 'ffmpeg is not on PATH: the sandbox has no raster pictures or video, only an SVG.'
}

# Two repositories, so the prompt has something to show: alpha with changes, beta clean.
if ($NoRepositories) {
    Write-Verbose 'No repositories in the sandbox (-NoRepositories).'
}
elseif (Get-Command git -CommandType Application -ErrorAction SilentlyContinue) {
    foreach ($repo in @{ Path = 'src\alpha'; Branch = 'main'; Dirty = $true }, @{ Path = 'src\beta'; Branch = 'feature/live'; Dirty = $false }) {
        $dir = Join-Path $Sandbox $repo.Path
        Write-Verbose "git init '$dir' on $($repo.Branch)."
        git -C $dir init -q -b $repo.Branch
        git -C $dir add -A
        git -C $dir -c user.name=demo -c user.email=demo@example.invalid commit -q -m initial
        if ($repo.Dirty) {
            Add-Content (Join-Path $dir 'src\file1.txt') 'changed'
            Set-Content (Join-Path $dir 'notes.txt') 'new'
        }
    }
}
else {
    Write-Warning 'git is not on PATH: the sandbox has no repositories, so prompts will not differ between folders.'
}

# After the repositories: git would add them all.
if ($Bulk -gt 0) {
    $bulkDir = Join-Path $Sandbox $Select
    $bytes = [byte[]]::new(1MB)
    [Random]::Shared.NextBytes($bytes)
    1..$Bulk | ForEach-Object { [IO.File]::WriteAllBytes((Join-Path $bulkDir ('bulk{0:d4}.bin' -f $_)), $bytes) }
}

# The module from a copy of the build output, so the build stays unlocked.
$shadow = Join-Path ([IO.Path]::GetTempPath()) ("PwrZTree.LiveDemo-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $shadow | Out-Null
Copy-Item (Join-Path $Bin '*') $shadow -Recurse
Import-Module (Join-Path $shadow 'PwrZTree.dll') # the build output carries no manifest: that is the repository's root one

New-PSDrive -Name Demo -PSProvider FileSystem -Root $Sandbox -Scope Global | Out-Null
$here = Get-Location
# The variables win over the user's saved choice; theirs come back afterwards.
$userLook = @{ Theme = $global:PwrZTreeTheme; WindowStyle = $global:PwrZTreeWindowStyle }
$global:PwrZTreeTheme = $Theme
$global:PwrZTreeWindowStyle = $WindowStyle
try {
    Set-Location (Join-Path 'Demo:\' $Select)
    [string[]] $play = @() # an if that yields @() yields nothing: $null, which SessionModeOptions.Play does not take
if ($PlayFile) { $play = Get-Content -LiteralPath $PlayFile }
    $options = [PwrZTree.SessionModeOptions]@{
        TaskBar     = $TaskBar
        LoadProfile = -not $NoConsoleProfile -and -not [PwrZTree.SessionMode]::StartedWithoutProfile()
        LeaveKey    = [PwrZTree.SessionHotKey]::KeyOf([PwrZTree.SessionHotKey]::DefaultChord)
        LogBranch   = $true
        Expand      = $Expand.IsPresent
        Tag         = $Tag
        Execute     = $Execute.IsPresent
        Run         = $Run
        View        = $View
        Search      = $Search
        CopyTaggedTo = $CopyTagged
        Play        = $play
        PlaySignals = if ($PlaySignals) { $PlaySignals } else { $null }
    }
    [PwrZTree.SessionMode]::Run($ExecutionContext.SessionState, $options)
    if ([PwrZTree.SessionMode]::PlayFailure) { Write-Warning ([PwrZTree.SessionMode]::PlayFailure); Start-Sleep -Seconds 5 }
}
finally {
    $global:PwrZTreeTheme = $userLook.Theme
    $global:PwrZTreeWindowStyle = $userLook.WindowStyle
    Set-Location $here
    Remove-PSDrive Demo -ErrorAction SilentlyContinue
    Get-PSDrive -PSProvider PwrArchive -ErrorAction Ignore | Remove-PSDrive -ErrorAction SilentlyContinue # an archive V opened holds its file
    Get-Job | Remove-Job -Force -ErrorAction SilentlyContinue
    Remove-Item $Sandbox, $shadow -Recurse -Force -ErrorAction SilentlyContinue
}
