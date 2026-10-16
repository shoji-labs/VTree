#requires -Version 7.6
<#
.SYNOPSIS
    Measures candidate status glyphs for the tree and item list: Unicode width
    class, emoji properties, and coverage in common terminal fonts.
.DESCRIPTION
    A glyph is safe for a one-cell status mark when:
    - its East Asian Width is N or Na (narrow everywhere); A (ambiguous) is
      narrow in Western terminals but two cells in CJK-configured ones, the
      same class as the box-drawing characters the tree already uses;
    - it has no Emoji property (terminals may draw those as two-cell colour
      emoji, especially with VS16);
    - the fonts terminals use contain it (else it falls back to another
      font, often at a different width or baseline).
    Windows only for the font check (WPF GlyphTypeface).
.PARAMETER UcdPath
    Directory holding EastAsianWidth.txt and emoji-data.txt from
    https://www.unicode.org/Public/UCD/latest/ucd/.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $UcdPath,
    [string[]] $Fonts = @('CascadiaMono.ttf', 'consola.ttf', 'lucon.ttf', 'cour.ttf', 'CaskaydiaCoveNerdFontMono-Regular.ttf')
)

function Read-Ranges([string]$file, [scriptblock]$select) {
    $map = @{}
    foreach ($line in [IO.File]::ReadLines($file)) {
        if ($line -match '^([0-9A-F]{4,6})(?:\.\.([0-9A-F]{4,6}))?\s*;\s*(\w+)') {
            $lo = [Convert]::ToInt32($Matches[1], 16); $hi = if ($Matches[2]) { [Convert]::ToInt32($Matches[2], 16) } else { $lo }
            $value = $Matches[3]
            if (& $select $value) { for ($c = $lo; $c -le $hi; $c++) { $map[$c] = ($map[$c], $value | Where-Object { $_ }) -join ',' } }
        }
    }
    $map
}

Write-Verbose "Reading Unicode data from '$UcdPath'."
$eaw = Read-Ranges (Join-Path $UcdPath 'EastAsianWidth.txt') { $true }
$emoji = Read-Ranges (Join-Path $UcdPath 'emoji-data.txt') { param($v) $v -in 'Emoji', 'Emoji_Presentation' }

Add-Type -AssemblyName PresentationCore
$faces = foreach ($f in $Fonts) {
    $path = @("$env:WINDIR\Fonts\$f", "$env:LOCALAPPDATA\Microsoft\Windows\Fonts\$f") | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $path) { Write-Warning "Font '$f' not installed; skipped."; continue }
    [pscustomobject]@{ Name = [IO.Path]::GetFileNameWithoutExtension($f); Face = [Windows.Media.GlyphTypeface]::new([uri]$path) }
}

$groups = [ordered]@{
    'Circles'      = '● ○ ◉ ◎ ◌ ◍ ◦ • ∙ · ⦁ ⚬'
    'Part circles' = '◐ ◑ ◒ ◓ ◔ ◕ ◴ ◵ ◶ ◷'
    'Squares'      = '■ □ ▪ ▫ ◼ ◻ ▣ ▢ ◧ ◨ ◩ ◪'
    'Diamonds'     = '◆ ◇ ◈ ⬥ ⬦ ❖'
    'Triangles'    = '▲ △ ▼ ▽ ▶ ▷ ◀ ◁ ▸ ▹ ▾ ▿ ◂ ◃ ► ◄ ‣'
    'Stars, marks' = '✱ ✶ ✳ ✲ ※ ⁂ ⁎ ∗ ★ ☆ † ‡ § ¶ ¤'
    'Check, cross' = '✓ ✔ ✗ ✘ × ⨯ ⊗ ⊘ ⊖ ⊕ ⊙ ⊛ ⦸'
    'Warning'      = '! ‼ ⁉ ¡ ⚠ ⚡ ⌁ ⏻'
    'Time'         = '⧖ ⧗ ⌛ ⏳ ⌚ ⏱ ◷'
    'Arrows'       = '← ↑ → ↓ ↻ ↺ ⟳ ⟲ ⇄ ⇅ ⇡ ⇣ ↯ ⤓ ⤒ ⇢ ⇠'
    'Delta, signs' = '∆ ∇ ± ∓ ≠ ≈ ⁺ ⁻ ∴ ∵'
    'Braille'      = '⠋ ⠙ ⠹ ⠸ ⠼ ⠴ ⠦ ⠧ ⠇ ⠏ ⣾ ⣽ ⣻ ⢿ ⡿ ⣟ ⣯ ⣷'
    'Blocks'       = '▏ ▎ ▍ ▌ ▋ ▊ ▉ █ ░ ▒ ▓ ▖ ▗ ▘ ▝'
    'Box light'    = '─ │ ├ └ ┌ ┤ ┬ ┴ ┼ ╭ ╮ ╯ ╰'
    'Box heavy'    = '━ ┃ ┣ ┗ ┏ ┝ ┠ ┡ ┢ ┞ ┟ ┕ ┖ ┸ ┰'
    'Box double'   = '═ ║ ╠ ╚ ╔ ╞ ╟ ╘ ╙ ╒ ╓'
    'Box dashed'   = '┄ ┅ ┈ ┉ ╌ ╍ ┆ ┇ ┊ ┋ ╎ ╏'
    'Box half'     = '╴ ╵ ╶ ╷ ╸ ╹ ╺ ╻ ╼ ╽ ╾ ╿'
}

foreach ($g in $groups.GetEnumerator()) {
    foreach ($ch in $g.Value -split ' ') {
        $cp = [char]::ConvertToUtf32($ch, 0)
        $row = [ordered]@{
            Group = $g.Key; Glyph = $ch; Code = 'U+{0:X4}' -f $cp
            EAW = $eaw[$cp] ?? 'N'; Emoji = $emoji[$cp] ?? ''
        }
        foreach ($f in $faces) { $row[$f.Name] = if ($f.Face.CharacterToGlyphMap.ContainsKey($cp)) { 'y' } else { '-' } }
        $covered = @($faces | Where-Object { $_.Face.CharacterToGlyphMap.ContainsKey($cp) }).Count
        $row.Verdict = if ($row.Emoji) { 'avoid: emoji' }
            elseif ($row.EAW -in 'W', 'F') { 'avoid: wide' }
            elseif ($covered -lt $faces.Count - 1) { "weak: $covered/$($faces.Count) fonts" }
            elseif ($row.EAW -eq 'A') { 'ok (ambiguous, like box lines)' }
            else { 'ok' }
        [pscustomobject]$row
    }
}
