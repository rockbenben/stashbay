#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Installer,
    [Parameter(Mandatory)][string]$ExpectedHash
)
$ErrorActionPreference = 'Stop'
function Initialize-SmokeProfile([Security.Principal.WindowsIdentity]$Identity) {
    # Start-Process -Credential -LoadUserProfile can still inherit the runner
    # environment. Build a fresh environment for the actual loaded token.
    Add-Type -TypeDefinition @"
using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

public static class StashBayLoadedProfileEnvironment
{
    [DllImport("userenv.dll", SetLastError = true)]
    static extern bool CreateEnvironmentBlock(out IntPtr block, SafeAccessTokenHandle token, bool inherit);

    [DllImport("userenv.dll")]
    static extern bool DestroyEnvironmentBlock(IntPtr block);

    public static Dictionary<string, string> Read(SafeAccessTokenHandle token)
    {
        if (!CreateEnvironmentBlock(out IntPtr block, token, false))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (IntPtr p = block;;)
            {
                string entry = Marshal.PtrToStringUni(p);
                if (String.IsNullOrEmpty(entry)) break;
                int equals = entry.IndexOf('=');
                if (equals > 0) result[entry.Substring(0, equals)] = entry.Substring(equals + 1);
                p = IntPtr.Add(p, (entry.Length + 1) * 2);
            }
            return result;
        }
        finally { DestroyEnvironmentBlock(block); }
    }
}
"@
    $profileEnvironment = [StashBayLoadedProfileEnvironment]::Read($Identity.AccessToken)
    $profileKey = "HKLM:/SOFTWARE/Microsoft/Windows NT/CurrentVersion/ProfileList/$($Identity.User.Value)"
    $registeredProfile = (Get-ItemProperty -LiteralPath $profileKey -Name ProfileImagePath).ProfileImagePath
    $registeredProfile = [IO.Path]::GetFullPath([Environment]::ExpandEnvironmentVariables($registeredProfile)).TrimEnd('\')
    if (!$profileEnvironment.ContainsKey('USERPROFILE') -or
        ![IO.Path]::IsPathFullyQualified($profileEnvironment['USERPROFILE']) -or
        [IO.Path]::GetFullPath($profileEnvironment['USERPROFILE']).TrimEnd('\') -ine $registeredProfile) {
        throw 'Fresh user environment does not match the loaded standard-user profile'
    }
    foreach ($key in 'APPDATA', 'LOCALAPPDATA') {
        if (!$profileEnvironment.ContainsKey($key) -or ![IO.Path]::IsPathFullyQualified($profileEnvironment[$key]) -or
            ![IO.Path]::GetFullPath($profileEnvironment[$key]).StartsWith($registeredProfile + '\', [StringComparison]::OrdinalIgnoreCase)) {
            throw "Fresh user environment has an invalid $key path"
        }
    }
    foreach ($key in 'USERPROFILE', 'APPDATA', 'LOCALAPPDATA', 'HOMEDRIVE', 'HOMEPATH', 'USERNAME', 'USERDOMAIN') {
        [Environment]::SetEnvironmentVariable($key, $profileEnvironment[$key], 'Process')
    }
    $env:TEMP = Join-Path $profileEnvironment['LOCALAPPDATA'] 'Temp'
    $env:TMP = $env:TEMP
    return $profileEnvironment
}

# Run in a fresh standard-user profile. The real installer uses HKCU and the Start menu.
$tokenIdentity = [Security.Principal.WindowsIdentity]::GetCurrent()
$identity = [Security.Principal.WindowsPrincipal]::new($tokenIdentity)
if ($identity.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run installer smoke as a standard user.'
}
$profileEnvironment = Initialize-SmokeProfile $tokenIdentity
[IO.Directory]::CreateDirectory($env:TEMP) | Out-Null
$root = [IO.Directory]::CreateTempSubdirectory('StashBay installer smoke ').FullName
$install = Join-Path $root 'Installed 测试'
$settings = Join-Path $profileEnvironment['APPDATA'] 'StashBay'
$sentinel = Join-Path $settings 'settings.json'
New-Item -ItemType Directory -Path $settings -Force | Out-Null
New-Item -ItemType File -Path $sentinel -Value '{}' -ErrorAction Stop | Out-Null

$flags = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART'
$setup = Start-Process $Installer -ArgumentList "$flags /SP- /DIR=`"$install`"" -WindowStyle Hidden -Wait -PassThru
if ($setup.ExitCode) { throw "Installer exited $($setup.ExitCode)" }
$exe = Join-Path $install 'StashBay.exe'
if ((Get-FileHash -LiteralPath $exe).Hash -ne $ExpectedHash) { throw 'Installed executable differs from the published x64 build' }
# Start-Process -Credential uses a fresh profile without its own interactive Explorer tray.
& "$PSScriptRoot/test-release-smoke.ps1" -Executable $exe -NoShellTray

$registrations = @(Get-ItemProperty 'HKCU:/Software/Microsoft/Windows/CurrentVersion/Uninstall/*' |
    Where-Object { $_.InstallLocation -and $_.InstallLocation.TrimEnd('\') -eq $install })
if ($registrations.Count -ne 1) { throw 'Expected one uninstall registration for the installed directory' }
$entry = $registrations[0]
$uninstaller = $entry.UninstallString.Trim('"')
if ((Split-Path -Parent $uninstaller) -ne $install) { throw 'Registered uninstaller points outside the install directory' }
$uninstall = Start-Process $uninstaller -ArgumentList $flags -WindowStyle Hidden -Wait -PassThru
if ($uninstall.ExitCode -or (Test-Path -LiteralPath $entry.PSPath) -or (Test-Path -LiteralPath $exe) -or (Get-Content -LiteralPath $sentinel -Raw) -cne '{}') {
    throw 'Uninstall failed or did not preserve settings'
}
