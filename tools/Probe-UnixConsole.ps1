<#
.SYNOPSIS
    Probe (Linux, macOS): put a pseudo terminal in place of this process's
    terminal, so every program it starts lands there, while what it draws
    still reaches the real terminal through descriptors it kept.

.DESCRIPTION
    1. A pty pair (posix_openpt); the real terminal's descriptors are kept
       (dup of 0 and 1).
    2. The process's 0, 1 and 2 become the pty's secondary side (dup2), and
       the process lets go of its controlling terminal (TIOCNOTTY), so a
       child that opens /dev/tty cannot reach the real one.
    3. Children: Process.Start with inherited descriptors, one asking the
       terminal's size, one writing to /dev/tty.
    4. A line through the kept descriptor must reach the real terminal.
    5. Back: 0, 1 and 2 are the real terminal again.
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Log)

$trace = [IO.Path]::ChangeExtension($Log, '.trace.txt')
function Trace([string]$text) { Add-Content -LiteralPath $trace -Value ("{0:HH:mm:ss.fff} {1}" -f (Get-Date), $text) }
Set-Content -LiteralPath $trace -Value 'start'
trap { Trace "ERROR: $_ at $($_.InvocationInfo.ScriptLineNumber)"; break }

Add-Type -Namespace Probe -Name Libc -MemberDefinition @'
[DllImport("libc", SetLastError = true)] public static extern int posix_openpt(int flags);
[DllImport("libc", SetLastError = true)] public static extern int grantpt(int fd);
[DllImport("libc", SetLastError = true)] public static extern int unlockpt(int fd);
[DllImport("libc", SetLastError = true)] public static extern IntPtr ptsname(int fd);
[DllImport("libc", SetLastError = true)] public static extern int open(string path, int flags);
[DllImport("libc", SetLastError = true)] public static extern int dup(int fd);
[DllImport("libc", SetLastError = true)] public static extern int dup2(int from, int to);
[DllImport("libc", SetLastError = true)] public static extern int close(int fd);
[DllImport("libc", SetLastError = true)] public static extern long write(int fd, byte[] buffer, long count);
[DllImport("libc", SetLastError = true)] public static extern int ioctl(int fd, ulong request, IntPtr argument);
[DllImport("libc", SetLastError = true)] public static extern long read(int fd, byte[] buffer, long count);
[DllImport("libc", SetLastError = true)] public static extern int getsid(int pid);
[DllImport("libc", SetLastError = true)] public static extern int getpid();
[DllImport("libc", SetLastError = true)] public static extern IntPtr signal(int sig, IntPtr handler);
[DllImport("libc", SetLastError = true)] public static extern int tcsetpgrp(int fd, int pgrp);
[DllImport("libc", SetLastError = true)] public static extern int getpgrp();
// The pty's output, read on a thread of its own (a blocking read).
public static System.IO.MemoryStream Pump(int fd)
{
    var sink = new System.IO.MemoryStream();
    var thread = new System.Threading.Thread(() =>
    {
        var buffer = new byte[4096];
        long n;
        while ((n = read(fd, buffer, buffer.Length)) > 0) { lock (sink) { sink.Write(buffer, 0, (int)n); } }
    }) { IsBackground = true };
    thread.Start();
    return sink;
}
public static string Taken(System.IO.MemoryStream sink) { lock (sink) { return System.Text.Encoding.UTF8.GetString(sink.ToArray()); } }
'@

$isMac = $IsMacOS
$readWrite = 2; $noCtty = $isMac ? 0x20000 : 0x100
$tiocnotty = $isMac ? [uint64]0x20007471 : [uint64]0x5422

function Real([string]$text) { $b = [Text.Encoding]::UTF8.GetBytes($text); [void][Probe.Libc]::write($script:realOut, $b, $b.Length) }

# 1. The pty, and the real terminal kept.
$main = [Probe.Libc]::posix_openpt($readWrite -bor $noCtty)
[void][Probe.Libc]::grantpt($main); [void][Probe.Libc]::unlockpt($main)
$name = [Runtime.InteropServices.Marshal]::PtrToStringUTF8([Probe.Libc]::ptsname($main))
$secondary = [Probe.Libc]::open($name, $readWrite -bor $noCtty)
$script:realOut = [Probe.Libc]::dup(1)
$realIn = [Probe.Libc]::dup(0)
Trace "pty $name main=$main secondary=$secondary kept out=$($script:realOut) in=$realIn"
Real "kept: writing to the real terminal`r`n"

$sink = [Probe.Libc]::Pump($main)
Trace 'pumping'

# 2. 0, 1, 2 onto the pty, and the pty as the controlling terminal when this
# process leads its session (letting go of the real one sends the session
# SIGHUP: ignored meanwhile); otherwise no controlling terminal at all.
$tiocsctty = $isMac ? [uint64]0x20007461 : [uint64]0x540E
$sighup = 1; $ignore = [IntPtr]1
$leader = [Probe.Libc]::getsid(0) -eq [Probe.Libc]::getpid()
Trace "session leader: $leader"
$was = [Probe.Libc]::signal($sighup, $ignore)
$tty = [Probe.Libc]::open('/dev/tty', $readWrite)
$notty = if ($tty -ge 0) { [Probe.Libc]::ioctl($tty, $tiocnotty, [IntPtr]::Zero) } else { 'no /dev/tty' }
if ($tty -ge 0) { [void][Probe.Libc]::close($tty) }
$sctty = if ($leader) { [Probe.Libc]::ioctl($secondary, $tiocsctty, [IntPtr]::Zero) } else { 'not a leader' }
$fg = if ($leader) { [Probe.Libc]::tcsetpgrp($secondary, [Probe.Libc]::getpgrp()) } else { '-' }
[void][Probe.Libc]::signal($sighup, $was)
$d = (0, 1, 2 | ForEach-Object { [Probe.Libc]::dup2($secondary, $_) }) -join ','
Trace "switched: TIOCNOTTY=$notty TIOCSCTTY=$sctty tcsetpgrp=$fg dup2=$d"
Real "kept: still writing after the switch`r`n"

# 3. Children.
foreach ($script in 'echo CHILD-STDOUT', 'echo CHILD-SIZE $(stty size 2>&1)', 'echo CHILD-TTY > /dev/tty 2>/dev/null || echo CHILD-NO-TTY') {
    $psi = [Diagnostics.ProcessStartInfo]::new('/bin/sh')
    $psi.ArgumentList.Add('-c'); $psi.ArgumentList.Add($script)
    $psi.UseShellExecute = $false
    [Diagnostics.Process]::Start($psi).WaitForExit()
}
Trace 'children done'
Start-Sleep -Milliseconds 500
$all = [Probe.Libc]::Taken($sink)
Set-Content -LiteralPath $Log -Value $all
Real ("kept: the pty caught STDOUT={0} SIZE={1} TTY={2} NO-TTY={3}`r`n" -f $all.Contains('CHILD-STDOUT'), $all.Contains('CHILD-SIZE'), $all.Contains('CHILD-TTY'), $all.Contains('CHILD-NO-TTY'))

# 5. Back: the real terminal as 0, 1, 2 and, for a leader, as the controlling terminal again.
$was = [Probe.Libc]::signal($sighup, $ignore)
if ($leader) {
    [void][Probe.Libc]::ioctl($secondary, $tiocnotty, [IntPtr]::Zero)
    $again = [Probe.Libc]::ioctl($realIn, $tiocsctty, [IntPtr]::Zero)
    $fgBack = [Probe.Libc]::tcsetpgrp($realIn, [Probe.Libc]::getpgrp())
    Trace "back: TIOCSCTTY=$again tcsetpgrp=$fgBack"
}
[void][Probe.Libc]::signal($sighup, $was)
$b = (0, 1, 2 | ForEach-Object { [Probe.Libc]::dup2(($_ -eq 0 ? $realIn : $script:realOut), $_) }) -join ','
Trace "back: dup2=$b"
Write-Host 'BACK: Write-Host from the host'
/bin/sh -c 'echo BACK: native from the host'
Trace 'host works'
Start-Sleep -Seconds 20
