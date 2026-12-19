#Requires -Version 7.6
<#
.SYNOPSIS
    Lays PwrVTree out as the PowerShell Gallery delivers it: built, with no
    need of the .NET SDK on the machine that installs it.
.DESCRIPTION
    A clone builds lib/ on its first import (build.ps1). A package carries
    lib/ already built, so build.ps1 finds it and does nothing. The folder
    this writes is what Publish-PSResource -Path takes.
.PARAMETER Destination
    The folder to hold the module's folder; PwrVTree is made (anew) in it.
.OUTPUTS
    The module's folder.
.EXAMPLE
    Publish-PSResource -Path (tools/New-ModulePackage.ps1 -Destination $env:RUNNER_TEMP) -ApiKey $key
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Destination
)

$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot
$module = Join-Path $Destination 'PwrVTree'
if (Test-Path -LiteralPath $module) {
    Remove-Item -LiteralPath $module -Recurse -Force
}

New-Item -ItemType Directory -Force $module | Out-Null

& (Join-Path $root 'build.ps1') -Configuration Release -Force

# What an installed module needs: the manifest and what it names, the licence
# and the page the Gallery shows.
$shipped = 'PwrVTree.psd1', 'PwrVTree.psm1', 'build.ps1', 'LICENSE', 'README.md'
foreach ($file in $shipped) {
    Copy-Item -LiteralPath (Join-Path $root $file) -Destination $module
}

# The Claude Code skills; Sync-ClaudeSkills links them from the installed module.
Copy-Item -LiteralPath (Join-Path $root 'skills') -Destination $module -Recurse

# Debug symbols and the commit stamp of a clone are of no use to an install.
Copy-Item -LiteralPath (Join-Path $root 'lib') -Destination $module -Recurse
Get-ChildItem -LiteralPath (Join-Path $module 'lib') -Recurse -File -Force |
    Where-Object { $_.Extension -eq '.pdb' -or $_.Name -eq '.commit' } |
    Remove-Item -Force

Write-Verbose "PwrVTree is laid out in $module."
Get-Item -LiteralPath $module
