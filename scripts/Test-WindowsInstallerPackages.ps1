[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string] $PackageDirectory,
    [Parameter(Mandatory = $true)][string] $FixturesDirectory,
    [Parameter(Mandatory = $true)][string] $EvidenceDirectory,
    [switch] $RequireSigned
)

$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) { throw 'Run Windows installer acceptance on Windows.' }
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Machine-wide installer acceptance requires an administrator token. CI runs it on a disposable Windows runner.'
}
$evidence = [IO.Path]::GetFullPath($EvidenceDirectory)
if (Test-Path -LiteralPath $evidence) { throw 'Use a fresh evidence directory.' }
New-Item -ItemType Directory -Path $evidence | Out-Null
$report = [ordered]@{ passed = $false; checks = @() }
$installedProducts = [Collections.Generic.List[string]]::new()

Add-Type @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class XcpNgInstallerRegistry {
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    public static extern uint MsiEnumRelatedProducts(string upgradeCode, uint reserved, uint index, StringBuilder productCode);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern uint ExtractIconEx(string path, int index, out IntPtr large, out IntPtr small, uint count);
    [DllImport("user32.dll")]
    public static extern bool DestroyIcon(IntPtr icon);
}
'@

function Get-InstallerProperty {
    param([string] $Path, [string] $Name)
    if ($Name -notmatch '^[A-Za-z0-9_]+$') { throw 'Invalid installer property name.' }
    $engine = $database = $view = $record = $null
    try {
        $engine = New-Object -ComObject WindowsInstaller.Installer
        $database = $engine.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $engine, @([IO.Path]::GetFullPath($Path), 0))
        $query = 'SELECT `Value` FROM `Property` WHERE `Property` = ''' + $Name + ''''
        $view = $database.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $database, @($query))
        $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null) | Out-Null
        $record = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)
        if (-not $record) { throw ('Missing MSI property ' + $Name) }
        return $record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, @(1))
    }
    finally {
        foreach ($item in @($record, $view, $database, $engine)) {
            if ($null -ne $item -and [Runtime.InteropServices.Marshal]::IsComObject($item)) {
                [Runtime.InteropServices.Marshal]::FinalReleaseComObject($item) | Out-Null
            }
        }
    }
}

function Get-RelatedInstallerProducts {
    param([string] $UpgradeCode)
    for ($index = 0; ; $index++) {
        $buffer = [Text.StringBuilder]::new(39)
        $result = [XcpNgInstallerRegistry]::MsiEnumRelatedProducts($UpgradeCode, 0, $index, $buffer)
        if ($result -eq 259) { break }
        if ($result -ne 0) { throw ('Could not enumerate related installers: ' + $result) }
        $buffer.ToString()
    }
}

function Invoke-InstallerOperation {
    param([string[]] $Arguments, [string] $Label, [int[]] $AllowedCodes = @(0, 3010, 1641))
    $log = Join-Path $evidence ($Label + '.log')
    $process = Start-Process -FilePath (Join-Path $env:SystemRoot 'System32/msiexec.exe') `
        -ArgumentList ($Arguments + @('/qn', '/norestart', '/L*v', ('"' + $log + '"'))) `
        -WindowStyle Hidden -PassThru -Wait
    $process.WaitForExit()
    $exitCode = $process.ExitCode
    if ($exitCode -notin $AllowedCodes) { throw ("Installer operation $Label failed with exit $exitCode. See $log") }
    $report.checks += [ordered]@{ operation = $Label; exitCode = $exitCode }
}

function Assert-InstallerCondition {
    param([bool] $Condition, [string] $Message)
    if (-not $Condition) { throw $Message }
}

function Assert-InstallerSignatures {
    param([string[]] $Paths)
    foreach ($path in $Paths) {
        $signature = Get-AuthenticodeSignature -LiteralPath $path
        Assert-InstallerCondition ($signature.Status -eq 'Valid' -and $null -ne $signature.TimeStamperCertificate) ('Invalid or untimestamped signature on ' + $path)
        $publisher = $signature.SignerCertificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false)
        Assert-InstallerCondition ($publisher -ceq 'Qutzl LLC') ('Unexpected publisher on ' + $path)
        $report.checks += [ordered]@{ file = [IO.Path]::GetFileName($path); signature = 'Valid'; publisher = $publisher; timestamped = $true }
    }
}

try {
    $msis = @(Get-ChildItem -LiteralPath $PackageDirectory -Filter '*.msi' -File)
    $setups = @(Get-ChildItem -LiteralPath $PackageDirectory -Filter '*.exe' -File)
    Assert-InstallerCondition ($msis.Count -eq 1 -and $setups.Count -eq 1) 'Expected one production MSI and one setup EXE.'
    $msi = $msis[0].FullName
    $setup = $setups[0].FullName
    $productCode = Get-InstallerProperty $msi 'ProductCode'
    $upgradeCode = Get-InstallerProperty $msi 'UpgradeCode'
    $version = Get-InstallerProperty $msi 'XCPNGRELEASEVERSION'
    Assert-InstallerCondition (@(Get-RelatedInstallerProducts $upgradeCode).Count -eq 0) 'An existing application installation must not be changed by acceptance tests.'
    if ($RequireSigned) { Assert-InstallerSignatures @($msi, $setup) }

    $profileProbe = Join-Path ([Environment]::GetFolderPath('ApplicationData')) ('XCP-ng/XCP-ng Center Shell/installer-preserve-' + [Guid]::NewGuid().ToString('N') + '.txt')
    New-Item -ItemType Directory -Path (Split-Path -Parent $profileProbe) -Force | Out-Null
    [IO.File]::WriteAllText($profileProbe, 'saved user data must survive')
    $install = Join-Path $evidence 'installed application'
    $installedProducts.Add($productCode)
    Invoke-InstallerOperation @('/i', ('"' + $msi + '"'), ('INSTALLFOLDER="' + $install + '"')) 'production-install'
    $app = Join-Path $install 'XcpNgCenter.Shell.exe'
    Assert-InstallerCondition (Test-Path -LiteralPath $app) 'The MSI did not install the executable.'
    $marker = Get-Content -LiteralPath (Join-Path $install 'XcpNgCenter.Shell.installation.json') -Raw | ConvertFrom-Json
    Assert-InstallerCondition ($marker.packageType -eq 'msi' -and $marker.version -eq $version) 'The installation marker does not match the MSI.'
    $shortcut = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'XCP-NG Center - Unofficial/XCP-NG Center - Unofficial.lnk'
    Assert-InstallerCondition (Test-Path -LiteralPath $shortcut) 'The all-users Start menu shortcut is missing.'
    $shell = $link = $null
    try {
        $shell = New-Object -ComObject WScript.Shell
        $link = $shell.CreateShortcut($shortcut)
        $location = $link.IconLocation
        $separator = $location.LastIndexOf(',')
        Assert-InstallerCondition ($separator -gt 0) 'The shortcut does not specify its icon index.'
        $iconIndex = 0
        Assert-InstallerCondition ([int]::TryParse($location.Substring($separator + 1), [ref]$iconIndex) -and $iconIndex -eq 0) 'The shortcut must select application icon index 0.'
        $iconPath = $location.Substring(0, $separator).Trim('"')
        Assert-InstallerCondition ([IO.Path]::GetExtension($iconPath) -ieq '.exe') 'The advertised shortcut must reference an executable icon resource.'
        Assert-InstallerCondition (Test-Path -LiteralPath $iconPath -PathType Leaf) 'The shortcut icon resource is missing.'
        $large = $small = [IntPtr]::Zero
        try {
            $icons = [XcpNgInstallerRegistry]::ExtractIconEx($iconPath, $iconIndex, [ref]$large, [ref]$small, 1)
            Assert-InstallerCondition ($icons -gt 0 -and $large -ne [IntPtr]::Zero -and $small -ne [IntPtr]::Zero) 'Windows could not extract the Start menu icon.'
        }
        finally {
            if ($large -ne [IntPtr]::Zero) { [XcpNgInstallerRegistry]::DestroyIcon($large) | Out-Null }
            if ($small -ne [IntPtr]::Zero) { [XcpNgInstallerRegistry]::DestroyIcon($small) | Out-Null }
        }
        $report.checks += [ordered]@{ operation = 'start-menu-icon'; valid = $true; name = 'XCP-NG Center - Unofficial' }
    }
    finally {
        foreach ($item in @($link, $shell)) {
            if ($null -ne $item) { [Runtime.InteropServices.Marshal]::FinalReleaseComObject($item) | Out-Null }
        }
    }
    if ($RequireSigned) {
        Assert-InstallerSignatures @('XcpNgCenter.Shell.exe', 'XcpNgCenter.Shell.dll', 'XcpNgCenter.Rfb.dll', 'CommandLib.dll', 'XenCenterLib.dll', 'XenModel.dll', 'XenOvfApi.dll' | ForEach-Object { Join-Path $install $_ })
    }
    python scripts/verify-shell-package.py --installed-directory $install --expected-version $version --rid win-x64 --evidence-directory (Join-Path $evidence 'desktop') --desktop
    if ($LASTEXITCODE -ne 0) { throw 'Installed Windows desktop smoke failed.' }
    python scripts/test_windows_version_console.py --executable $app --expected-version $version --report (Join-Path $evidence 'version-console.json')
    if ($LASTEXITCODE -ne 0) { throw 'Installed Windows interactive version output failed.' }
    $expectedHash = (Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash
    Remove-Item -LiteralPath $app
    Invoke-InstallerOperation @('/fa', $productCode) 'production-repair'
    Assert-InstallerCondition ((Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash -eq $expectedHash) 'Repair did not restore the application.'
    Invoke-InstallerOperation @('/x', $productCode) 'production-uninstall'
    Assert-InstallerCondition (-not (Test-Path -LiteralPath $app)) 'MSI uninstall retained the executable.'
    Assert-InstallerCondition (-not (Test-Path -LiteralPath $shortcut)) 'MSI uninstall retained the shortcut.'

    $setupInstall = Join-Path $evidence 'setup application'
    $process = Start-Process -FilePath $setup -ArgumentList ('/S /D=' + $setupInstall) -WindowStyle Hidden -PassThru -Wait
    $process.WaitForExit()
    Assert-InstallerCondition ($process.ExitCode -in @(0, 3010, 1641)) ('Setup EXE failed with exit ' + $process.ExitCode)
    $cache = Join-Path $env:ProgramW6432 ('Qutzl/XcpNgCenter.Shell/InstallerCache/' + $version + '/installer.msi')
    Assert-InstallerCondition ((Get-FileHash -LiteralPath $cache -Algorithm SHA256).Hash -eq (Get-FileHash -LiteralPath $msi -Algorithm SHA256).Hash) 'The EXE did not retain its exact MSI for repair.'
    $app = Join-Path $setupInstall 'XcpNgCenter.Shell.exe'
    Assert-InstallerCondition (Test-Path -LiteralPath $app) 'The setup EXE did not install the application.'
    Remove-Item -LiteralPath $app
    Invoke-InstallerOperation @('/fa', $productCode) 'setup-cached-repair'
    Assert-InstallerCondition ((Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash -eq $expectedHash) 'Repair from the EXE cache did not restore the app.'
    Invoke-InstallerOperation @('/x', $productCode) 'setup-uninstall'
    Assert-InstallerCondition (-not (Test-Path -LiteralPath $cache)) 'Uninstall retained the cached setup MSI.'
    Assert-InstallerCondition ((Get-Content -LiteralPath $profileProbe -Raw) -ceq 'saved user data must survive') 'User settings were changed by an installer.'

    $old = Join-Path $FixturesDirectory 'fixture-2026.1.1.0.msi'
    $new = Join-Path $FixturesDirectory 'fixture-2026.1.2.0.msi'
    $oldCode = Get-InstallerProperty $old 'ProductCode'
    $newCode = Get-InstallerProperty $new 'ProductCode'
    $fixtureFamily = Get-InstallerProperty $new 'UpgradeCode'
    Assert-InstallerCondition (@(Get-RelatedInstallerProducts $fixtureFamily).Count -eq 0) 'A lifecycle fixture is already installed.'
    $fixtureInstall = Join-Path $evidence 'lifecycle fixture'
    $installedProducts.Add($oldCode)
    $installedProducts.Add($newCode)
    Invoke-InstallerOperation @('/i', ('"' + $old + '"'), ('INSTALLFOLDER="' + $fixtureInstall + '"')) 'fixture-old-install'
    $oldShortcut = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'XCP-ng Center Shell Installer Tests/XCP-ng Center Shell Installer Tests.lnk'
    $newShortcut = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'XCP-NG Center - Unofficial Installer Tests/XCP-NG Center - Unofficial Installer Tests.lnk'
    Assert-InstallerCondition (Test-Path -LiteralPath $oldShortcut) 'The legacy-name fixture shortcut is missing.'
    Invoke-InstallerOperation @('/i', ('"' + $new + '"')) 'fixture-upgrade'
    Assert-InstallerCondition (-not (Test-Path -LiteralPath $oldShortcut)) 'Upgrade retained the old display-name shortcut.'
    Assert-InstallerCondition (Test-Path -LiteralPath $newShortcut) 'Upgrade did not register the new display-name shortcut.'
    Assert-InstallerCondition ((Get-Content -LiteralPath (Join-Path $fixtureInstall 'installer-lifecycle-fixture.txt') -Raw) -ceq 'new') 'Upgrade did not replace the old payload.'
    Assert-InstallerCondition (-not (Test-Path -LiteralPath (Join-Path $fixtureInstall 'installer-obsolete-fixture.txt'))) 'Upgrade retained a removed file.'
    $related = @(Get-RelatedInstallerProducts $fixtureFamily)
    Assert-InstallerCondition ($related.Count -eq 1 -and $related[0] -eq $newCode) 'Upgrade left multiple registered versions.'
    Invoke-InstallerOperation @('/i', ('"' + $old + '"')) 'fixture-reject-downgrade' @(1603, 1638)
    Assert-InstallerCondition ((Get-Content -LiteralPath (Join-Path $fixtureInstall 'installer-lifecycle-fixture.txt') -Raw) -ceq 'new') 'A rejected downgrade changed the installation.'
    Invoke-InstallerOperation @('/x', $newCode) 'fixture-uninstall'
    Assert-InstallerCondition (-not (Test-Path -LiteralPath (Join-Path $fixtureInstall 'installer-lifecycle-fixture.txt'))) 'Fixture uninstall retained an owned file.'
    $report.passed = $true
}
catch {
    $report.error = $_.Exception.Message
    throw
}
finally {
    foreach ($code in $installedProducts) {
        try { Invoke-InstallerOperation @('/x', $code) ('cleanup-' + $code.Trim('{}')) @(0, 1605, 3010, 1641) } catch { Write-Warning $_.Exception.Message }
    }
    if ($profileProbe -and (Test-Path -LiteralPath $profileProbe)) { Remove-Item -LiteralPath $profileProbe }
    [IO.File]::WriteAllText((Join-Path $evidence 'installer-acceptance.json'), ($report | ConvertTo-Json -Depth 10), [Text.UTF8Encoding]::new($false))
}
