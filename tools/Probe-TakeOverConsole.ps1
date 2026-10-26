<#
.SYNOPSIS
    Probe: can this process put a pseudo console of its own in place of the
    real one, and still write to (and read from) the real terminal through
    handles it kept, with no relay process?

.DESCRIPTION
    1. The handles of the real console (CONOUT$, CONIN$) are duplicated and
       kept, not inheritable.
    2. A pseudo console is made around a placeholder; the process detaches
       (FreeConsole), attaches to it, and makes it its standard handles.
    3. Children are started; their output must land in the pseudo console.
    4. A line is written to the kept CONOUT$ handle: it must reach the real
       terminal. The kept CONIN$ handle is asked how many input events wait.
    5. Back: attach to the real console again (through the parent's pid),
       standard handles again; the host must work.

    Windows only; run it in a terminal.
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
[DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
[DllImport("kernel32.dll", SetLastError = true)] public static extern bool WriteFile(IntPtr handle, byte[] buffer, int count, out int written, IntPtr overlapped);
[DllImport("kernel32.dll", SetLastError = true)] public static extern bool GetNumberOfConsoleInputEvents(IntPtr handle, out uint count);
[DllImport("kernel32.dll", SetLastError = true)] public static extern bool GetConsoleScreenBufferInfo(IntPtr handle, byte[] info);
'@

$readWrite = [uint32]'0xC0000000'; $share = [uint32]3; $openExisting = [uint32]3; $inherit = [uint32]1
$stdIn = -10; $stdOut = -11; $stdErr = -12
function Open([string]$name) { [Probe.Con]::CreateFileW($name, $readWrite, $share, [IntPtr]::Zero, $openExisting, 0, [IntPtr]::Zero) }
function UseConsole {
    $out = Open 'CONOUT$'; $in = Open 'CONIN$'
    [Probe.Con]::SetHandleInformation($out, $inherit, $inherit) | Out-Null
    [Probe.Con]::SetHandleInformation($in, $inherit, $inherit) | Out-Null
    [Probe.Con]::SetStdHandle($stdOut, $out) -and [Probe.Con]::SetStdHandle($stdErr, $out) -and [Probe.Con]::SetStdHandle($stdIn, $in)
}
function Real([string]$text) {
    $bytes = [Text.Encoding]::UTF8.GetBytes($text)
    $ok = [Probe.Con]::WriteFile($script:realOut, $bytes, $bytes.Length, [ref]$null, [IntPtr]::Zero)
    Trace "real write '$($text.Trim())': $ok (error $([Runtime.InteropServices.Marshal]::GetLastWin32Error()))"
}

# 1. Keep the real console's handles (opened now, not inheritable: children never get them).
$script:realOut = Open 'CONOUT$'
$script:realIn = Open 'CONIN$'
Real "kept: writing to the real terminal`r`n"
$parent = (Get-CimInstance Win32_Process -Filter "ProcessId = $PID").ParentProcessId

# 2. The pseudo console, in place of the real one.
$info = [PwrZTree.Pty.PtyStartInfo]::new('cmd.exe', [string[]]@('/k'))
$info.Columns = 80; $info.Rows = 25
$pty = [PwrZTree.Pty.PseudoConsole]::Start($info)
$sink = [IO.MemoryStream]::new()
$reader = $pty.Output.CopyToAsync($sink)
Start-Sleep -Milliseconds 500
$freed = [Probe.Con]::FreeConsole()
$attached = [Probe.Con]::AttachConsole([uint32]$pty.ProcessId)
$std = UseConsole
Trace "switched: free=$freed attach=$attached std=$std"

# 4 (first): the kept handles, now that the process is on another console.
Real "kept: still writing after FreeConsole/AttachConsole`r`n"
$events = 0
$inOk = [Probe.Con]::GetNumberOfConsoleInputEvents($script:realIn, [ref]$events)
Trace "real input: $inOk, $events events (error $([Runtime.InteropServices.Marshal]::GetLastWin32Error()))"

# 3. Children.
$psi = [Diagnostics.ProcessStartInfo]::new('cmd.exe')
foreach ($a in '/c', 'echo CHILD-PROCESS-START') { $psi.ArgumentList.Add($a) }
$psi.UseShellExecute = $false
[Diagnostics.Process]::Start($psi).WaitForExit()
Start-Process cmd.exe -ArgumentList '/c', 'echo CHILD-START-PROCESS' -NoNewWindow -Wait
Start-Sleep -Milliseconds 800
$all = [Text.Encoding]::UTF8.GetString($sink.ToArray())
Set-Content -LiteralPath $Log -Value ($all -replace "`e", '^[')
Real ("kept: the pseudo console caught START={0} SP={1}`r`n" -f $all.Contains('CHILD-PROCESS-START'), $all.Contains('CHILD-START-PROCESS'))

# 5. Back on the real console, through the parent (a process attached to it).
[Probe.Con]::FreeConsole() | Out-Null
$back = [Probe.Con]::AttachConsole([uint32]$parent)
$std = UseConsole
Trace "back: attach=$back (parent $parent) std=$std"
$pty.Kill()
Start-Sleep -Milliseconds 300
Write-Host 'BACK: Write-Host from the host'
cmd.exe /c echo BACK: native from the host
Trace 'host works'
Start-Sleep -Seconds 30
