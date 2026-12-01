<#
.SYNOPSIS
    Installs or uninstalls NeuralTask for the current user (no administrator privileges required).
.DESCRIPTION
    Downloads the latest release archive from GitHub Releases (or installs from a local -SourceDir),
    extracts it to %LOCALAPPDATA%\NeuralTask\App, creates a Start Menu shortcut, and registers
    a clean per-user entry in Windows Installed Apps (Add/Remove Programs).
.EXAMPLE
    .\install.ps1
.EXAMPLE
    .\install.ps1 -DesktopShortcut
.EXAMPLE
    .\install.ps1 -SourceDir .\artifacts\win-x64
.EXAMPLE
    .\install.ps1 -Uninstall
#>
[CmdletBinding()]
param(
    [string]$SourceDir,
    [switch]$DesktopShortcut,
    [switch]$Uninstall
)

$ErrorActionPreference = 'Stop'

$AppName = 'NeuralTask'
$Repo = 'PrithviWH/neural-task'
$InstallRoot = Join-Path $env:LOCALAPPDATA 'NeuralTask\App'
$ExePath = Join-Path $InstallRoot 'NeuralTask.App.exe'
$StartMenuShortcut = Join-Path ([Environment]::GetFolderPath('Programs')) "$AppName.lnk"
$DesktopShortcutPath = Join-Path ([Environment]::GetFolderPath('Desktop')) "$AppName.lnk"
$UninstallRegPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$AppName"

function New-Shortcut {
    param([string]$ShortcutPath, [string]$TargetPath, [string]$WorkingDir, [string]$Description)
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($ShortcutPath)
    $shortcut.TargetPath = $TargetPath
    $shortcut.WorkingDirectory = $WorkingDir
    $shortcut.Description = $Description
    $shortcut.Save()
}

if ($Uninstall) {
    Write-Host "Uninstalling $AppName..." -ForegroundColor Cyan
    Get-Process -Name 'NeuralTask.App' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 300

    if (Test-Path $StartMenuShortcut) { Remove-Item $StartMenuShortcut -Force }
    if (Test-Path $DesktopShortcutPath) { Remove-Item $DesktopShortcutPath -Force }
    if (Test-Path $UninstallRegPath) { Remove-Item $UninstallRegPath -Recurse -Force }
    if (Test-Path $InstallRoot) { Remove-Item $InstallRoot -Recurse -Force }

    Write-Host "$AppName has been uninstalled." -ForegroundColor Green
    exit 0
}

Write-Host "Installing $AppName..." -ForegroundColor Cyan
Get-Process -Name 'NeuralTask.App' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 300

New-Item -ItemType Directory -Force -Path $InstallRoot | Out-Null
$InstalledVersion = '0.3.0'

if ($SourceDir) {
    if (-not (Test-Path (Join-Path $SourceDir 'NeuralTask.App.exe'))) {
        throw "NeuralTask.App.exe not found in '$SourceDir'."
    }
    Write-Host "Copying files from '$SourceDir'..."
    Copy-Item -Path (Join-Path $SourceDir '*') -Destination $InstallRoot -Recurse -Force
}
else {
    $LocalRelease = Join-Path $PSScriptRoot 'src\NeuralTask.App\bin\Release\net8.0-windows\NeuralTask.App.exe'
    $ApiUrl = "https://api.github.com/repos/$Repo/releases/latest"
    $TempZip = Join-Path $env:TEMP "NeuralTask-install-$([Guid]::NewGuid().ToString('N')).zip"

    try {
        Write-Host "Fetching latest release metadata from GitHub ($Repo)..."
        $release = Invoke-RestMethod -Uri $ApiUrl -Headers @{ 'User-Agent' = 'NeuralTask-Installer' }
        $asset = $release.assets | Where-Object { $_.name -like '*win-x64*.zip' } | Select-Object -First 1
        if (-not $asset) {
            throw "No win-x64 release archive found in latest GitHub Release."
        }

        $InstalledVersion = $release.tag_name.TrimStart('v')
        Write-Host "Downloading $($asset.name) ($($release.tag_name))..."
        Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $TempZip -UseBasicParsing

        Write-Host "Extracting to '$InstallRoot'..."
        Expand-Archive -Path $TempZip -DestinationPath $InstallRoot -Force
    }
    catch {
        if (Test-Path $LocalRelease) {
            Write-Warning "GitHub download unavailable ($($_.Exception.Message)). Falling back to local Release build."
            $localDir = Split-Path $LocalRelease -Parent
            Copy-Item -Path (Join-Path $localDir '*') -Destination $InstallRoot -Recurse -Force
        }
        else {
            throw
        }
    }
    finally {
        if (Test-Path $TempZip) { Remove-Item $TempZip -Force -ErrorAction SilentlyContinue }
    }
}

if (-not (Test-Path $ExePath)) {
    throw "Installation failed: '$ExePath' was not found after extraction."
}

New-Shortcut -ShortcutPath $StartMenuShortcut -TargetPath $ExePath -WorkingDir $InstallRoot -Description 'NeuralTask System Telemetry HUD'
if ($DesktopShortcut) {
    New-Shortcut -ShortcutPath $DesktopShortcutPath -TargetPath $ExePath -WorkingDir $InstallRoot -Description 'NeuralTask System Telemetry HUD'
}

# Register per-user Add/Remove Programs entry
New-Item -Path $UninstallRegPath -Force | Out-Null
Set-ItemProperty -Path $UninstallRegPath -Name 'DisplayName' -Value $AppName
Set-ItemProperty -Path $UninstallRegPath -Name 'DisplayVersion' -Value $InstalledVersion
Set-ItemProperty -Path $UninstallRegPath -Name 'Publisher' -Value 'NeuralTask Contributors'
Set-ItemProperty -Path $UninstallRegPath -Name 'InstallLocation' -Value $InstallRoot
Set-ItemProperty -Path $UninstallRegPath -Name 'DisplayIcon' -Value $ExePath
Set-ItemProperty -Path $UninstallRegPath -Name 'UninstallString' -Value "powershell.exe -NoProfile -ExecutionPolicy Bypass -Command `"& ([scriptblock]::Create((irm https://raw.githubusercontent.com/$Repo/main/install.ps1))) -Uninstall`""
Set-ItemProperty -Path $UninstallRegPath -Name 'NoModify' -Value 1 -Type DWord
Set-ItemProperty -Path $UninstallRegPath -Name 'NoRepair' -Value 1 -Type DWord

Write-Host ""
Write-Host "$AppName v$InstalledVersion installed successfully!" -ForegroundColor Green
Write-Host "  Location : $InstallRoot"
Write-Host "  Shortcut : $StartMenuShortcut"
Write-Host "  Launch   : Start Menu -> $AppName"
