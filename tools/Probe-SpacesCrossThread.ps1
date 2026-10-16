#requires -Version 7.6
using namespace System.Management.Automation
using namespace System.Management.Automation.Runspaces

Add-Type -TypeDefinition @'
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
public static class Probe
{
    public static string RunOnPool(Runspace rs, string script, int timeoutMs)
    {
        var t = Task.Run(() => {
            using var ps = PowerShell.Create(); ps.Runspace = rs;
            return string.Join(" | ", ps.AddScript(script).Invoke().Select(o => o?.ToString()));
        });
        return t.Wait(timeoutMs) ? t.Result : "DEADLOCK (timed out)";
    }
    // Calls a bound script block from a pool thread with no runspace on it.
    public static string InvokeBlockOnPool(ScriptBlock sb, int timeoutMs)
    {
        var t = Task.Run(() => string.Join(" | ", sb.Invoke().Select(o => o?.ToString())));
        try { return t.Wait(timeoutMs) ? t.Result : "DEADLOCK (timed out)"; }
        catch (AggregateException e) { return "THROWS " + e.InnerException!.GetType().Name + ": " + e.InnerException.Message.Split('\n')[0]; }
    }
}
'@

$bg = [RunspaceFactory]::CreateRunspace(); $bg.ThreadOptions = 'ReuseThread'; $bg.Open()
"pool threads, two pipelines in turn: " + [Probe]::RunOnPool($bg, '[Environment]::CurrentManagedThreadId', 3000) + ' / ' + [Probe]::RunOnPool($bg, '[Environment]::CurrentManagedThreadId', 3000) + " (caller thread $([Environment]::CurrentManagedThreadId))"

$fgVar = 'foreground'
$bound = { "fgVar=$fgVar defaultRunspace=$([runspace]::DefaultRunspace.Id)" }
"bound fg block invoked on a pool thread, fg busy: " + [Probe]::InvokeBlockOnPool($bound, 3000)
$bg.SessionStateProxy.SetVariable('Bound', $bound)
"bound fg block from bg pipeline, fg busy:         " + [Probe]::RunOnPool($bg, '& $Bound', 3000)
"same, and the block sets a global:                " + [Probe]::RunOnPool($bg, '& { $Bound.InvokeWithContext($null, $null) } ; & ([scriptblock]::Create("`$global:setFromBg = 1"))', 3000) + " fg sees setFromBg=$global:setFromBg"
$bg.SessionStateProxy.SetVariable('Writer', { $global:fromBound = 'written' })
[void][Probe]::RunOnPool($bg, '& $Writer', 3000)
"bound fg block writing a global, called in bg -> fg `$fromBound = '$global:fromBound', bg = '$($bg.SessionStateProxy.GetVariable('fromBound'))'"

'--- alias in a fork ---'
function global:fgFunction { 'fg function' }
Set-Alias -Name fgAlias -Value fgFunction -Scope Global
$iss = [InitialSessionState]::CreateDefault2()
$iss.Commands.Add([SessionStateFunctionEntry]::new('fgFunction', ${function:fgFunction}.ToString()))
$iss.Commands.Add([SessionStateAliasEntry]::new('fgAlias', 'fgFunction'))
$fork = [RunspaceFactory]::CreateRunspace($iss); $fork.Open()
"alias in fork: " + [Probe]::RunOnPool($fork, 'fgAlias', 3000)
"fork after Get-Alias loop entries: " + [Probe]::RunOnPool($fork, '(Get-Alias fgAlias).Definition', 3000)

'--- module state across runspaces ---'
$m = New-Module -Name ProbeMod -ScriptBlock { $script:counter = 0; function Step { $script:counter++; $script:counter } } | Import-Module -PassThru
Step | Out-Null
$bg.SessionStateProxy.SetVariable('Mod', $m)
"call fg module's function via `$Mod in bg: " + [Probe]::RunOnPool($bg, '& $Mod { Step }', 3000) + " ; fg counter now $(& $m { $script:counter })"

$fork.Dispose(); $bg.Dispose()
