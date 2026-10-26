# Configuration: an example

The design is in `CLAUDE.md` ("Configuration: levels of PowerShell files", "The rename
language"). Nothing here is built yet; these are the files as they would look.

## Where the files are

```
~\Documents\PowerShell\
├── Microsoft.PowerShell_profile.ps1
├── PwrZTree\                         CurrentUser level: only what the user changes
│   ├── Options.psd1
│   └── Rename.ps1
└── Modules\PwrZTree\
    └── lib\Configuration\            Module level: ZTreeWin's behaviour, replaced on update
        ├── Viewers.psd1              (built: what V opens a file with)
        ├── Options.psd1
        ├── Rename.ps1
        ├── Keys.psd1                 (later)
        └── Theme.psd1                (later)
```

`Viewers.psd1` is the first file that is built. Its module level is
`src/PwrZTree/Configuration/Viewers.psd1`, built into `lib/Configuration`. For example, a user
whose CSV files use semicolons replaces one entry in their own level:

```powershell
@{
    Viewers = @(
        @{ Name = 'Csv'; Extensions = '.csv'; Show = 'Grid'; Records = 'Import-Csv -LiteralPath $Path -Delimiter '';''' }
    )
}
```

On Linux and macOS the user's level is `~/.config/powershell/PwrZTree/`. An AllUsers level
(`Split-Path $PROFILE.AllUsersAllHosts`) and `Enter-ZTree -ConfigPath` add more levels. A later
level overrides an earlier one **entry by entry**.

## Module level: `Configuration\Options.psd1`

Data only (`Import-PowerShellDataFile`: no code runs).

```powershell
@{
    RenameProtection  = 'Confirm'            # Alt-F10 4E: None | Confirm | Attributes | ConfirmAndAttributes
    CaseCycle         = 'NameAndExtension'   # Alt-F10 4U: NameAndExtension | NameOnly
    RenameSetsArchive = $true                # Alt-F10 6B (Windows only)
    RenameSyntax      = 'Both'               # Both | Legacy | PowerShell
}
```

## Module level: `Configuration\Rename.ps1`

A translator turns one operation of ZTreeWin's syntax into PowerShell text, once per
operation. Only that PowerShell runs, once per item, with `$_`, `$Name`, `$BaseName`,
`$Extension`, `$Index`, `$Count`, `$Date`, `$Counter` and `$Context`. The file is loaded as a
module of its own, so its helper functions are private to it.

```powershell
# ZTreeWin's rename language (docs/spec/03-features.md §3.3), translated into PowerShell.

function ConvertTo-Literal([string] $Text) {
    "'" + [System.Management.Automation.Language.CodeGeneration]::EscapeSingleQuotedStringContent($Text) + "'"
}

function ConvertTo-MaskExpression([string] $Mask, $Translation) {
    # §3.3.2's algorithm, producing a -f format and its arguments instead of a name:
    # overwriting characters and <insertions> become literal text of the format, * ? / become
    # one -replace on $BaseName or $Extension, and each :colon pair: asks the ColonElements.
    # ... (about a hundred lines) ...
}

@{
    Translators = @(
        @{
            Name        = 'FindReplace'
            Match       = '^"[^"]*"[^"]*"[A-Za-z1-9]*$'
            Description = 'Find and replace: "old"new"options. N E B X sections, I C case, 1-9 count, S separate words, L U W case.'
            Examples    = [ordered]@{                     # source holiday.v2.jpeg; also the tests
                '"v2"final"'  = 'holiday.final.jpeg'
                '"."_"X'      = 'holiday_v2_jpeg'
                '"""U'        = 'HOLIDAY.V2.jpeg'
            }
            Translate   = {
                param([string] $Operation)
                $null, $old, $new, $codes = $Operation -split '"', 4
                $codes    = $codes.ToUpperInvariant()
                $sections = if ($codes -match '[NEBX]') { $Matches[0] } else { 'N' }
                $operator = if ($codes -match 'C') { '-creplace' } else { '-ireplace' }
                $pattern  = [regex]::Escape($old)
                if ($codes -match 'S') { $pattern = "(?<!\p{L})$pattern(?!\p{L})" }
                $limit    = if ($codes -match '[1-9]') { $Matches[0] }
                $case     = if ($codes -match '[LUW]') { $Matches[0] }

                # PowerShell text that edits the text of $Text.
                $edit = {
                    param([string] $Text)
                    $edited = if (-not $old) { $Text }
                        elseif ($limit) {
                            $options = if ($operator -eq '-ireplace') { ", 'IgnoreCase'" }
                            "[regex]::new($(ConvertTo-Literal $pattern)$options).Replace($Text, $(ConvertTo-Literal $new), $limit)"
                        }
                        else { "($Text $operator $(ConvertTo-Literal $pattern), $(ConvertTo-Literal $new.Replace('$', '$$')))" }
                    switch ($case) {
                        'L' { "$edited.ToLowerInvariant()" }
                        'U' { "$edited.ToUpperInvariant()" }
                        'W' { "(ConvertTo-WordCaps $edited)" }
                        default { $edited }
                    }
                }

                switch ($sections) {
                    'X' { & $edit '$Name' }
                    'N' { "'{0}{1}' -f $(& $edit '$BaseName'), `$Extension" }
                    # E and B edit $Extension the same way, never matching its dot.
                }
            }
        }
        @{
            Name        = 'Mask'
            Match       = '.'                             # anything else is a mask
            Description = 'Rename mask: ? keep, / drop, * keep the rest, <insert>, :counter or date:.'
            Examples    = [ordered]@{ '*<_old>.*' = 'holiday.v2_old.jpeg'; '??/*.*' = 'hoiday.v2.jpeg' }
            Translate   = {
                param([string] $Operation, $Translation)
                ConvertTo-MaskExpression $Operation $Translation
            }
        }
    )

    # One element of a :colon pair: becomes a -f format item: its format and its argument.
    ColonElements = @(
        @{
            Name        = 'Counter'
            Match       = '^(\d*)([id])?(0?x|\d+)$'
            Description = 'A sequence number: [step] i|d start; x is the item count, 0x one less.'
            Translate   = {
                param([string] $Element)
                $null = $Element -match '^(\d*)([id])?(0?x|\d+)$'
                $step, $direction, $start = $Matches[1], $Matches[2], $Matches[3]
                $value = switch ($start) { 'x' { '$Count' } '0x' { '($Count - 1)' } default { [int] $start } }
                if (-not $direction -and $start -in 'x', '0x') { return @{ Argument = $value } }   # a constant
                $method = if ($direction -eq 'd') { 'Down' } else { 'Up' }
                $by = if ($step) { ", $step" }
                @{ Format = 'D' + $start.Length; Argument = "`$Counter.$method($value$by)" }
            }
        }
        @{
            Name      = 'Date'
            Match     = '^[acw]?(yyyy|yy|cc|mm|dd|jjj|hh|nn|ss|tt|t|[^a-z0-9<>:?/*])+$'
            Translate = {
                param([string] $Element)
                # mm -> MM, nn -> mm, hh -> HH, tt -> ff, t -> f, other characters quoted;
                # the source is $Date, or $_.LastAccessTime / CreationTime / LastWriteTime for a / c / w.
            }
        }
        @{ Name = 'Volume';         Match = '^%v$';  Translate = { @{ Argument = '$Context.Drive.VolumeLabel' } } }
        @{ Name = 'Directory';      Match = '^%6$';  Translate = { @{ Argument = '(Split-Path -Leaf $Context.Container)' } } }
        @{ Name = 'OtherDirectory'; Match = '^%j6$'; Translate = { @{ Argument = '(Split-Path -Leaf $Context.OtherContainer)' } } }
    )
}
```

What the prompt shows while a ZTreeWin user types:

```
RENAME 12 tagged files                                      F4 Confirm (yes)
    to: *<_>:001:.*
      = '{0}_{1:D3}{2}' -f $BaseName, $Counter.Up(1), $Extension
          holiday.v2.jpeg → holiday.v2_001.jpeg
```

## User level: `PwrZTree\Rename.ps1`

Only what the user adds, replaces or removes. Their own syntax is translated too, so it shows
in PowerShell like ZTreeWin's.

```powershell
@{
    Translators = @(
        # ~pattern~replacement~ is a .NET regular expression.
        @{
            Name        = 'Regex'
            Match       = '^~[^~]+~[^~]*~$'
            Description = 'A .NET regular expression: ~pattern~replacement~'
            Examples    = [ordered]@{ '~\.v(\d)~-r$1~' = 'holiday-r2.jpeg' }
            Translate   = {
                param([string] $Operation)
                $null, $pattern, $replacement = $Operation -split '~'
                "-replace '$($pattern.Replace("'", "''"))', '$($replacement.Replace("'", "''"))'"
            }
        }
    )
    ColonElements = @(
        # :%e: is the photo's own date, from its EXIF data.
        @{
            Name      = 'PhotoDate'
            Match     = '^%e$'
            Translate = { @{ Argument = "(exiftool -s3 -d '%Y%m%d' -DateTimeOriginal `$_.FullName)" } }
        }
        # Never splits the screen.
        @{ Name = 'OtherDirectory'; Remove = $true }
    )
}
```

So `~\.v(\d)~-r$1~ | *<_>:%e:.*` shows

```
      = -replace '\.v(\d)', '-r$1' | '{0}_{1}{2}' -f $BaseName, (exiftool -s3 -d '%Y%m%d' -DateTimeOriginal $_.FullName), $Extension
```

and a PowerShell user can type that second line directly.

## User level: `PwrZTree\Options.psd1`

```powershell
@{
    RenameProtection = 'None'      # only this one; the other options keep the module's values
}
```

## `Get-ZTreeConfiguration`

```
Topic   Table          Name              Level        Path
-----   -----          ----              -----        ----
Options                RenameProtection  CurrentUser  ~\Documents\PowerShell\PwrZTree\Options.psd1
Options                CaseCycle         Module       …\Modules\PwrZTree\Configuration\Options.psd1
Options                RenameSetsArchive Module       …\Modules\PwrZTree\Configuration\Options.psd1
Options                RenameSyntax      Module       …\Modules\PwrZTree\Configuration\Options.psd1
Rename  Translators    Regex             CurrentUser  ~\Documents\PowerShell\PwrZTree\Rename.ps1
Rename  Translators    FindReplace       Module       …\Modules\PwrZTree\Configuration\Rename.ps1
Rename  Translators    Mask              Module       …\Modules\PwrZTree\Configuration\Rename.ps1
Rename  ColonElements  PhotoDate         CurrentUser  ~\Documents\PowerShell\PwrZTree\Rename.ps1
Rename  ColonElements  Counter           Module       …
Rename  ColonElements  Date              Module       …
Rename  ColonElements  Volume            Module       …
Rename  ColonElements  Directory         Module       …
```

The user's translators are tried before the module's, since `Mask` matches anything.
`OtherDirectory` is gone: the user's level removed it. Each entry's `Examples` are its
documentation (F1's rename page) and its tests (a broken one warns when the file loads).
