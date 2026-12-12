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
# no step by hand. One portable assembly (the platform is chosen at run time;
# SkiaSharp's native library comes for every platform under lib/runtimes), so
# the same build runs on Windows, Linux and macOS.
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

    # dotnet: on PATH, else a user-mode install (dotnet-install.sh puts it in
    # ~/.dotnet; DOTNET_ROOT points there), which a pwsh started without a
    # login shell does not have on its PATH.
    $exe = if ($IsWindows) { 'dotnet.exe' } else { 'dotnet' }
    $dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Ignore | Select-Object -First 1).Source
    if (-not $dotnet) {
        $dotnet = @($env:DOTNET_ROOT, (Join-Path $HOME '.dotnet')) | Where-Object { $_ } |
            ForEach-Object { Join-Path $_ $exe } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        if ($dotnet) { $env:DOTNET_ROOT = Split-Path $dotnet } # so the SDK finds its own runtime
    }

    # The module targets net$DotnetVersion.0: an SDK of that major version or later is needed.
    $sdks = @(if ($dotnet) { & $dotnet --list-sdks 2>$null })
    $fits = @($sdks | Where-Object { $_ -match '^(\d+)\.' -and [int]$Matches[1] -ge [int]$DotnetVersion })
    if ($fits.Count -eq 0) {
        if (Get-Command apk -ErrorAction SilentlyContinue) {
            Write-Host "No .NET $DotnetVersion SDK found; installing dotnet${DotnetVersion}-sdk via apk..."
            & apk add --no-progress "dotnet${DotnetVersion}-sdk"
        } elseif (Get-Command apt-get -ErrorAction SilentlyContinue) {
            Write-Host "No .NET $DotnetVersion SDK found; installing dotnet-sdk-${DotnetVersion}.0 via apt-get..."
            & apt-get install -y "dotnet-sdk-${DotnetVersion}.0"
        } else {
            $found = if ($sdks) { 'found: ' + (($sdks | ForEach-Object { ($_ -split ' ')[0] }) -join ', ') } else { 'no dotnet on PATH, in $DOTNET_ROOT or in ~/.dotnet' }
            $how = if ($IsMacOS) { 'brew install --cask dotnet-sdk' }
                elseif ($IsWindows) { "winget install Microsoft.DotNet.SDK.$DotnetVersion, or https://dotnet.microsoft.com/download" }
                else { 'https://dotnet.microsoft.com/download' }
            throw "PwrZTree is built on its first import and needs the .NET $DotnetVersion SDK ($found). Install it ($how) and import again."
        }

        $dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Ignore | Select-Object -First 1).Source
        if (-not $dotnet) { throw "dotnet is still not on PATH after installing the .NET $DotnetVersion SDK." }
    }

    # A pwsh that loaded the previous build holds its files (.NET cannot unload
    # an assembly): it is tested for, and that build is kept until it closes.
    $holders = @(Get-Process pwsh -ErrorAction Ignore | Where-Object {
            $_.Modules.FileName | Where-Object { $_ -and $_.StartsWith($lib, [System.StringComparison]::OrdinalIgnoreCase) }
        })
    if ($holders.Count -gt 0 -and (Test-Path -LiteralPath $target)) {
        Write-Warning "PwrZTree was updated, but pwsh $($holders.Id -join ', ') has the previous build loaded; it is used until those sessions close. Import again after closing them to build."
        return
    }

    Write-Host 'Building PwrZTree...'

    # Built aside, then copied in: intermediates stay out of the clone (it
    # may live in a synced folder), and a failed build leaves lib/ as it was.
    $temp = [System.IO.Path]::GetTempPath()
    $out = Join-Path $temp ('PwrZTree.build-' + [guid]::NewGuid().ToString('N'))
    # The ShojiTty packages come from GitHub Packages, which wants a token even to
    # read (nuget.config): the GitHub CLI's, for the length of the build only.
    $hadToken = [bool]$env:GITHUB_PACKAGES_TOKEN
    $gh = (Get-Command gh -CommandType Application -ErrorAction Ignore | Select-Object -First 1).Source
    if (-not $hadToken -and $gh) { $env:GITHUB_PACKAGES_TOKEN = & $gh auth token 2>$null }
    try {
        # Every line goes to Write-Verbose (`& build.ps1 -Verbose -Force` shows them:
        # Import-Module -Verbose does not reach a ScriptsToProcess script), and a
        # failure carries dotnet's errors, so the import says why.
        $log = [System.Collections.Generic.List[string]]::new()
        & $dotnet build (Join-Path $root 'src' 'PwrZTree' 'PwrZTree.csproj') -c $Configuration -o $out --artifacts-path (Join-Path $temp 'PwrZTree.artifacts') 2>&1 |
            ForEach-Object { $log.Add("$_"); $_ } | Write-Verbose
        if ($LASTEXITCODE -ne 0) {
            $errors = @($log | Where-Object { $_ -match ': error ' } | Select-Object -Unique)
            $shown = if ($errors.Count -gt 0) { $errors | Select-Object -First 10 } else { $log | Select-Object -Last 20 }
            if ($log -match 'nuget\.pkg\.github\.com.*(401|403)|NU1301') {
                $shown = @("The ShojiTty packages could not be read from GitHub Packages. Sign the GitHub CLI in with the read:packages scope (gh auth refresh -s read:packages), or set GITHUB_PACKAGES_TOKEN.") + $shown
            }
            throw "dotnet build failed with exit code $LASTEXITCODE (& '$PSCommandPath' -Verbose -Force shows the whole build):`n$($shown -join "`n")"
        }

        New-Item -ItemType Directory -Force $lib | Out-Null
        Copy-Item (Join-Path $out '*') $lib -Recurse -Force

        if ($commit) { Set-Content -LiteralPath $stamp -Value $commit }
        Write-Verbose "Built PwrZTree into $lib."
    } finally {
        if (-not $hadToken) { Remove-Item Env:GITHUB_PACKAGES_TOKEN -ErrorAction Ignore }
        Remove-Item -LiteralPath $out -Recurse -Force -ErrorAction SilentlyContinue
    }
}
