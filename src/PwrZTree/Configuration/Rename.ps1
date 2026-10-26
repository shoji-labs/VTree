# ZTreeWin's rename language (docs/spec/03-features.md §3.3), translated into PowerShell.
#
# The module's level: replaced on update. Your own level is
# (Split-Path $PROFILE.CurrentUserAllHosts)\PwrZTree\Rename.ps1: it returns the
# same tables, holding only what you add, replace (same Name) or remove
# (@{ Name = 'X'; Remove = $true }). Its translators are tried before these.
#
# A translator turns one operation of ZTreeWin's syntax (a stage between |)
# into PowerShell text, once per operation. Only that PowerShell runs, once
# per item, with $_ (the item), $Name, $BaseName, $Extension (with its dot),
# $Index, $Count, $Date (the clock when the operation started), $Counter
# ($Counter.Up(start, step), $Counter.Down(start, step)) and $Context
# (Drive.VolumeLabel, Container, OtherContainer).
#
# This file is loaded as a module of its own: its functions are private to
# it, except ConvertTo-WordCaps, which the translated code calls.

# A string as PowerShell writes it in single quotes.
function ConvertTo-Literal([string] $Text) {
    "'" + [System.Management.Automation.Language.CodeGeneration]::EscapeSingleQuotedStringContent($Text) + "'"
}

# ZTreeWin's Word Caps: the first letter, and every letter after a space or
# a symbol, upper case; the rest lower. Digits are not symbols.
function ConvertTo-WordCaps([string] $Text) {
    $out = [System.Text.StringBuilder]::new($Text.Length)
    $start = $true
    foreach ($c in $Text.ToCharArray()) {
        if ([char]::IsLetter($c)) {
            [void]$out.Append($(if ($start) { [char]::ToUpperInvariant($c) } else { [char]::ToLowerInvariant($c) }))
            $start = $false
        }
        else {
            [void]$out.Append($c)
            $start = -not [char]::IsDigit($c)
        }
    }
    $out.ToString()
}
Export-ModuleMember -Function ConvertTo-WordCaps

# What a section of the result is made of: literal text, or a value (a -f
# format item: Argument, and Format after the colon, if any).
function New-Literal([string] $Text) { [pscustomobject]@{ Kind = 'Literal'; Text = $Text } }
function New-Value([string] $Argument, [string] $Format) { [pscustomobject]@{ Kind = 'Value'; Argument = $Argument; Format = $Format } }

# The pieces as one PowerShell expression: a literal, an expression, or 'format' -f arguments.
function ConvertTo-Expression($Pieces) {
    $parts = [System.Collections.Generic.List[object]]::new()
    foreach ($piece in $Pieces) {
        if ($piece.Kind -eq 'Literal' -and $parts.Count -gt 0 -and $parts[-1].Kind -eq 'Literal') {
            $parts[-1] = New-Literal ($parts[-1].Text + $piece.Text)
        }
        elseif ($piece.Kind -ne 'Literal' -or $piece.Text.Length -gt 0) { $parts.Add($piece) }
    }
    if ($parts.Count -eq 0) { return "''" }
    if ($parts.Count -eq 1 -and $parts[0].Kind -eq 'Literal') { return ConvertTo-Literal $parts[0].Text }
    if ($parts.Count -eq 1 -and -not $parts[0].Format) { return $parts[0].Argument }
    $arguments = [System.Collections.Generic.List[string]]::new()
    $format = foreach ($part in $parts) {
        if ($part.Kind -eq 'Literal') { $part.Text.Replace('{', '{{').Replace('}', '}}') }
        else {
            $at = $arguments.IndexOf($part.Argument)
            if ($at -lt 0) { $at = $arguments.Count; $arguments.Add($part.Argument) }
            '{' + $at + $(if ($part.Format) { ':' + $part.Format }) + '}'
        }
    }
    (ConvertTo-Literal (-join $format)) + ' -f ' + ($arguments -join ', ')
}

# The mask's tokens, for one section: Subst (a character that overwrites),
# Insert (inserted text), Keep (?), Drop (/), Star (*), Value (a colon pair's
# element). Colon pairs and insertions are read here (§3.3.2-§3.3.4).
function Read-MaskSection([string] $Section, $Elements, $Shared) {
    $script:at = 0
    $tokens = [System.Collections.Generic.List[object]]::new()
    Read-Tokens $Section $tokens $Elements $Shared -Stop ''
    # ** is invalid; a later * (after a colon pair, as in the manual's *.*:.001:*) finds nothing left.
    if ($Section.Contains('**')) { throw "** in '$Section'" }
    $first = $true
    foreach ($token in $tokens) {
        if ($token.Kind -eq 'Star') {
            if (-not $first) { $token.Kind = 'Insert'; $token.Char = '' }
            $first = $false
        }
    }
    $tokens
}

function Add-Token($Tokens, [string] $Kind, [string] $Char) { $Tokens.Add([pscustomobject]@{ Kind = $Kind; Char = $Char }) }

# Tokens until $Stop ('>' inside an insertion, '' at the end); characters are
# Subst outside insertions, Insert inside them.
function Read-Tokens([string] $Text, $Tokens, $Elements, $Shared, [string] $Stop, [switch] $Inserting) {
    while ($script:at -lt $Text.Length) {
        $c = $Text[$script:at]
        $script:at++
        switch -CaseSensitive ($c) {
            { $Stop -and $c -eq $Stop } { return }
            '<' { Read-Tokens $Text $Tokens $Elements $Shared -Stop '>' -Inserting; continue }
            '>' { throw "a > without its <" }
            ':' { Read-ColonPair $Text $Tokens $Elements $Shared; continue }
            '?' { Add-Token $Tokens 'Keep' $c; continue }
            '/' { Add-Token $Tokens 'Drop' $c; continue }
            '*' { Add-Token $Tokens 'Star' $c; continue }
            default { Add-Token $Tokens $(if ($Inserting) { 'Insert' } else { 'Subst' }) $c }
        }
    }
    if ($Stop) { throw "a $([char]$(if ($Stop -eq '>') { '<' } else { $Stop })) without its $Stop" }
}

# A colon pair: template characters (inserted), insertions, wildcards, and
# elements (runs of letters, digits and %), each translated by the first
# ColonElements entry whose Match fits it.
function Read-ColonPair([string] $Text, $Tokens, $Elements, $Shared) {
    $close = $Text.IndexOf(':', $script:at)
    if ($close -lt 0) { throw "a : without its closing :" }
    $content = $Text.Substring($script:at, $close - $script:at)
    $selector = Get-DateSelector ([regex]::Match($content, '^%?[A-Za-z0-9]+').Value)
    $alone = $content
    $previous = $null
    while ($script:at -lt $close) {
        $c = $Text[$script:at]
        if ($c -eq '<') {
            $script:at++
            $end = $Text.IndexOf('>', $script:at)
            if ($end -lt 0 -or $end -gt $close) { throw "a < without its >" }
            foreach ($i in $Text.Substring($script:at, $end - $script:at).ToCharArray()) {
                Add-Token $Tokens $(switch ($i) { '?' { 'Keep' } '/' { 'Drop' } '*' { 'Star' } default { 'Insert' } }) $i
            }
            $script:at = $end + 1
            $previous = 'Insert'
            continue
        }
        if ($c -in '?', '/', '*') {
            if ($previous -eq 'Counter') { throw "a wildcard right after a sequence number in :${content}:" }
            Add-Token $Tokens $(switch ($c) { '?' { 'Keep' } '/' { 'Drop' } '*' { 'Star' } }) $c
            $script:at++
            $previous = 'Wildcard'
            continue
        }
        $word = [regex]::Match($Text.Substring($script:at, $close - $script:at), '^%?[A-Za-z0-9]+').Value
        if (-not $word) {
            Add-Token $Tokens 'Insert' $c
            $script:at++
            $previous = 'Template'
            continue
        }
        $script:at += $word.Length
        $element = $Elements | Where-Object { $word -match $_.Match } | Select-Object -First 1
        if (-not $element) { throw "'$word' in :${content}: is not a sequence number, a date or a place" }
        $pair = @{ Selector = $selector; Alone = ($alone -eq $word); Shared = $Shared }
        foreach ($value in @(& $element.Translate $word $pair)) {
            if ($value -is [string]) { Add-Token $Tokens 'Insert' $value }
            else { $Tokens.Add([pscustomobject]@{ Kind = 'Value'; Argument = $value.Argument; Format = $value.Format }) }
        }
        $previous = $element.Name
    }
    $script:at = $close + 1
}

# A pair's leading a, c or w (the item's access, creation or write time):
# only when the word without it is date elements and the word itself is not
# (ccyy is the century and the year, wyyyymmdd the write time's date).
$script:DateUnits = '(yyyy|yy|cc|jjj|mm|dd|hh|nn|ss|tt|t)+'
function Get-DateSelector([string] $Word) {
    if ($Word -match "^[acw]$script:DateUnits$" -and $Word -notmatch "^$script:DateUnits$") { $Word.Substring(0, 1).ToLowerInvariant() }
}

# One section's result from its source text ($Source: PowerShell text) and
# its tokens (§3.3.2's algorithm): as pieces when the source is not needed
# or is kept whole, else one -replace whose regular expression consumes the
# source as the mask does.
function ConvertTo-SectionPieces($Tokens, [string] $Source) {
    $kinds = @($Tokens.Kind)
    if ('Keep' -notin $kinds -and 'Star' -notin $kinds) {
        # The source is not kept: only the mask's own characters and values.
        return @(foreach ($t in $Tokens) { if ($t.Kind -eq 'Value') { New-Value $t.Argument $t.Format } elseif ($t.Kind -in 'Subst', 'Insert') { New-Literal $t.Char } })
    }
    if ('Subst' -notin $kinds -and 'Keep' -notin $kinds -and 'Drop' -notin $kinds) {
        # Only the star consumes: it keeps the whole source.
        return @(foreach ($t in $Tokens) { switch ($t.Kind) { 'Star' { New-Value $Source '' } 'Value' { New-Value $t.Argument $t.Format } default { New-Literal $t.Char } } })
    }
    $pattern = [System.Text.StringBuilder]::new('^')
    $replacement = [System.Collections.Generic.List[object]]::new()
    $group = 0
    $star = 'Star' -in $kinds
    foreach ($t in $Tokens) {
        switch ($t.Kind) {
            'Subst' { [void]$pattern.Append('.?'); $replacement.Add((New-Literal $t.Char)) }
            'Drop' { [void]$pattern.Append('.?') }
            'Keep' { [void]$pattern.Append('(.?)'); $group++; $replacement.Add((New-Value ('${' + $group + '}') '')) }
            'Star' { [void]$pattern.Append('(.*?)'); $group++; $replacement.Add((New-Value ('${' + $group + '}') '')) }
            'Insert' { $replacement.Add((New-Literal $t.Char)) }
            'Value' { $replacement.Add((New-Value $t.Argument $t.Format)) }
        }
    }
    [void]$pattern.Append($(if ($star) { '$' } else { '.*' }))
    $values = @($replacement | Where-Object { $_.Kind -eq 'Value' -and -not $_.Argument.StartsWith('${') })
    $text = if ($values.Count -eq 0) {
        ConvertTo-Literal (-join ($replacement | ForEach-Object { if ($_.Kind -eq 'Literal') { $_.Text.Replace('$', '$$') } else { $_.Argument } }))
    }
    else {
        # Values go in through -f: group references and braces are escaped for it,
        # and a value's own $ for -replace.
        $arguments = [System.Collections.Generic.List[string]]::new()
        $format = foreach ($r in $replacement) {
            if ($r.Kind -eq 'Literal') { $r.Text.Replace('$', '$$').Replace('{', '{{').Replace('}', '}}') }
            elseif ($r.Argument.StartsWith('${')) { $r.Argument.Replace('{', '{{').Replace('}', '}}') }
            else {
                $argument = if ($r.Format) { $r.Argument } else { "`"`$($($r.Argument))`".Replace('`$', '`$`$')" }
                $at = $arguments.IndexOf($argument)
                if ($at -lt 0) { $at = $arguments.Count; $arguments.Add($argument) }
                '{' + $at + $(if ($r.Format) { ':' + $r.Format }) + '}'
            }
        }
        '(' + (ConvertTo-Literal (-join $format)) + ' -f ' + ($arguments -join ', ') + ')'
    }
    @(New-Value "($Source -replace $(ConvertTo-Literal $pattern.ToString()), $text)" '')
}

# The mask's rightmost period outside <...> and :...: pairs, or -1.
function Find-MaskPeriod([string] $Mask) {
    $period = -1
    $depth = 0
    $colon = $false
    for ($i = 0; $i -lt $Mask.Length; $i++) {
        switch ($Mask[$i]) {
            '<' { $depth++ }
            '>' { $depth-- }
            ':' { $colon = -not $colon }
            '.' { if ($depth -eq 0 -and -not $colon) { $period = $i } }
        }
    }
    $period
}

# The PowerShell expression for a whole mask (one stage).
function ConvertTo-MaskExpression([string] $Mask, $Elements) {
    # Sequence numbers share one counter: the last one's start and step (§3.3.3).
    $counters = [regex]::Matches($Mask, ':([^:]*):') | ForEach-Object { [regex]::Matches($_.Groups[1].Value, '(?<![A-Za-z%])(\d*)([id])(0x|x|\d+)|(?<![A-Za-z%\d])(\d+)(?![A-Za-z])') }
    $last = $counters | Select-Object -Last 1
    $shared = if ($last) {
        if ($last.Groups[2].Success) {
            @{ Step = $(if ($last.Groups[1].Value) { [int]$last.Groups[1].Value } else { 1 }); Down = $last.Groups[2].Value -eq 'd'; Start = $last.Groups[3].Value }
        }
        else { @{ Step = 1; Down = $false; Start = $last.Groups[4].Value } }
    }

    $period = Find-MaskPeriod $Mask
    $nameMask = if ($period -ge 0) { $Mask.Substring(0, $period) } else { $Mask }
    $pieces = [System.Collections.Generic.List[object]]::new()
    $pieces.AddRange(@(ConvertTo-SectionPieces (Read-MaskSection $nameMask $Elements $shared) '$BaseName'))
    if ($period -ge 0) {
        $extMask = $Mask.Substring($period + 1)
        if ($extMask -eq '*') { $pieces.Add((New-Value '$Extension' '')) }
        elseif ($extMask) {
            $tokens = Read-MaskSection $extMask $Elements $shared
            $ext = @(ConvertTo-SectionPieces $tokens "`$Extension.TrimStart('.')")
            if ('Keep' -in $tokens.Kind -or 'Star' -in $tokens.Kind) {
                # Kept from the source, it may be empty: then no period.
                $pieces.Add((New-Value "`$(if (`$e = $(ConvertTo-Expression $ext)) { `".`$e`" })" ''))
            }
            else {
                $pieces.Add((New-Literal '.'))
                $pieces.AddRange($ext)
            }
        }
    }
    ConvertTo-Expression $pieces
}

# A find and replace's edit of one section's text (§3.3.5).
function ConvertTo-EditExpression([string] $Text, [string] $Old, [string] $New, [string] $Codes) {
    $pattern = [regex]::Escape($Old)
    if ($Codes -match 'S') { $pattern = "(?<!\p{L})$pattern(?!\p{L})" }
    $sensitive = $Codes -match 'C'
    $edited = if (-not $Old) { $Text }
        elseif ($Codes -match '[1-9]') {
            $options = if ($sensitive) { '' } else { ", 'IgnoreCase'" }
            "[regex]::new($(ConvertTo-Literal $pattern)$options).Replace($Text, $(ConvertTo-Literal $New.Replace('$', '$$')), $($Matches[0]))"
        }
        else { "($Text $(if ($sensitive) { '-creplace' } else { '-ireplace' }) $(ConvertTo-Literal $pattern), $(ConvertTo-Literal $New.Replace('$', '$$')))" }
    switch -Regex ($Codes) {
        'L' { return "$edited.ToLowerInvariant()" }
        'U' { return "$edited.ToUpperInvariant()" }
        'W' { return "(ConvertTo-WordCaps $edited)" }
    }
    $edited
}

@{
    Translators = @(
        @{
            Name        = 'FindReplace'
            Match       = '^"[^"]*"[^"]*"[A-Za-z1-9]*$'
            Description = 'Find and replace: "old"new"options. N E B X sections, I C case, 1-9 count, S separate words, L U W case.'
            Examples    = [ordered]@{
                '"v2"final"' = 'holiday.final.jpeg'
                '"jpeg"jpg"E' = 'holiday.v2.jpg'
                '"."_"'      = 'holiday_v2.jpeg'
                '"."_"X'     = 'holiday_v2_jpeg'
                '"day"night"S' = 'holiday.v2.jpeg'
                '"""U'       = 'HOLIDAY.V2.jpeg'
                '"""BW'      = 'Holiday.V2.Jpeg'
            }
            Translate   = {
                param([string] $Operation)
                $null, $old, $new, $codes = $Operation -split '"', 4
                $codes = $codes.ToUpperInvariant()
                $sections = if ($codes -match '[NEBX]') { $Matches[0] } else { 'N' }
                $name = { ConvertTo-EditExpression '$BaseName' $old $new $codes }
                $extension = { "`$(if (`$e = $(ConvertTo-EditExpression "`$Extension.TrimStart('.')" $old $new $codes)) { `".`$e`" })" }
                switch ($sections) {
                    'X' { ConvertTo-EditExpression '$Name' $old $new $codes }
                    'N' { "'{0}{1}' -f $(& $name), `$Extension" }
                    'E' { "'{0}{1}' -f `$BaseName, $(& $extension)" }
                    'B' { "'{0}{1}' -f $(& $name), $(& $extension)" }
                }
            }
        }
        @{
            Name        = 'Mask'
            Match       = '.'
            Description = 'Rename mask: ? keep, / drop, * keep the rest, other characters overwrite, <insert>, :counter, date or place:.'
            Examples    = [ordered]@{
                'X*.*'        = 'Xoliday.v2.jpeg'
                '*.png'       = 'holiday.v2.png'
                '*_old.*'     = 'holida_old.jpeg'
                '*<_old>.*'   = 'holiday.v2_old.jpeg'
                '??/*.*'      = 'hoiday.v2.jpeg'
                '*.'          = 'holiday.v2'
                'abc.*'       = 'abc.jpeg'
                '*///.*'      = 'holiday.jpeg'
                '<IMG_>*.*'   = 'IMG_holiday.v2.jpeg'
                '*.*<.bak>'   = 'holiday.v2.jpeg.bak'
                '*<_>:001:.*' = 'holiday.v2_001.jpeg'
            }
            Translate   = {
                param([string] $Operation, $Translation)
                ConvertTo-MaskExpression $Operation $Translation.ColonElements
            }
        }
    )

    # One element of a :colon pair:, as -f format items: @{ Argument; Format }
    # (a string is inserted text). $Pair has Selector (a, c or w: the item's
    # own times), Alone (the element is the whole pair) and Shared (the
    # counter all sequence numbers share: Start, Step, Down).
    ColonElements = @(
        @{
            Name        = 'Counter'
            Match       = '^(\d*[id](0x|x|\d+)|0x|x|\d+)$'
            Description = 'A sequence number: [step] i|d start (its digits are the width); x is the item count, 0x one less.'
            Translate   = {
                param([string] $Element, $Pair)
                $start = [regex]::Match($Element, '(0x|x|\d+)$').Value
                if ($Element -in 'x', '0x' -and $Pair.Alone) {
                    return @{ Argument = $(if ($Element -eq 'x') { '$Count' } else { '($Count - 1)' }) }   # a constant
                }
                $shared = $Pair.Shared
                $value = switch ($shared.Start) { 'x' { '$Count' } '0x' { '($Count - 1)' } default { [long]$_ } }
                $method = if ($shared.Down) { 'Down' } else { 'Up' }
                $step = if ($shared.Step -ne 1) { ", $($shared.Step)" }
                $width = if ($start -match '^\d+$') { $start.Length } else { 1 }
                @{ Argument = "`$Counter.$method($value$step)"; Format = $(if ($width -gt 1) { "D$width" }) }
            }
        }
        @{
            Name        = 'Date'
            Match       = '^[acw]?(yyyy|yy|cc|jjj|mm|dd|hh|nn|ss|tt|t)+$'
            Description = 'The date and time: yyyy yy cc mm dd jjj hh nn ss t tt; a leading a, c or w takes the item''s access, creation or write time.'
            Translate   = {
                param([string] $Element, $Pair)
                $text = $Element.ToLowerInvariant()
                $own = Get-DateSelector $text
                $selector = if ($own) { $own; $text = $text.Substring(1) } else { $Pair.Selector }
                $source = if ($selector -eq 'a') { '$_.LastAccessTime' } elseif ($selector -eq 'c') { '$_.CreationTime' } elseif ($selector -eq 'w') { '$_.LastWriteTime' } else { '$Date' }
                $net = @{ yyyy = 'yyyy'; yy = 'yy'; mm = 'MM'; dd = 'dd'; hh = 'HH'; nn = 'mm'; ss = 'ss'; tt = 'ff'; t = 'f' }
                $run = ''
                foreach ($unit in [regex]::Matches($text, 'yyyy|yy|cc|jjj|mm|dd|hh|nn|ss|tt|t').Value) {
                    if ($net.ContainsKey($unit)) { $run += $net[$unit]; continue }
                    if ($run) { @{ Argument = $source; Format = $(if ($run.Length -eq 1) { "%$run" } else { $run }) }; $run = '' }
                    if ($unit -eq 'cc') { @{ Argument = "[int][math]::Floor($source.Year / 100)"; Format = 'D2' } }
                    else { @{ Argument = "$source.DayOfYear"; Format = 'D3' } }
                }
                if ($run) { @{ Argument = $source; Format = $(if ($run.Length -eq 1) { "%$run" } else { $run }) } }
            }
        }
        @{ Name = 'Volume';    Match = '^%v$'; Description = 'The volume label of the item''s drive.'; Translate = { @{ Argument = '$Context.Drive.VolumeLabel' } } }
        @{ Name = 'Directory'; Match = '^%6$'; Description = 'The name of the item''s directory.';    Translate = { @{ Argument = '(Split-Path -Leaf $Context.Container)' } } }
        @{
            Name        = 'OtherDirectory'
            Match       = '^%j6$'
            Description = 'The name of the directory in the other pane of a split screen.'
            Translate   = { @{ Argument = '$(if (-not $Context.OtherContainer) { throw ''Invalid mask: no other pane'' }; Split-Path -Leaf $Context.OtherContainer)' } }
        }
    )
}
