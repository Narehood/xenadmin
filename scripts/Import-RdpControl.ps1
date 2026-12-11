# Use Windows PowerShell 5.1 for the .NET Framework System.Design assembly.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Design
$options = [System.Windows.Forms.Design.AxImporter+Options]::new()
$options.outputDirectory = (Resolve-Path -LiteralPath "$PSScriptRoot\..\XenAdmin\RDP").Path
$options.silentMode = $true
$options.overwriteRCW = $true
$importer = [System.Windows.Forms.Design.AxImporter]::new($options)
$null = $importer.GenerateFromFile([IO.FileInfo]::new("$env:WinDir\System32\mstscax.dll"))
foreach ($assembly in 'MSTSCLib.dll', 'AxMSTSCLib.dll') {
    if (-not (Test-Path -LiteralPath (Join-Path $options.outputDirectory $assembly) -PathType Leaf)) {
        throw "RDP interop generation failed to produce $assembly."
    }
}
