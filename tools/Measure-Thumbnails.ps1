<#
.SYNOPSIS
    Measures ways to make a thumbnail with SkiaSharp, on real images.

.DESCRIPTION
    For each image, times three ways to get a thumbnail that fits -Size:
      Full    decode the whole image, then resize (the naive way);
      Scaled  SKCodec decodes a JPEG directly at 1/2, 1/4 or 1/8 of its size
              (other formats: full size), then resize;
      (each file is read once first, timed as ReadMs, so all three read from
      the OS cache)
      Exif    the small JPEG preview a camera stores in the EXIF data, when
              there is one, decoded and resized.
    Prints per-format medians. Run it in a child pwsh (Add-Type locks DLLs):
      pwsh -NoProfile -File tools\Measure-Thumbnails.ps1 -Path ~\Pictures

    -Skia is the folder with SkiaSharp.dll and runtimes\<rid>\native (e.g.
    the PwrSvg module's net8 folder).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Path,
    [string]$Skia = (Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'PowerShell\Modules\PwrSvg\1.0.2\net8'),
    [int]$Size = 160,
    [int]$Count = 40
)

$rid = if ($IsWindows) { 'win' } elseif ($IsMacOS) { 'osx' } else { 'linux' }
$arch = [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString().ToLowerInvariant()
$native = Get-ChildItem (Join-Path $Skia 'runtimes') -Recurse -File -Filter 'libSkiaSharp*' |
    Where-Object { $_.FullName -match "[\\/]$rid(-$arch)?[\\/]native[\\/]" } | Select-Object -First 1
if (-not $native) { throw "No native SkiaSharp for $rid-$arch under '$Skia'." }
Write-Verbose "Native library: $($native.FullName)"
[void][Runtime.InteropServices.NativeLibrary]::Load($native.FullName)
Add-Type -Path (Join-Path $Skia 'SkiaSharp.dll')

Add-Type -ReferencedAssemblies (Join-Path $Skia 'SkiaSharp.dll'), System.Runtime, System.IO, System.Collections, System.Linq -IgnoreWarnings -TypeDefinition @'
using System;
using System.Diagnostics;
using System.IO;
using SkiaSharp;

public static class ThumbProbe
{
    static SKSizeI Fit(int w, int h, int size)
    {
        var s = Math.Min((double)size / w, (double)size / h);
        return new SKSizeI(Math.Max(1, (int)(w * s)), Math.Max(1, (int)(h * s)));
    }

    public static double Full(string path, int size, out string dims)
    {
        var sw = Stopwatch.StartNew();
        using var bitmap = SKBitmap.Decode(path);
        var fit = Fit(bitmap.Width, bitmap.Height, size);
        using var small = bitmap.Resize(new SKImageInfo(fit.Width, fit.Height), SKFilterQuality.Medium);
        dims = $"{bitmap.Width}x{bitmap.Height}";
        return sw.Elapsed.TotalMilliseconds;
    }

    public static double Scaled(string path, int size, out string decodedAt)
    {
        var sw = Stopwatch.StartNew();
        using var codec = SKCodec.Create(path);
        var info = codec.Info;
        // The smallest scale whose result is still at least the target.
        var scale = (float)Math.Max((double)size / info.Width, (double)size / info.Height);
        var scaled = codec.GetScaledDimensions(Math.Min(1f, scale));
        var target = new SKImageInfo(scaled.Width, scaled.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var bitmap = new SKBitmap(target);
        var result = codec.GetPixels(target, bitmap.GetPixels());
        if (result != SKCodecResult.Success && result != SKCodecResult.IncompleteInput)
        {
            throw new InvalidOperationException(result.ToString());
        }

        var fit = Fit(info.Width, info.Height, size);
        using var small = bitmap.Resize(new SKImageInfo(fit.Width, fit.Height), SKFilterQuality.Medium);
        decodedAt = $"{scaled.Width}x{scaled.Height}";
        return sw.Elapsed.TotalMilliseconds;
    }

    // The EXIF thumbnail: APP1 "Exif", TIFF header, IFD0 -> IFD1 tags 0x0201/0x0202.
    public static double Exif(string path, int size, out string found)
    {
        var sw = Stopwatch.StartNew();
        found = "none";
        using var file = File.OpenRead(path);
        var head = new byte[Math.Min(file.Length, 128 * 1024)];
        file.ReadExactly(head);
        var thumb = ExifThumbnail(head);
        if (thumb is null)
        {
            return -1;
        }

        using var bitmap = SKBitmap.Decode(thumb);
        if (bitmap is null)
        {
            return -1;
        }

        var fit = Fit(bitmap.Width, bitmap.Height, size);
        using var small = bitmap.Resize(new SKImageInfo(fit.Width, fit.Height), SKFilterQuality.Medium);
        found = $"{bitmap.Width}x{bitmap.Height}";
        return sw.Elapsed.TotalMilliseconds;
    }

    static byte[] ExifThumbnail(byte[] b)
    {
        if (b.Length < 4 || b[0] != 0xFF || b[1] != 0xD8) return null;
        var i = 2;
        while (i + 4 < b.Length && b[i] == 0xFF)
        {
            var marker = b[i + 1];
            var len = (b[i + 2] << 8) | b[i + 3];
            if (marker == 0xE1 && i + 10 < b.Length && b[i + 4] == 'E' && b[i + 5] == 'x' && b[i + 6] == 'i' && b[i + 7] == 'f')
            {
                var tiff = i + 10;
                var little = b[tiff] == 'I';
                int U16(int o) => little ? b[o] | (b[o + 1] << 8) : (b[o] << 8) | b[o + 1];
                int U32(int o) => little ? b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24) : (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3];
                var ifd0 = tiff + U32(tiff + 4);
                if (ifd0 + 2 >= b.Length) return null;
                var n0 = U16(ifd0);
                var next = ifd0 + 2 + (n0 * 12);
                if (next + 4 > b.Length) return null;
                var ifd1Offset = U32(next);
                if (ifd1Offset == 0) return null;
                var ifd1 = tiff + ifd1Offset;
                if (ifd1 + 2 >= b.Length) return null;
                int offset = 0, length = 0;
                for (var e = 0; e < U16(ifd1); e++)
                {
                    var entry = ifd1 + 2 + (e * 12);
                    if (entry + 12 > b.Length) return null;
                    var tag = U16(entry);
                    if (tag == 0x0201) offset = U32(entry + 8);
                    if (tag == 0x0202) length = U32(entry + 8);
                }

                if (offset == 0 || length == 0 || tiff + offset + length > b.Length) return null;
                var result = new byte[length];
                Array.Copy(b, tiff + offset, result, 0, length);
                return result;
            }

            if (marker == 0xDA) break; // image data: no more metadata
            i += 2 + len;
        }

        return null;
    }
}
'@

$files = Get-ChildItem $Path -Recurse -File -Include *.jpg, *.jpeg, *.png, *.webp, *.gif -ErrorAction SilentlyContinue |
    Where-Object { $_.Attributes -notmatch 'Offline|RecallOnDataAccess' } |
    Group-Object { $_.Extension.ToLowerInvariant() -replace 'jpeg', 'jpg' } |
    ForEach-Object { $_.Group | Get-Random -Count ([Math]::Min($Count, $_.Count)) -SetSeed 1 }

# Warm up the native library and JIT once.
$warm = $files | Select-Object -First 1
$d = $null; [void][ThumbProbe]::Full($warm.FullName, $Size, [ref]$d)

$rows = foreach ($f in $files) {
    $dims = $null; $at = $null; $exif = $null
    # The first read of a file pays the disk (or the cloud): time it on its own,
    # then every method reads from the OS cache, so they compare fairly.
    $read = [Diagnostics.Stopwatch]::StartNew(); [void][IO.File]::ReadAllBytes($f.FullName); $readMs = $read.Elapsed.TotalMilliseconds
    try {
        [pscustomobject]@{
            Ext      = $f.Extension.ToLowerInvariant()
            KB       = [int]($f.Length / 1KB)
            ReadMs   = $readMs
            FullMs   = [ThumbProbe]::Full($f.FullName, $Size, [ref]$dims)
            ScaledMs = [ThumbProbe]::Scaled($f.FullName, $Size, [ref]$at)
            ExifMs   = [ThumbProbe]::Exif($f.FullName, $Size, [ref]$exif)
            Size     = $dims
            Decoded  = $at
            Exif     = $exif
        }
    }
    catch { Write-Warning "$($f.Name): $($_.Exception.Message)" }
}

function Median($values) { $v = @($values | Sort-Object); if ($v.Count) { $v[[int][Math]::Floor($v.Count / 2)] } }
$rows | Group-Object Ext | ForEach-Object {
    $withExif = @($_.Group | Where-Object ExifMs -ge 0)
    [pscustomobject]@{
        Format      = $_.Name
        Files       = $_.Count
        MedianKB    = Median $_.Group.KB
        ReadMs      = [Math]::Round((Median $_.Group.ReadMs), 1)
        FullMs      = [Math]::Round((Median $_.Group.FullMs), 1)
        ScaledMs    = [Math]::Round((Median $_.Group.ScaledMs), 1)
        ExifFound   = $withExif.Count
        ExifMs      = if ($withExif.Count) { [Math]::Round((Median $withExif.ExifMs), 1) } else { $null }
        Example     = ($_.Group | Select-Object -First 1 | ForEach-Object { "$($_.Size) -> decoded $($_.Decoded), exif $($_.Exif)" })
    }
} | Format-Table -AutoSize | Out-String -Width 200
