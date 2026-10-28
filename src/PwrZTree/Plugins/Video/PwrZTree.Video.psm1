# PwrZTree's video viewer plug-in (Viewers.psd1's Video entry names it):
# ffmpeg decodes the file at $Fps frames a second, scaled and padded to the
# size asked, and each frame is written as pixels as soon as it is decoded.
# PwrZTree shows them at that rate and stops the pipeline when the cursor
# moves on; ffmpeg waits meanwhile (its output pipe fills), so a long video
# costs only what is shown. ffplay plays in a window of its own and cannot
# draw in a terminal, so frames come from ffmpeg, its sibling.

function Get-ZTreeVideoFrame {
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory)] [string] $Path,
        [Parameter(Mandatory)] [int] $Width,
        [Parameter(Mandatory)] [int] $Height,
        [Parameter(Mandatory)] [double] $Fps
    )

    $ffmpeg = (Get-Command ffmpeg -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    $rate = $Fps.ToString([cultureinfo]::InvariantCulture)
    $filter = "fps=$rate,scale=${Width}:${Height}:force_original_aspect_ratio=decrease,pad=${Width}:${Height}:(ow-iw)/2:(oh-ih)/2"
    $start = [System.Diagnostics.ProcessStartInfo]::new($ffmpeg)
    foreach ($argument in '-v', 'error', '-nostdin', '-i', $Path, '-vf', $filter, '-an', '-f', 'rawvideo', '-pix_fmt', 'rgba', '-') {
        $start.ArgumentList.Add($argument)
    }
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.CreateNoWindow = $true
    $process = [System.Diagnostics.Process]::Start($start)
    try {
        $output = $process.StandardOutput.BaseStream
        $frameBytes = $Width * $Height * 4
        do {
            $frame = [byte[]]::new($frameBytes)
            $read = 0
            do {
                $count = $output.Read($frame, $read, $frameBytes - $read)
                $read += $count
            } while ($count -gt 0 -and $read -lt $frameBytes)
            if ($read -eq $frameBytes) {
                [pscustomobject]@{ Width = $Width; Height = $Height; Rgba = $frame }
            }
        } while ($read -eq $frameBytes)
    }
    finally {
        if (-not $process.HasExited) { $process.Kill() }
        $process.Dispose()
    }
}

Export-ModuleMember -Function Get-ZTreeVideoFrame
