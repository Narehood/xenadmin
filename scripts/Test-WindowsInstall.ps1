<#
.SYNOPSIS
Compares the installed shell with a trusted Windows ZIP of the same version.
.DESCRIPTION
Read-only. Does not launch the executable, load the user's profile or change
Windows policy. A matching ZIP establishes file consistency, not publisher trust.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string] $InstallDirectory,
    [Parameter(Mandatory = $true)]
    [string] $ArchivePath
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = Get-Item -LiteralPath $InstallDirectory
if (-not $root.PSIsContainer) { throw 'Select the folder containing XcpNgCenter.Shell.exe.' }
$archive = Get-Item -LiteralPath $ArchivePath
$zip = [IO.Compression.ZipFile]::OpenRead($archive.FullName)
$mismatches = 0
$checked = 0
try {
    if (-not $zip.GetEntry('XcpNgCenter.Shell.exe') -or -not $zip.GetEntry('coreclr.dll')) {
        throw 'Select a self-contained Windows shell ZIP with the application at its root.'
    }
    foreach ($entry in $zip.Entries) {
        # Only inspect executable files and runtime metadata at the package root.
        if ($entry.FullName -notmatch '^[^\\/:]+\.(dll|exe|deps\.json|runtimeconfig\.json)$') { continue }
        $checked++
        $path = Join-Path $root.FullName $entry.FullName
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            Write-Warning "Missing: $($entry.FullName)"
            $mismatches++
            continue
        }
        $source = $entry.Open()
        try { $expected = (Get-FileHash -InputStream $source -Algorithm SHA256).Hash }
        finally { $source.Dispose() }
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $expected) {
            Write-Warning "Changed: $($entry.FullName)"
            $mismatches++
        }
    }
}
finally { $zip.Dispose() }

$exe = Join-Path $root.FullName 'XcpNgCenter.Shell.exe'
if (Test-Path -LiteralPath $exe -PathType Leaf) {
    $signature = Get-AuthenticodeSignature -LiteralPath $exe
    Write-Output "Windows signature: $($signature.Status)"
    if ($signature.SignerCertificate) { Write-Output "Publisher: $($signature.SignerCertificate.Subject)" }
}
if ($mismatches) { throw "$mismatches of $checked files differ from the supplied release." }
Write-Output "All $checked root binaries and runtime metadata files match the supplied ZIP."
