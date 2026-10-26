# What V opens a file with (CLAUDE.md, "Configuration: levels of PowerShell files").
# The module's level: replaced on update. Change it in your own level,
# (Split-Path $PROFILE.CurrentUserAllHosts)\PwrZTree\Viewers.psd1, entry by
# entry (by Name; Remove = $true takes one away). A plug-in module adds its
# own entries in its manifest: PrivateData.PwrZTree.Viewers.
#
# An entry is tried in order, and the first that matches opens the file:
#   Extensions  the file's extension is one of these (none: any file)
#   Requires    commands that must exist (they may autoload); else skipped
#   Test        PowerShell run with $Path: true when the file is this kind
#   Show        Tree    its records, a tree of objects (Records)
#               Grid    its records, rows of columns (Records)
#               Drive   mounted as a drive (Mount), its items a tree
#   Records     PowerShell writing the records of $Path, streamed
#   Mount       PowerShell mounting $Path as the drive $Name, writing the drive
# The raw viewer (text, Hex, Dump) is always there too: R, or A W H D.
@{
    Viewers = @(
        @{
            Name       = 'Json'
            Extensions = '.json', '.jsonl', '.ndjson', '.geojson'
            Show       = 'Tree'
            Records    = 'Convert-FromJson -LiteralPath $Path'
        }
        @{
            Name       = 'Xml'
            Extensions = '.xml'
            Show       = 'Tree'
            Records    = 'Convert-FromXml -LiteralPath $Path'
        }
        @{
            Name       = 'Csv'
            Extensions = '.csv'
            Show       = 'Grid'
            Records    = 'Import-Csv -LiteralPath $Path'
        }
        @{
            Name       = 'Tsv'
            Extensions = '.tsv'
            Show       = 'Grid'
            Records    = 'Import-Csv -LiteralPath $Path -Delimiter "`t"'
        }
        @{
            # The PwrSqlite module (a SQLite database as a drive), when installed.
            Name     = 'Sqlite'
            Requires = 'Test-SqliteDatabase', 'Mount-SqliteDatabase'
            Test     = 'Test-SqliteDatabase -Path $Path'
            Show     = 'Drive'
            Mount    = 'Mount-SqliteDatabase -Path $Path -Name $Name -Scope Global -ErrorAction Stop'
        }
    )
}
