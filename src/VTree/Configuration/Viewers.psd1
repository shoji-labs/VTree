# What V opens a file with (CLAUDE.md, "Configuration: levels of PowerShell files").
# The module's level: replaced on update. Change it in your own level,
# (Split-Path $PROFILE.CurrentUserAllHosts)\VTree\Viewers.psd1, entry by
# entry (by Name; Remove = $true takes one away).
#
# An entry is tried in order, and the first that matches opens the file:
#   Extensions  the file's extension is one of these, wildcards allowed
#               ('.*proj'; none: any file)
#   Requires    commands that must exist (they may autoload); else skipped
#   Test        PowerShell run with $Path: true when the file is this kind
#   Module      the plug-in: a module imported before the entry's PowerShell
#               runs: its name, or the parts of its .psm1/.psd1 path from this
#               file's folder (joined for the platform: no separators written)
#   Show        Tree    its records, a tree of objects (Records)
#               Grid    its records, rows of columns (Records)
#               Drive   mounted as a drive (Mount), its items a tree
#               Image   pictures (Image): the thumbnail at the Info panel's
#                       foot when the file has the cursor, full screen on V
#               Markdown  a document laid out to the window (Records writes
#                       its text), code blocks in their colours
#   Records     PowerShell writing the records of $Path, streamed
#   Mount       PowerShell mounting $Path as the drive $Name, writing the drive
#   Image       PowerShell writing the pictures of $Path at $Width x $Height
#               pixels: one for a still, frames one after another ($Fps a
#               second: 1 for the thumbnail, 5 full screen). Each is a path,
#               a stream or bytes of an image file, or @{ Width; Height; Rgba }.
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
            # XML, and files that are XML by another name: NuGet's package
            # manifests and .NET's resources.
            Name       = 'Xml'
            Extensions = '.xml', '.nuspec', '.resx'
            Show       = 'Tree'
            Records    = 'Convert-FromXml -LiteralPath $Path'
        }
        @{
            # MSBuild's projects (.csproj, .vcxproj, .proj...), props and
            # targets are XML: their elements as a tree, the coloured text on T.
            Name       = 'MSBuild'
            Extensions = '.*proj', '.props', '.targets'
            Show       = 'Tree'
            Records    = 'Convert-FromXml -LiteralPath $Path'
        }
        @{
            # The powershell-yaml module (YamlDotNet), when installed: each
            # document, in the file's order; a document that is a list, each
            # of its elements. It reads the whole file (it does not stream).
            Name       = 'Yaml'
            Extensions = '.yaml', '.yml'
            Requires   = 'ConvertFrom-Yaml'
            Show       = 'Tree'
            Records    = 'Get-Content -Raw -LiteralPath $Path | ConvertFrom-Yaml -Ordered -AllDocuments | ForEach-Object { $_ }'
        }
        @{
            # Headings, lists, tables and links as a document; T shows the text.
            Name       = 'Markdown'
            Extensions = '.md', '.markdown', '.mdown', '.mkd', '.mdx'
            Show       = 'Markdown'
            Records    = 'Get-Content -Raw -LiteralPath $Path'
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
            # Container: no viewer opens; the file becomes a container of the tree,
            # under its own folder (its tables containers, their rows the items).
            Name     = 'Sqlite'
            Requires = 'Test-SqliteDatabase', 'Mount-SqliteDatabase'
            Test     = 'Test-SqliteDatabase -Path $Path'
            Show     = 'Container'
            Mount    = 'Mount-SqliteDatabase -Path $Path -Name $Name -Scope Global -ErrorAction Stop'
        }
        @{
            # The PwrArchive module (a compressed container as a drive), when
            # installed, opened in the tree as a database is. The extension gate is cheap; Test then sniffs the magic
            # bytes, so a .7z stays with the raw viewer whatever it is named.
            Name       = 'Archive'
            Requires   = 'Test-Archive', 'Mount-Archive'
            Extensions = '.zip', '.tar', '.tgz', '.gz', '.msix', '.msixbundle', '.appx', '.vsix', '.jar', '.apk', '.nupkg'
            Test       = 'Test-Archive -Path $Path'
            Show       = 'Container'
            ReadOnly   = $true   # nothing is written into a compressed container
            Mount      = 'Mount-Archive -Path $Path -Name $Name -Scope Global -ErrorAction Stop'
        }
        @{
            # VTree reads these itself (an animation's frames one after another).
            Name       = 'Image'
            Extensions = '.jpg', '.jpeg', '.png', '.gif', '.bmp', '.webp', '.tif', '.tiff', '.tga', '.qoi', '.pbm', '.ico', '.cur'
            Show       = 'Image'
            Image      = '$Path'
        }
        @{
            # SkiaSharp has no HEIC decoder: macOS converts these itself (sips).
            Name       = 'Heic'
            Extensions = '.heic', '.heif'
            Requires   = 'sips'
            Module     = 'Plugins', 'Heic', 'VTree.Heic.psm1'
            Show       = 'Image'
            Image      = 'Get-VTreeHeicPicture -Path $Path -Width $Width -Height $Height -Converter sips'
        }
        @{
            # Elsewhere ffmpeg converts them, when installed (7.0 or later for a phone's pictures).
            Name       = 'HeicFfmpeg'
            Extensions = '.heic', '.heif'
            Requires   = 'ffmpeg'
            Module     = 'Plugins', 'Heic', 'VTree.Heic.psm1'
            Show       = 'Image'
            Image      = 'Get-VTreeHeicPicture -Path $Path -Width $Width -Height $Height -Converter ffmpeg'
        }
        @{
            # The PwrSvg module draws the file, when installed. Tested by its
            # folder: its manifest exports '*', so its cmdlets are found only
            # once it is imported, and Get-Module -ListAvailable takes seconds.
            Name       = 'Svg'
            Extensions = '.svg'
            Test       = '@($env:PSModulePath -split [IO.Path]::PathSeparator | Where-Object { $_ -and (Test-Path -LiteralPath (Join-Path $_ PwrSvg)) }).Count -gt 0'
            Module     = 'Plugins', 'Svg', 'VTree.Svg.psm1'
            Show       = 'Image'
            Image      = 'Get-VTreeSvgPicture -Path $Path -Width $Width'
        }
        @{
            # ffmpeg decodes the frames, when installed.
            Name       = 'Video'
            Extensions = '.mp4', '.m4v', '.mov', '.mkv', '.webm', '.avi', '.wmv', '.mpg', '.mpeg', '.ts'
            Requires   = 'ffmpeg'
            Module     = 'Plugins', 'Video', 'VTree.Video.psm1'
            Show       = 'Image'
            Image      = 'Get-VTreeVideoFrame -Path $Path -Width $Width -Height $Height -Fps $Fps'
        }
    )
}
