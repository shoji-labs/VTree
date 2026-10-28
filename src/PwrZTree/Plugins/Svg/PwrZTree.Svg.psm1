# PwrZTree's SVG viewer plug-in (Viewers.psd1's Svg entry names it): PwrSvg
# (SkiaSharp) draws the file. A vector picture is drawn at the width it is
# shown at, so the thumbnail and the full-screen view are both sharp;
# PwrZTree fits the PNG inside the height.

Import-Module PwrSvg -ErrorAction Stop

function Get-ZTreeSvgPicture {
    [CmdletBinding()]
    [OutputType([System.IO.MemoryStream])]
    param(
        [Parameter(Mandatory)] [string] $Path,
        [Parameter(Mandatory)] [int] $Width
    )

    ConvertTo-Png -Path $Path -Width $Width
}

Export-ModuleMember -Function Get-ZTreeSvgPicture
