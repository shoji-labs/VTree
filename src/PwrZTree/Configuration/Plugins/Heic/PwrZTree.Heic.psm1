# PwrZTree's HEIC viewer plug-in (Viewers.psd1's Heic entries name it):
# SkiaSharp has no HEIC decoder (measured on macOS, 2026-12-06: SKCodec and
# SKImage both give nothing), so a converter makes a PNG of the picture, no
# bigger than the size asked, and PwrZTree reads that. sips is macOS's own
# and reads what a phone writes; ffmpeg is for everywhere else, and needs
# 7.0 or later for a phone's pictures, which are grids of tiles.

function Get-ZTreeHeicPicture {
    [CmdletBinding()]
    [OutputType([byte[]])]
    param(
        [Parameter(Mandatory)] [string] $Path,
        [Parameter(Mandatory)] [int] $Width,
        [Parameter(Mandatory)] [int] $Height,
        [Parameter(Mandatory)] [ValidateSet('sips', 'ffmpeg')] [string] $Converter
    )

    $tool = (Get-Command $Converter -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    $picture = Join-Path ([System.IO.Path]::GetTempPath()) ('PwrZTree.heic-' + [guid]::NewGuid().ToString('N') + '.png')
    $toolArgs = @(if ($Converter -eq 'sips') {
            '-Z', [Math]::Max($Width, $Height), '-s', 'format', 'png', $Path, '--out', $picture
        }
        else {
            '-v', 'error', '-nostdin', '-y', '-i', $Path, '-frames:v', '1', '-vf', "scale=${Width}:${Height}:force_original_aspect_ratio=decrease", $picture
        })
    try {
        # What the converter prints is kept from the pipeline: a path written there would be taken for a picture.
        $said = & $tool @toolArgs 2>&1
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $picture)) {
            throw "$Converter could not convert $(Split-Path $Path -Leaf): $($said -join ' ')"
        }

        , [System.IO.File]::ReadAllBytes($picture)
    }
    finally {
        Remove-Item -LiteralPath $picture -ErrorAction Ignore
    }
}

Export-ModuleMember -Function Get-ZTreeHeicPicture
