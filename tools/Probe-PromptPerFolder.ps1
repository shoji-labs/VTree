# Run with the user's profile: renders the real prompt for several folders by pushd / cd / prompt / popd.
$folders = 'X:\source\HomeOps\PwrZTree', 'X:\source\HomeOps\PwrZTree\src', 'X:\source\wmux', $env:TEMP
Set-Location $env:USERPROFILE
$global:hookCalls = 0
$userHook = $ExecutionContext.InvokeCommand.LocationChangedAction
$ExecutionContext.InvokeCommand.LocationChangedAction = { $global:hookCalls++ }
"prompt source: $((Get-Command prompt).Source) / module: $((Get-Command prompt).Module)"
cmd /c exit 3; $before = @{ Pwd = $PWD.Path; Exit = $LASTEXITCODE; Stack = (Get-Location -Stack).Count }

foreach ($f in $folders) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    Push-Location -LiteralPath $f
    try { $text = (prompt) -join '' } finally { Pop-Location }
    $plain = $text -replace "`e\][^`a`e]*(`a|`e\\)", '' -replace "`e\[[0-9;?]*[A-Za-z]", ''
    "{0,-32} {1,4} ms  {2}" -f $f, $sw.ElapsedMilliseconds, $plain.Trim()
}
"after: PWD unchanged=$($PWD.Path -eq $before.Pwd)  LASTEXITCODE=$LASTEXITCODE (was $($before.Exit))  stack depth unchanged=$((Get-Location -Stack).Count -eq $before.Stack)"
"LocationChangedAction calls during 4 renders: $global:hookCalls"
$ExecutionContext.InvokeCommand.LocationChangedAction = $userHook

# Same with the hook switched off for the render.
$global:hookCalls = 0
$ExecutionContext.InvokeCommand.LocationChangedAction = { $global:hookCalls++ }
$saved = $ExecutionContext.InvokeCommand.LocationChangedAction
$ExecutionContext.InvokeCommand.LocationChangedAction = $null
Push-Location -LiteralPath $folders[0]; try { $null = prompt } finally { Pop-Location }
$ExecutionContext.InvokeCommand.LocationChangedAction = $saved
"with the hook suspended: $global:hookCalls calls"
