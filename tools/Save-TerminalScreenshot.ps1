<#
.SYNOPSIS
    Screenshots a command running in a real Windows Terminal window (for PR images).

.DESCRIPTION
    Opens a new Windows Terminal window running -Command, waits, captures the
    window with PrintWindow (the screen itself reads black from a
    non-interactive session), presses q and closes the window. Windows only.
    What it captures is what the user sees: true colours and the profile's
    font, unlike a conhost capture through wmux (16 colours).

.EXAMPLE
    .\tools\Save-TerminalScreenshot.ps1 -Out docs\design\x.png -Command pwsh, -File, launch.ps1
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Out,
    [Parameter(Mandatory)][string[]]$Command,
    [string]$Title = 'PwrZTreeShot',
    [int]$Wait = 15,
    # The window's size in cells.
    [int]$Columns = 112,
    [int]$Rows = 26,
    # Keys to send (SendKeys syntax); several strings are sent one at a time, -AfterKeys apart.
    [string[]]$Keys = @(),
    # Seconds to wait after sending -Keys (a program the keys start may need longer).
    [int]$AfterKeys = 2,
    # Resize the window to this many pixels (width, height) before capturing, to check that the program follows.
    [int[]]$Resize = @(),
    # Seconds to wait after -Resize.
    [int]$AfterResize = 3
)

Add-Type -AssemblyName System.Drawing, System.Windows.Forms
$native = @(
    '[DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);'
    '[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);'
    '[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);'
    '[DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);'
    '[DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);'
    'public struct RECT { public int Left, Top, Right, Bottom; }'
) -join "`n"
Add-Type -Namespace PwrZTreeShot -Name Win -MemberDefinition $native

$wtArgs = @('-w', 'new', '--size', "$Columns,$Rows", 'new-tab', '--title', $Title, '--suppressApplicationTitle') + $Command
Write-Verbose "wt $wtArgs"
Start-Process wt.exe -ArgumentList $wtArgs

# The window can take over 10 s to appear; find it by title through its process.
$h = [IntPtr]::Zero
for ($i = 0; $i -lt 160 -and $h -eq [IntPtr]::Zero; $i++) {
    Start-Sleep -Milliseconds 250
    $window = Get-Process WindowsTerminal -ErrorAction SilentlyContinue | Where-Object MainWindowTitle -eq $Title | Select-Object -First 1
    if ($window) { $h = $window.MainWindowHandle }
}
if ($h -eq [IntPtr]::Zero) { throw "No Windows Terminal window titled '$Title' appeared." }

Write-Verbose "Waiting $Wait s for the command to draw."
Start-Sleep $Wait
# Keys go to the foreground window, whichever it is: only when asked for. Without
# -Keys, the command must end by itself (a wrapper that stops it after a while).
if ($Keys.Count -gt 0) {
    [PwrZTreeShot.Win]::SetForegroundWindow($h) | Out-Null
    foreach ($k in $Keys) { [System.Windows.Forms.SendKeys]::SendWait($k); Start-Sleep $AfterKeys }
}
if ($Resize.Count -eq 2) {
    Write-Verbose "Resizing the window to $($Resize[0])x$($Resize[1]) px."
    [PwrZTreeShot.Win]::SetWindowPos($h, [IntPtr]::Zero, 0, 0, $Resize[0], $Resize[1], 0x0006) | Out-Null   # SWP_NOMOVE | SWP_NOZORDER
    Start-Sleep $AfterResize
}

$r = New-Object PwrZTreeShot.Win+RECT
[PwrZTreeShot.Win]::GetWindowRect($h, [ref]$r) | Out-Null
$bmp = [Drawing.Bitmap]::new($r.Right - $r.Left, $r.Bottom - $r.Top)
$g = [Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
[PwrZTreeShot.Win]::PrintWindow($h, $hdc, 2) | Out-Null   # PW_RENDERFULLCONTENT
$g.ReleaseHdc($hdc)
$bmp.Save($Out, [Drawing.Imaging.ImageFormat]::Png)

if ($Keys.Count -gt 0) {
    [System.Windows.Forms.SendKeys]::SendWait('q')
    Start-Sleep 3
}
[PwrZTreeShot.Win]::PostMessage($h, 0x10, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null   # WM_CLOSE if still open
Write-Verbose "Saved '$Out' ($($bmp.Width)x$($bmp.Height))."
