[CmdletBinding()]
param([string] $ToolsDirectory = 'artifacts/tools')

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$version = '3.13'
$expectedHash = 'ba63dffc4410ee89193e1cb5a41989991bd77c61068da17e3156d136b7b0b3d8'
$tools = [IO.Path]::GetFullPath($ToolsDirectory)
New-Item -ItemType Directory -Path $tools -Force | Out-Null
$archivePath = Join-Path $tools ('nsis-' + $version + '.zip')
$verified = (Test-Path -LiteralPath $archivePath) -and (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash -ieq $expectedHash
if (-not $verified) {
    $downloadUrl = "https://prdownloads.sourceforge.net/nsis/nsis-$version.zip?download"
    $session = New-Object Microsoft.PowerShell.Commands.WebRequestSession
    for ($attempt = 0; $attempt -lt 4; $attempt++) {
        Invoke-WebRequest -Uri $downloadUrl -OutFile $archivePath -UseBasicParsing -WebSession $session -TimeoutSec 120
        if ((Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash -ieq $expectedHash) { $verified = $true; break }
        if ((Get-Item -LiteralPath $archivePath).Length -gt 1024 * 1024) { throw 'The NSIS archive failed its pinned SHA-256 check.' }
        # SourceForge sometimes serves an HTML refresh instead of an HTTP redirect.
        $html = [IO.File]::ReadAllText($archivePath)
        $refresh = [regex]::Match($html, '(?i)url=(https://downloads\.sourceforge\.net/[^"<>]+)')
        if (-not $refresh.Success) { throw 'The official NSIS download did not provide its expected redirect.' }
        $downloadUrl = [Net.WebUtility]::HtmlDecode($refresh.Groups[1].Value)
    }
}
if (-not $verified) { throw 'The NSIS compiler download could not be verified.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$destination = Join-Path $tools ('nsis-' + [Guid]::NewGuid().ToString('N'))
[IO.Compression.ZipFile]::ExtractToDirectory($archivePath, $destination)
$compiler = Join-Path $destination "nsis-$version/makensis.exe"
$actualVersion = (& $compiler -VERSION | Out-String).Trim()
if ($LASTEXITCODE -ne 0 -or $actualVersion -cne ('v' + $version)) { throw 'The downloaded NSIS compiler reports an unexpected version.' }
Write-Output $compiler
