#requires -Version 7.6
# Probes how state can be shared, transferred or forked between runspaces.
using namespace System.Management.Automation
using namespace System.Management.Automation.Runspaces

function Report($name, [scriptblock]$probe) {
    try { $r = & $probe; "{0,-58} {1}" -f $name, ($r -join ' | ') }
    catch { "{0,-58} THROWS {1}: {2}" -f $name, $_.Exception.GetType().Name, $_.Exception.Message.Split("`n")[0] }
}

function NewSpace([InitialSessionState]$iss = [InitialSessionState]::CreateDefault2()) {
    $rs = [RunspaceFactory]::CreateRunspace($iss); $rs.ThreadOptions = 'ReuseThread'; $rs.Open(); $rs
}
function Run($rs, [string]$script, $arg) {
    $ps = [PowerShell]::Create(); $ps.Runspace = $rs
    [void]$ps.AddScript($script); if ($PSBoundParameters.ContainsKey('arg')) { [void]$ps.AddArgument($arg) }
    try { $ps.Invoke() } finally { $ps.Dispose() }
}

$fg = [runspace]::DefaultRunspace
$bg = NewSpace

'=== Sharing live objects ==='
$shared = [System.Collections.Generic.List[string]]::new()
$bg.SessionStateProxy.SetVariable('Shared', $shared)
Report 'SetVariable passes the same reference' { Run $bg '$Shared.Add("from bg")'; $shared -join ',' }
Report 'Synchronized hashtable visible both ways' {
    $h = [hashtable]::Synchronized(@{}); $bg.SessionStateProxy.SetVariable('H', $h)
    Run $bg '$H.bg = 1'; $h.fg = 2; (Run $bg '$H.Keys | Sort-Object') -join ','
}

'=== SessionStateProxy from another thread ==='
Report 'Proxy GetVariable while bg is idle' { $bg.SessionStateProxy.GetVariable('Shared').Count }
Report 'Proxy GetVariable while bg runs a pipeline' {
    $ps = [PowerShell]::Create(); $ps.Runspace = $bg; [void]$ps.AddScript('Start-Sleep -Milliseconds 800')
    $h = $ps.BeginInvoke(); Start-Sleep -Milliseconds 200
    try { $bg.SessionStateProxy.GetVariable('Shared').Count } finally { [void]$ps.EndInvoke($h); $ps.Dispose() }
}

'=== Bound script blocks ==='
$fgVar = 'foreground'
$bound = { "fgVar=$fgVar runspace=$([runspace]::DefaultRunspace.Id)" }
$bg.SessionStateProxy.SetVariable('Bound', $bound)
Report "Bound block (fg id $($fg.Id)) called in bg (id $($bg.Id))" { Run $bg '& $Bound' }
Report 'Unbound copy (Ast.GetScriptBlock) called in bg' { Run $bg '$fgVar = "bg"; & $Bound.Ast.GetScriptBlock()' }
Report 'Bound block called in bg while fg pipeline is busy' {
    # We ARE the fg pipeline right now (this script runs in it), so this is the busy case.
    $t = [System.Threading.Tasks.Task]::Run([Func[object]] { Run $bg '& $Bound' })
    if ($t.Wait(3000)) { $t.Result } else { 'DEADLOCK (timed out after 3s)' }
}

'=== Process-wide vs per-runspace state ==='
$env:PWRZ_PROBE = 'set in fg'
Report 'Environment variables are process-wide' { Run $bg '$env:PWRZ_PROBE' }
Report 'Current directory: fg $PWD vs bg $PWD' { Set-Location $env:TEMP; "fg=$PWD", "bg=$(Run $bg '$PWD.Path')" }

'=== Forking: a new runspace seeded from the live one ==='
function global:fgFunction { 'fg function' }
Set-Alias -Name fgAlias -Value fgFunction -Scope Global
$global:fgGlobal = @{ n = 42 }
New-PSDrive -Name ProbeDrive -PSProvider FileSystem -Root $env:TEMP -Scope Global | Out-Null
$sw = [Diagnostics.Stopwatch]::StartNew()
$iss = [InitialSessionState]::CreateDefault2()
$skip = [PSVariable].Assembly.GetType('System.Management.Automation.SpecialVariables')  # automatic names
foreach ($v in Get-Variable -Scope Global) {
    if ($v.Options -band ([ScopedItemOptions]::Constant -bor [ScopedItemOptions]::ReadOnly)) { continue }
    if ($v.Name -in '_', 'args', 'input', 'PSItem', 'this', 'ExecutionContext', 'Host', 'PID', 'PWD', 'MyInvocation', 'PSCmdlet', 'Error', 'StackTrace') { continue }
    $iss.Variables.Add([SessionStateVariableEntry]::new($v.Name, $v.Value, $v.Description, $v.Options))
}
foreach ($f in Get-ChildItem Function:) { if ($f.ScriptBlock) { $iss.Commands.Add([SessionStateFunctionEntry]::new($f.Name, $f.Definition)) } }
foreach ($a in Get-Alias) { $iss.Commands.Add([SessionStateAliasEntry]::new($a.Name, $a.Definition)) }
foreach ($m in Get-Module) { if ($m.Path) { $iss.ImportPSModule($m.Path) } }
$fork = NewSpace $iss
foreach ($d in Get-PSDrive) { if (-not (Run $fork "Get-PSDrive -Name '$($d.Name)' -ErrorAction Ignore")) { Run $fork "New-PSDrive -Name '$($d.Name)' -PSProvider '$($d.Provider.Name)' -Root '$($d.Root)' -Scope Global | Out-Null" } }
Run $fork 'param($p) Set-Location -LiteralPath $p' $PWD.Path
$sw.Stop()
Report "Fork built in $($sw.ElapsedMilliseconds) ms; function/alias/var/drive/pwd" {
    Run $fork 'fgFunction; fgAlias; $fgGlobal.n; (Get-PSDrive ProbeDrive).Root; $PWD.Path'
}
Report 'Fork variable is the same object (by reference)' { Run $fork '$fgGlobal.n = 43'; $global:fgGlobal.n }
Report 'Fork diverges afterwards (new fg var not seen)' { $global:later = 1; [bool](Run $fork 'Get-Variable later -ErrorAction Ignore') }

'=== Transferring a runspace to another thread ==='
Report 'Same runspace, pipelines from two threads in turn' {
    $a = [System.Threading.Tasks.Task]::Run([Func[object]] { Run $bg '[Environment]::CurrentManagedThreadId' }).Result
    $b = Run $bg '[Environment]::CurrentManagedThreadId'
    "pipeline threads: $a, $b (ReuseThread => same)"
}
Report 'Second pipeline while one runs (no nesting)' {
    $ps = [PowerShell]::Create(); $ps.Runspace = $bg; [void]$ps.AddScript('Start-Sleep -Milliseconds 500')
    $h = $ps.BeginInvoke(); Start-Sleep -Milliseconds 100
    try { Run $bg '1' } finally { [void]$ps.EndInvoke($h); $ps.Dispose() }
}

'=== Runspace pool sharing one InitialSessionState ==='
Report 'Pool: state set by one pipeline seen by the next?' {
    $pool = [RunspaceFactory]::CreateRunspacePool(1, 1); $pool.Open()
    try {
        $p1 = [PowerShell]::Create(); $p1.RunspacePool = $pool; [void]$p1.AddScript('$global:x = 5').Invoke()
        $p2 = [PowerShell]::Create(); $p2.RunspacePool = $pool; "x after reuse = $($p2.AddScript('$global:x').Invoke())"
    } finally { $pool.Dispose() }
}

$fork.Dispose(); $bg.Dispose()
