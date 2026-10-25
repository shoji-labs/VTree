#Requires -Version 7.6
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$Force,
    [string]$DotnetVersion = '10'
)

# Builds lib/PwrZTree.dll when it is missing, or when the clone has moved to
# another commit since the last build (a pull), so a clone is importable with
# no step by hand. One portable assembly (no native binaries; the platform is
# chosen at run time), so the same build runs on Windows, Linux and macOS.
#
# The body runs in a child scope on purpose: the manifest runs this file
# through ScriptsToProcess, in the CALLER'S session state, and a bare
# `$ErrorActionPreference = 'Stop'` there would stay set in their session.
& {
    $ErrorActionPreference = 'Stop'

    $root = $PSScriptRoot
    $lib = Join-Path $root 'lib'
    $target = Join-Path $lib 'PwrZTree.dll'
    $stamp = Join-Path $lib '.commit'
    $commit = if (Get-Command git -CommandType Application -ErrorAction Ignore) { git -C $root rev-parse HEAD 2>$null }
    $built = if (Test-Path $stamp) { (Get-Content $stamp -Raw).Trim() }

    if (-not $Force -and (Test-Path $target) -and (-not $commit -or $commit -eq $built)) {
        Write-Verbose "PwrZTree is built for this commit in $lib; skipping. Pass -Force to rebuild."
        return
    }

    $sdks = dotnet --list-sdks 2>&1
    if (-not $sdks -or ($sdks -is [System.Management.Automation.ErrorRecord])) {
        if (Get-Command apk -ErrorAction SilentlyContinue) {
            Write-Host "No .NET SDK found; installing dotnet${DotnetVersion}-sdk via apk..."
            & apk add --no-progress "dotnet${DotnetVersion}-sdk"
        } elseif (Get-Command apt-get -ErrorAction SilentlyContinue) {
            Write-Host "No .NET SDK found; installing dotnet-sdk-${DotnetVersion}.0 via apt-get..."
            & apt-get install -y "dotnet-sdk-${DotnetVersion}.0"
        } else {
            throw "PwrZTree is built on its first import and needs the .NET $DotnetVersion SDK: https://dotnet.microsoft.com/download"
        }
    }

    Write-Host 'Building PwrZTree...'

    # Built aside, then copied in: intermediates stay out of the clone (it
    # may live in a synced folder), and a failed build leaves lib/ as it was.
    $temp = [System.IO.Path]::GetTempPath()
    $out = Join-Path $temp ('PwrZTree.build-' + [guid]::NewGuid().ToString('N'))
    try {
        dotnet build (Join-Path $root 'src' 'PwrZTree' 'PwrZTree.csproj') -c $Configuration -o $out --artifacts-path (Join-Path $temp 'PwrZTree.artifacts') | Write-Verbose
        if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE" }

        New-Item -ItemType Directory -Force $lib | Out-Null
        try {
            Copy-Item (Join-Path $out '*') $lib -Recurse -Force
        } catch [System.IO.IOException] {
            # Another pwsh has the previous build loaded: .NET cannot unload it.
            if (Test-Path $target) {
                Write-Warning "PwrZTree was updated, but another pwsh has the previous build loaded; this one uses it too. Close those sessions and import again to build ($($_.Exception.Message))."
                return
            }

            throw
        }

        if ($commit) { Set-Content -LiteralPath $stamp -Value $commit }
        Write-Verbose "Built PwrZTree into $lib."
    } finally {
        Remove-Item -LiteralPath $out -Recurse -Force -ErrorAction SilentlyContinue
    }
}
