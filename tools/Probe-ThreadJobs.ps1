#requires -Version 7.6
"pwsh $($PSVersionTable.PSVersion); Start-ThreadJob from: $((Get-Command Start-ThreadJob).Source) $((Get-Command Start-ThreadJob).Version)"
"Start-ThreadJob parameters: " + ((Get-Command Start-ThreadJob).Parameters.Keys | Where-Object { $_ -notin [System.Management.Automation.PSCmdlet]::CommonParameters } | Sort-Object) -join ', '
"ForEach-Object -Parallel params: " + ((Get-Command ForEach-Object).ParameterSets | Where-Object Name -eq 'ParallelParameterSet').Parameters.Name -join ', '

New-PSDrive -Name ProbeDrive -PSProvider FileSystem -Root $env:TEMP -Scope Global | Out-Null
function global:fgFunction { 'fg' }
$live = [System.Collections.Generic.List[string]]::new()
Set-Location $env:TEMP

$sw = [Diagnostics.Stopwatch]::StartNew()
$j = Start-ThreadJob -Name probe -ScriptBlock {
    $l = $using:live; $l.Add("added in job")
    [pscustomobject]@{
        Thread    = [Environment]::CurrentManagedThreadId
        Runspace  = [runspace]::DefaultRunspace.Id
        Drive     = [bool](Get-PSDrive ProbeDrive -ErrorAction Ignore)
        Function  = [bool](Get-Command fgFunction -ErrorAction Ignore)
        Pwd       = $PWD.Path
    }
    1..3 | ForEach-Object { Write-Progress -Activity copy -PercentComplete ($_ * 33); Start-Sleep -Milliseconds 50 }
}
"Get-Job sees it: " + ((Get-Job | Where-Object Id -eq $j.Id).Name)
$r = $j | Wait-Job | Receive-Job; $sw.Stop()
"first job: $($sw.ElapsedMilliseconds) ms; caller thread $([Environment]::CurrentManagedThreadId), runspace $([runspace]::DefaultRunspace.Id)"
$r | Format-List | Out-String
"`$using passes the live object: $($live -join ',')"
"progress records kept on the job: $($j.ChildJobs[0].Progress.Count + $j.Progress.Count)"

$sw.Restart(); 1..10 | ForEach-Object { Start-ThreadJob { [runspace]::DefaultRunspace.Id } } | Wait-Job | Receive-Job -AutoRemoveJob -Wait | Out-Null; $sw.Stop()
"10 more jobs: $($sw.ElapsedMilliseconds) ms"
"runspace ids of 4 sequential jobs: " + ((1..4 | ForEach-Object { Start-ThreadJob { [runspace]::DefaultRunspace.Id } | Receive-Job -Wait -AutoRemoveJob }) -join ',')
"runspace ids, ForEach-Object -Parallel (reuse): " + ((1..6 | ForEach-Object -Parallel { [runspace]::DefaultRunspace.Id } -ThrottleLimit 2) -join ',')
Get-Job | Remove-Job -Force
