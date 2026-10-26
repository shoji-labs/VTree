# PwrZTree's cmdlets (Enter-ZTree, alias ztw; Convert-FromJson, Convert-FromXml;
# New-ItemName) come from lib/PwrZTree.dll, a nested module built by build.ps1
# on the first import. Importing it also binds the hotkey (Alt+z) in an
# interactive console.

# The history lists of PwrZTree's own prompts (rename, filespec, copy and move),
# in ZTreeWin's ZTW.HST format. Set $PwrZTreeHistoryPath to keep it elsewhere
# (before or after importing); it is never next to the module.
if ($null -eq (Get-Variable -Name PwrZTreeHistoryPath -Scope Global -ErrorAction Ignore)) {
    $global:PwrZTreeHistoryPath = [PwrZTree.ZtwHistory]::DefaultPath
}

Export-ModuleMember -Cmdlet * -Alias *
