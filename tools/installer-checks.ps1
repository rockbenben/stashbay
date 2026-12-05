#Requires -Version 7.0
<#
.SYNOPSIS
    StashBay 安装程序验收脚本：验证全新安装、跨版本升级、完整卸载与用户文件保留。

.DESCRIPTION
    针对 Inno Setup 生成的 StashBay-<version>-setup.exe 安装包执行自动化集成验证：
      · 全新静默安装到沙箱目录
      · 跨版本（从基线版本到当前版本）升级安装
      · 验证用户在安装目录自建的文件（如 user-notes.txt）在卸载或升级时不被误删
      · 验证程序自身文件与快捷方式在卸载后彻底清理
    所有验证均在隔离目录运行，不污染真实系统。

    用法示例：
      pwsh tools/installer-checks.ps1 -Compiler "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" `
          -CurrentPackages artifacts -BaselineRepository 'C:\build\previous\source' -BaselinePackages 'C:\build\previous\packages'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Compiler,
    [Parameter(Mandatory)][string]$CurrentPackages,
    [Parameter(Mandatory)][string]$BaselineRepository,
    [Parameter(Mandatory)][string]$BaselinePackages,
    [string]$Out = (Join-Path ([IO.Path]::GetTempPath()) ('stashbay-installer-' + [guid]::NewGuid().ToString('N')))
)
$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
$outRoot = [IO.Path]::GetFullPath($Out)
if (Test-Path -LiteralPath $outRoot) { throw "Use a fresh validation directory: $outRoot" }
New-Item -ItemType Directory $outRoot | Out-Null
$testId = [guid]::NewGuid().ToString()
$testName = 'StashBay Validation ' + $testId

function Build-TestInstaller([string]$sourceRoot, [string]$packages, [string]$version) {
    $text = Get-Content -LiteralPath (Join-Path $sourceRoot 'tools/installer/FileStash.iss') -Raw
    # Isolate application identity and OS-facing paths. File installation and
    # uninstall rules stay exactly as declared by the corresponding source.
    $text = $text -replace '(?m)^AppId=.*$', ('AppId={{' + $testId + '}')
    $text = $text.Replace('#define AppName "StashBay"', ('#define AppName "' + $testName + '"'))
    $text = $text.Replace('..\..\artifacts', [IO.Path]::GetFullPath($packages))
    $text = $text.Replace('..\..\src\FileStash.App\Resources\app.ico', (Join-Path $sourceRoot 'src/FileStash.App/Resources/app.ico'))
    $text = $text.Replace('lang\ChineseSimplified.isl', (Join-Path $sourceRoot 'tools/installer/lang/ChineseSimplified.isl'))
    $text = $text.Replace('Source: "installed.mode"', ('Source: "' + (Join-Path $sourceRoot 'tools/installer/installed.mode') + '"'))
    foreach ($include in 'setup-x64.isi', 'per-user-uninstall.isi') {
        $text = $text.Replace(('#include "' + $include + '"'), ('#include "' + (Join-Path $sourceRoot "tools/installer/$include") + '"'))
    }
    $text = $text.Replace('{userappdata}', (Join-Path $outRoot 'roaming'))
    $text = $text.Replace('{group}', (Join-Path $outRoot 'shortcuts'))
    $text = $text.Replace('{autodesktop}', (Join-Path $outRoot 'desktop'))
    $script = Join-Path $outRoot "$version.iss"
    $text | Set-Content -LiteralPath $script -Encoding utf8
    & $Compiler "/DAppVersion=$version" "/O$outRoot" $script | Set-Content -LiteralPath (Join-Path $outRoot "$version-compile.log")
    if ($LASTEXITCODE) { throw "Installer compilation failed: $version" }
    return Join-Path $outRoot "StashBay-$version-setup.exe"
}

function Run-TestProcess([string]$exe, [string[]]$arguments) {
    $start = [Diagnostics.ProcessStartInfo]::new($exe)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $start.Environment['STASHBAY_HOME'] = Join-Path $outRoot 'data'
    $start.Environment['STASHBAY_NO_SHELL_INTEGRATION'] = '1'
    foreach ($argument in $arguments) { $start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($start)
    if (-not $process.WaitForExit(90000)) { $process.Kill(); throw 'Installer validation timed out' }
    if ($process.ExitCode) { throw "Validation process failed: $($process.ExitCode)" }
    $process.Dispose()
}

$legacy = Build-TestInstaller ([IO.Path]::GetFullPath($BaselineRepository)) $BaselinePackages '1.0.0'
$current = Build-TestInstaller $repository $CurrentPackages '1.0.1'
$expectedApplicationVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo(
    (Join-Path ([IO.Path]::GetFullPath($CurrentPackages)) 'publish-x64/StashBay.exe')).ProductVersion
if (-not $expectedApplicationVersion) { throw 'Current application has no product version' }
if (([Diagnostics.FileVersionInfo]::GetVersionInfo($current).ProductVersion).Trim() -ne '1.0.1') {
    throw 'Current installer has an unexpected upgrade version'
}
$results = @()
foreach ($scenario in 'fresh', 'upgrade', 'missing-app') {
    $install = Join-Path $outRoot $scenario
    $first = if ($scenario -eq 'upgrade') { $legacy } else { $current }
    $arguments = @('/CURRENTUSER', '/SP-', '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/NOICONS', '/TASKS=', "/DIR=$install")
    Run-TestProcess $first ($arguments + "/LOG=$outRoot/$scenario-first.log")
    # A clean install writes no files to the legacy framework-dependent directory.
    New-Item -ItemType Directory -Force -Path "$install-needs-dotnet10" | Out-Null
    $sentinels = @((Join-Path $install 'user-notes.txt'), (Join-Path "$install-needs-dotnet10" 'user-notes.txt'), (Join-Path $outRoot "$scenario-neighbor.txt"))
    foreach ($name in 'StashBay', 'FileStash') {
        $settings = New-Item -ItemType Directory -Path (Join-Path $outRoot "roaming/$name") -Force
        $sentinels += Join-Path $settings.FullName 'settings.json'
    }
    foreach ($file in $sentinels) { [IO.File]::WriteAllText($file, 'User-owned content must survive') }
    if ($scenario -eq 'upgrade') { Run-TestProcess $current ($arguments + "/LOG=$outRoot/$scenario-update.log") }
    if (Test-Path -LiteralPath (Join-Path "$install-needs-dotnet10" 'e_sqlite3.dll')) {
        throw "External SQLite DLL remained after $scenario installation"
    }
    $version = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $install 'StashBay.exe')).ProductVersion
    if ($version -ne $expectedApplicationVersion) { throw "Unexpected installed version: $version" }
    if ($scenario -eq 'missing-app') { Remove-Item -LiteralPath (Join-Path $install 'StashBay.exe') }
    $registration = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{$testId}_is1"
    $entry = Get-ItemProperty -LiteralPath $registration
    $uninstaller = $entry.UninstallString.Trim('"')
    if ((Get-Item -LiteralPath (Split-Path -Parent $uninstaller)).FullName -ne (Get-Item -LiteralPath $install).FullName) {
        throw "Unexpected uninstall directory: $uninstaller"
    }
    Run-TestProcess $uninstaller @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=$outRoot/$scenario-uninstall.log")
    if (Test-Path -LiteralPath $registration) { throw "Uninstall registration remains: $scenario" }
    $preserved = @($sentinels | Where-Object { (Test-Path -LiteralPath $_) -and [IO.File]::ReadAllText($_) -eq 'User-owned content must survive' }).Count
    # Inno's final helper deletes its own temporary/uninstall files after the
    # parent process exits. Bound the wait rather than treating that as residue.
    $cleanupDeadline = [DateTime]::UtcNow.AddSeconds(10)
    do {
        $remainingOwnedFiles = @(Get-ChildItem -LiteralPath $install,"$install-needs-dotnet10" -Recurse -File -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -notin $sentinels })
        if ($remainingOwnedFiles.Count) { Start-Sleep -Milliseconds 100 }
    } while ($remainingOwnedFiles.Count -and [DateTime]::UtcNow -lt $cleanupDeadline)
    $programRemoved = $remainingOwnedFiles.Count -eq 0
    $results += [pscustomobject]@{ scenario=$scenario; version=$version; preserved=$preserved; expected=$sentinels.Count; programRemoved=$programRemoved; remainingOwnedFiles=$remainingOwnedFiles.Count }
    $results | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $outRoot 'results.json') -Encoding utf8
    if ($preserved -ne $sentinels.Count -or -not $programRemoved) { throw "Uninstall ownership failure: $scenario (preserved=$preserved)" }
    Write-Host "PASS $scenario installation/uninstallation"
}
Write-Host "Results: $outRoot"
