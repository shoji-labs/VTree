@{
    RootModule           = 'PwrZTree.dll'
    ModuleVersion        = '0.13.0' # x-release-please-version
    GUID                 = '7d6b5f0e-4c1a-4b8e-9b0a-2f3e8c5d1a64'
    Author               = 'HomeOps'
    CompanyName          = 'HomeOps'
    Copyright            = 'Copyright (c) HomeOps'
    Description          = 'An XTreeGold / ZTreeWin-style file manager for every PowerShell drive, as a session mode of the pwsh console.'

    # pwsh 7.6+ only; Windows PowerShell 5.1 is not supported.
    PowerShellVersion    = '7.6'
    CompatiblePSEditions = @('Core')

    CmdletsToExport      = @('Convert-FromJson', 'Convert-FromXml', 'Enter-ZTree')
    FunctionsToExport    = @()
    AliasesToExport      = @('ztw')
    VariablesToExport    = @()

    PrivateData          = @{
        PSData = @{
            Tags       = @('FileManager', 'XTreeGold', 'ZTreeWin', 'TUI', 'Provider')
            ProjectUri = 'https://github.com/HomeOps/PwrZTree'
        }
    }
}
