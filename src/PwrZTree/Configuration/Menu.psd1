# The F9 Application Menu (spec §3.5): commands of your own, in folders.
# The module's level: replaced on update. Make your own in
# (Split-Path $PROFILE.CurrentUserAllHosts)\PwrZTree\Menu.psd1: its top items
# replace these by Name, add to them, or take one away (@{ Name = 'X'; Remove = $true }).
#
# An item is a folder (Items) or a command (Script): one PowerShell line,
# run in the drive's eXecute console as if typed there (it goes into your
# history), with:
#   $Item       the item under the cursor (the folder in the tree)
#   $Path       its path
#   $Directory  the folder it is in (the folder itself in the tree)
#   $Tagged     the tagged items
# Description says what it does (else the menu shows the script).
@{
    Items = @(
        @{
            Name   = 'Open in the system''s file browser'
            Script = 'Invoke-Item -LiteralPath $Directory'
        }
        @{
            Name  = 'Git'
            Items = @(
                @{ Name = 'Status'; Script = 'git -C $Directory status' }
                @{ Name = 'Log, the last 20'; Script = 'git -C $Directory log --oneline -20' }
                @{ Name = 'Diff'; Script = 'git -C $Directory diff' }
            )
        }
        @{
            Name  = 'Tagged items'
            Items = @(
                @{ Name = 'List them'; Script = '$Tagged | Format-Table -AutoSize' }
                @{ Name = 'Hash them'; Script = '$Tagged | Get-FileHash | Format-Table -AutoSize' }
            )
        }
        @{
            Name        = 'Size of the folder'
            Description = 'Files and bytes under it'
            Script      = 'Get-ChildItem -LiteralPath $Directory -Recurse -File | Measure-Object -Property Length -Sum'
        }
    )
}
