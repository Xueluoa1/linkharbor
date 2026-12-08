param([Parameter(Mandatory=$true)][string]$Backend, [string]$PreviousBackend, [switch]$Isolated)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$output = Join-Path $root ('test-output/installer-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $output | Out-Null
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$sources = @('tests/InstallerTests.cs','packaging/Setup.cs','src/Theme.cs','src/AssemblyInfo.cs') | ForEach-Object { Join-Path $root $_ }
# Exercise the same payload and installer logic without touching a user's installed shortcuts or registration.
function New-IsolatedBackend([string]$path,[string]$name) {
    $stage = Join-Path (Split-Path (Resolve-Path -LiteralPath $path).Path) 'stage'
    $version = (Get-Item -LiteralPath (Join-Path $stage '拾链下载器.exe')).VersionInfo.ProductVersion
    $dest = Join-Path $output $name
    New-Item -ItemType Directory -Path $dest | Out-Null
    & (Join-Path $root 'build/inno/ISCC.exe') /Q /DIsolatedInstallTest "/DAppVersion=$version" "/DStageDir=$stage" "/DOutputDir=$dest" (Join-Path $root 'packaging/installer.iss') | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Isolated installer compilation failed.' }
    return (Join-Path $dest 'LinkHarbor-Backend.exe')
}
$defines = @()
if ($Isolated) {
    $defines = @('/define:ISOLATED_INSTALL_TEST')
    $Backend = New-IsolatedBackend $Backend 'current'
    if ($PreviousBackend) { $PreviousBackend = New-IsolatedBackend $PreviousBackend 'previous' }
}
$testExe = Join-Path $output 'InstallerTests.exe'
$background = Join-Path $root 'src/workspace-background.png'
& $compiler @defines /nologo /target:exe /main:InstallerTests /platform:x64 /optimize+ /codepage:65001 /r:System.Windows.Forms.dll /r:System.Drawing.dll "/resource:$Backend,backend" "/resource:$background,LinkHarbor.WorkspaceBackground" "/out:$testExe" $sources
if ($LASTEXITCODE -ne 0) { throw 'Installer tests compile failed.' }
$testArgs = @($output)
if ($PreviousBackend) { $testArgs += (Resolve-Path -LiteralPath $PreviousBackend).Path }
& $testExe @testArgs
if ($LASTEXITCODE -ne 0) { throw "Installer tests failed; inspect $output" }
Write-Output "Installer validation: $output"
