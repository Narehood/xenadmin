# Limit the publisher identity to the apphost and assemblies built by this repo.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string] $PublishDirectory,
    [switch] $Verify
)

$ErrorActionPreference = 'Stop'
$publisher = $null
foreach ($name in 'XcpNgCenter.Shell.exe', 'XcpNgCenter.Shell.dll', 'XcpNgCenter.Rfb.dll',
                  'CommandLib.dll', 'XenCenterLib.dll', 'XenModel.dll', 'XenOvfApi.dll') {
    $file = Get-Item -LiteralPath (Join-Path $PublishDirectory $name)
    if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Expected a regular file for signing: $name"
    }
    if ($Verify) {
        $signature = Get-AuthenticodeSignature -LiteralPath $file.FullName
        if ($signature.Status -ne 'Valid' -or $signature.SignatureType -ne 'Authenticode' -or
                -not $signature.TimeStamperCertificate -or -not $signature.SignerCertificate) {
            throw "Missing, invalid or untimestamped Authenticode signature on $name ($($signature.Status))."
        }
        if ($publisher -and $signature.SignerCertificate.Subject -cne $publisher) {
            throw "Inconsistent Windows publisher on $name."
        }
        $publisher = $signature.SignerCertificate.Subject
    }
    $file.FullName
}
