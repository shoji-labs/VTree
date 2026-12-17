@{
    RootModule           = 'PwrVTree.psm1'

    # Built by build.ps1 on the first import (ScriptsToProcess runs before NestedModules loads it).
    # One portable assembly: the same build runs on Windows, Linux and macOS.
    NestedModules        = @('lib/VTree.dll')
    ScriptsToProcess     = @('build.ps1')

    ModuleVersion        = '0.22.2' # x-release-please-version
    GUID                 = '7d6b5f0e-4c1a-4b8e-9b0a-2f3e8c5d1a64'
    Author               = 'Shoji Labs'
    CompanyName          = 'Shoji Labs'
    Copyright            = 'Copyright (C) 2026 Shoji Labs'
    Description          = 'An XTreeGold / ZTreeWin-style file manager for every PowerShell drive, as a session mode of the pwsh console.'

    # pwsh 7.6+ only; Windows PowerShell 5.1 is not supported.
    PowerShellVersion    = '7.6'
    CompatiblePSEditions = @('Core')

    CmdletsToExport      = @('Convert-FromJson', 'Convert-FromXml', 'Enter-VTree', 'New-ItemName')
    FunctionsToExport    = @()
    AliasesToExport      = @('vtree', 'xtree', 'ztw')
    VariablesToExport    = @()

    PrivateData          = @{
        PSData = @{
            Tags       = @('FileManager', 'XTreeGold', 'ZTreeWin', 'TUI', 'Provider')
            ProjectUri = 'https://github.com/shoji-labs/VTree'
            LicenseUri = 'https://github.com/shoji-labs/VTree/blob/main/LICENSE'
        }
    }
}
