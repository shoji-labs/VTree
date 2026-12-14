# PwrVTree is VTree's PowerShell module. Its cmdlets (Enter-VTree, aliases vtree, xtree and ztw; Convert-FromJson, Convert-FromXml;
# New-ItemName) come from lib/VTree.dll, a nested module built by build.ps1
# on the first import. Importing it also binds the hotkey (Alt+z) in an
# interactive console.

# The history lists of VTree's own prompts (rename, filespec, copy and move),
# in ZTreeWin's ZTW.HST format. Set $VTreeHistoryPath to keep it elsewhere
# (before or after importing); it is never next to the module.
if ($null -eq (Get-Variable -Name VTreeHistoryPath -Scope Global -ErrorAction Ignore)) {
    $global:VTreeHistoryPath = [VTree.ZtwHistory]::DefaultPath
}

Export-ModuleMember -Cmdlet * -Alias *
