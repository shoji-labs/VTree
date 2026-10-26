<#
.SYNOPSIS
    Probe: can this process move onto a pseudo console of its own, so every
    program it starts (however it starts them) lands there, while what it
    draws still reaches the real terminal through a relay process?

.DESCRIPTION
    1. A relay pwsh is started on the real console; it copies a named pipe
       to its own stdout (the real terminal).
    2. A pseudo console is made (PwrZTree.Pty) running a placeholder program.
    3. This process leaves the real console (FreeConsole) and attaches to
       the pseudo console (AttachConsole on the placeholder's id).
    4. Children are started the ways scripts do it: Process.Start with
       inherited handles (as PwrClaude's Invoke-Claude does), & native, and
       Start-Process -NoNewWindow. Their output must come out of the pseudo
       console (logged to -Log), not on the real terminal.
    5. A line is drawn through the relay: it must appear on the real terminal.

    Windows only. Run it in a terminal (wmux or Windows Terminal), not a
    hosted runspace.
#>
[CmdletBinding()]
param(
    [string]$Bin = (Join-Path $PSScriptRoot '..\src\PwrZTree.Pty\bin\Debug\net10.0'),
    [Parameter(Mandatory)][string]$Log
)

$trace = [IO.Path]::ChangeExtension($Log, '.trace.txt')
function Trace([string]$text) { Add-Content -LiteralPath $trace -Value ("{0:HH:mm:ss.fff} {1}" -f (Get-Date), $text) }
Set-Content -LiteralPath $trace -Value 'start'
trap { Trace "ERROR: $_ at $($_.InvocationInfo.ScriptLineNumber)"; break }

$shadow = Join-Path ([IO.Path]::GetTempPath()) ('PwrZTree.Probe-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $shadow | Out-Null
Copy-Item (Join-Path $Bin '*') $shadow -Recurse
Add-Type -Path (Join-Path $shadow 'PwrZTree.Pty.dll')
Add-Type -Namespace Probe -Name Con -MemberDefinition @'
[DllImport("kernel32.dll", SetLastError = true)] public static extern bool FreeConsole();
[DllImport("kernel32.dll", SetLastError = true)] public static extern bool AttachConsole(uint pid);
[DllImport("kernel32.dll", SetLastError = true)] public static extern bool SetStdHandle(int which, IntPtr handle);
[DllImport("kernel32.dll", SetLastError = true)] public static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);
public static Microsoft.Win32.SafeHandles.SafeFileHandle OpenConIn() { return new Microsoft.Win32.SafeHandles.SafeFileHandle(CreateFileW("CONIN$", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero), true); }
public static Microsoft.Win32.SafeHandles.SafeFileHandle OpenConOut() { return new Microsoft.Win32.SafeHandles.SafeFileHandle(CreateFileW("CONOUT$", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero), true); }
[DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
'@

# 1. The relay, on the real console.
$pipeName = 'pwrztree-probe-' + [guid]::NewGuid().ToString('N')
$relay = @"
`$p = [IO.Pipes.NamedPipeClientStream]::new('.', '$pipeName', [IO.Pipes.PipeDirection]::In)
`$p.Connect(10000)
`$out = [Console]::OpenStandardOutput()
`$p.CopyTo(`$out)
"@
$server = [IO.Pipes.NamedPipeServerStream]::new($pipeName, [IO.Pipes.PipeDirection]::Out)
$relayProcess = Start-Process pwsh -ArgumentList '-NoProfile', '-Command', $relay -NoNewWindow -PassThru
Trace "relay started: $($relayProcess.Id)"
$server.WaitForConnection()
Trace 'relay connected'
function Draw([string]$text) { Trace "draw: $($text.Trim())"; $b = [Text.Encoding]::UTF8.GetBytes($text); $server.Write($b, 0, $b.Length); $server.Flush() }
Draw "relay: drawing on the real terminal`r`n"

# 2. A pseudo console with a placeholder program.
$info = [PwrZTree.Pty.PtyStartInfo]::new('cmd.exe', [string[]]@('/k')) # waits for input forever
$info.Columns = 80; $info.Rows = 25
$pty = [PwrZTree.Pty.PseudoConsole]::Start($info)
# .NET reads it (a script block on a pool thread has no runspace to run in).
$sink = [IO.MemoryStream]::new()
$reader = $pty.Output.CopyToAsync($sink)
Start-Sleep -Milliseconds 500

# 3. Leave the real console, attach to the pseudo one.
$freed = [Probe.Con]::FreeConsole()
$attached = [Probe.Con]::AttachConsole([uint32]$pty.ProcessId)
$why = [Runtime.InteropServices.Marshal]::GetLastWin32Error()
# The standard handles still name the old console: point them at this one,
# so children (which inherit them) write into it.
$readWrite = [uint32]'0xC0000000'; $share = [uint32]3; $openExisting = [uint32]3
$conout = [Probe.Con]::CreateFileW('CONOUT$', $readWrite, $share, [IntPtr]::Zero, $openExisting, 0, [IntPtr]::Zero)
$conin = [Probe.Con]::CreateFileW('CONIN$', $readWrite, $share, [IntPtr]::Zero, $openExisting, 0, [IntPtr]::Zero)
$inherit = [uint32]1 # HANDLE_FLAG_INHERIT: children get them
$inheritable = [Probe.Con]::SetHandleInformation($conout, $inherit, $inherit) -and [Probe.Con]::SetHandleInformation($conin, $inherit, $inherit)
Trace "inheritable: $inheritable"
$stdIn = -10; $stdOut = -11; $stdErr = -12
$set = [Probe.Con]::SetStdHandle($stdOut, $conout) -and [Probe.Con]::SetStdHandle($stdErr, $conout) -and [Probe.Con]::SetStdHandle($stdIn, $conin)
Draw "relay: FreeConsole=$freed AttachConsole=$attached (error $why) std handles=$set`r`n"

# 4. Children, started the ways scripts start them.
$psi = [Diagnostics.ProcessStartInfo]::new('cmd.exe')
foreach ($a in '/c', 'echo CHILD-PROCESS-START') { $psi.ArgumentList.Add($a) }
$psi.UseShellExecute = $false
$p = [Diagnostics.Process]::Start($psi); $p.WaitForExit()
Trace 'Process.Start child done'
# pwsh's console host caches the console's handles (ConsoleControl's
# _keyboardInputHandle and _outputHandle, Lazy<SafeFileHandle>): fresh,
# unopened ones make it open the console it is on now.
function Reset-HostHandles {
    $control = [AppDomain]::CurrentDomain.GetAssemblies().Where({ $_.GetName().Name -eq 'Microsoft.PowerShell.ConsoleHost' })[0].GetType('Microsoft.PowerShell.ConsoleControl')
    $flags = [Reflection.BindingFlags]'Static,NonPublic'
    $kind = [Lazy[Microsoft.Win32.SafeHandles.SafeFileHandle]]
    $factories = @{
        _keyboardInputHandle = [Probe.Con].GetMethod('OpenConIn')
        _outputHandle        = [Probe.Con].GetMethod('OpenConOut')
    }
    # The fields are static readonly (cannot be set once the type is
    # initialized), but the Lazy they hold is an ordinary object: a created
    # one gets the new console's handle as its value; one not created yet
    # will open the console it is on when first used.
    $value = $kind.GetField('_value', [Reflection.BindingFlags]'Instance,NonPublic')
    foreach ($name in $factories.Keys) {
        $lazy = $control.GetField($name, $flags).GetValue($null)
        if ($lazy.IsValueCreated) {
            $value.SetValue($lazy, $factories[$name].Invoke($null, @()))
        }

        Trace "reset $name (created: $($lazy.IsValueCreated))"
    }
}
Reset-HostHandles
cmd.exe /c echo CHILD-AMPERSAND
Trace '& native from the host done'
# A console program asks the console for its size:
$size = [Diagnostics.ProcessStartInfo]::new('pwsh.exe')
foreach ($a in '-NoProfile', '-Command', 'Write-Host ("CHILD-SIZE {0}x{1} AMPERSAND-SKIPPED" -f $Host.UI.RawUI.WindowSize.Width, $Host.UI.RawUI.WindowSize.Height)') { $size.ArgumentList.Add($a) }
$size.UseShellExecute = $false
$q = [Diagnostics.Process]::Start($size); $q.WaitForExit()
Trace 'size child done'
Start-Process cmd.exe -ArgumentList '/c', 'echo CHILD-START-PROCESS' -NoNewWindow -Wait
Trace 'Start-Process child done'
Start-Sleep -Milliseconds 800

# 5. Through the relay again.
Draw "relay: children done; the pseudo console caught them (see the log)`r`n"

$all = [Text.Encoding]::UTF8.GetString($sink.ToArray())
Trace "captured: $($all.Length) chars; relay alive: $(-not $relayProcess.HasExited)"
Set-Content -LiteralPath $Log -Value ($all -replace "`e", '^[')
Draw ("relay: captured {0} chars; START={1} AMP={2} SP={3}`r`n" -f $all.Length, $all.Contains('CHILD-PROCESS-START'), $all.Contains('CHILD-SIZE'), $all.Contains('CHILD-START-PROCESS'))
# 6. Back on the real console (leaving PwrZTree): attach to the relay's,
# standard handles again, then the host must work as before.
[Probe.Con]::FreeConsole() | Out-Null
$back = [Probe.Con]::AttachConsole([uint32]$relayProcess.Id)
$conout = [Probe.Con]::CreateFileW('CONOUT$', $readWrite, $share, [IntPtr]::Zero, $openExisting, 0, [IntPtr]::Zero)
$conin = [Probe.Con]::CreateFileW('CONIN$', $readWrite, $share, [IntPtr]::Zero, $openExisting, 0, [IntPtr]::Zero)
[Probe.Con]::SetHandleInformation($conout, $inherit, $inherit) | Out-Null
[Probe.Con]::SetHandleInformation($conin, $inherit, $inherit) | Out-Null
$restored = [Probe.Con]::SetStdHandle($stdOut, $conout) -and [Probe.Con]::SetStdHandle($stdErr, $conout) -and [Probe.Con]::SetStdHandle($stdIn, $conin)
Trace "back: attached=$back std=$restored"
Reset-HostHandles
$server.Dispose()
$pty.Kill()
Start-Sleep -Milliseconds 300
Write-Host 'BACK: Write-Host from the host'
Trace 'host Write-Host done'
cmd.exe /c echo BACK: native from the host
Trace "host native done ($LASTEXITCODE)"
[Console]::Out.WriteLine('BACK: [Console]::Out')
Trace 'Console.Out done'
Start-Sleep -Seconds 30
