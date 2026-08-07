<#
.SYNOPSIS
    Arranges the downloaded plugin files into the folder structure the project expects.

.DESCRIPTION
    The files were delivered as a flat list, but the .csproj expects them in
    subfolders. This script builds the folders and moves each file into place.

    Run it from inside the folder containing all the downloaded files.

.EXAMPLE
    cd "$env:USERPROFILE\Downloads\XboxOwnershipFilter"
    powershell -ExecutionPolicy Bypass -File .\Setup-Project.ps1
#>

$ErrorActionPreference = 'Stop'

# Destination subfolder for each file. Anything not listed stays at the root.
$layout = @{
    'AssemblyInfo.cs'            = 'Properties'
    'en_US.xaml'                 = 'Localization'
    'FilterAction.cs'            = 'Models'
    'ManagedState.cs'            = 'Models'
    'IOwnershipSource.cs'        = 'Services'
    'ManualOwnershipSource.cs'   = 'Services'
    'OwnershipStore.cs'          = 'Services'
    'LibraryFilterService.cs'    = 'Services'
    'FilterSettings.cs'          = 'Settings'
    'FilterSettingsViewModel.cs' = 'Settings'
    'FilterSettingsView.xaml'    = 'Settings'
    'FilterSettingsView.xaml.cs' = 'Settings'
    'ManagerViewModel.cs'        = 'ViewModels'
    'ManagerView.xaml'           = 'Views'
    'ManagerView.xaml.cs'        = 'Views'
}

# Files that must end up at the project root.
$rootFiles = @(
    'XboxOwnershipFilter.csproj',
    'XboxOwnershipFilter.sln',
    'XboxOwnershipFilterPlugin.cs',
    'App.xaml',
    'extension.yaml',
    'icon.png',
    'SECURITY.md'
)

Write-Host "Working in: $(Get-Location)" -ForegroundColor Cyan
Write-Host ''

foreach ($folder in ($layout.Values | Select-Object -Unique)) {
    if (-not (Test-Path $folder)) {
        New-Item -ItemType Directory -Path $folder | Out-Null
        Write-Host "  created  $folder\" -ForegroundColor DarkGray
    }
}

$moved = 0
$missing = @()

foreach ($file in $layout.Keys) {
    $target = Join-Path $layout[$file] $file

    if (Test-Path $target) {
        Write-Host "  ok       $target" -ForegroundColor DarkGray
        continue
    }

    if (Test-Path $file) {
        Move-Item -Path $file -Destination $target -Force
        Write-Host "  moved    $file -> $target" -ForegroundColor Green
        $moved++
    }
    else {
        $missing += $file
    }
}

foreach ($file in $rootFiles) {
    if (-not (Test-Path $file)) {
        $missing += $file
    }
}

Write-Host ''
Write-Host "Moved $moved file(s)." -ForegroundColor Cyan

if ($missing.Count -gt 0) {
    Write-Host ''
    Write-Host 'MISSING the following file(s):' -ForegroundColor Yellow
    $missing | ForEach-Object { Write-Host "  $_" -ForegroundColor Yellow }
    Write-Host ''
    Write-Host 'Download them into this folder and run this script again.' -ForegroundColor Yellow
    exit 1
}

Write-Host ''
Write-Host 'Layout is complete. Next: open XboxOwnershipFilter.sln in Visual Studio.' -ForegroundColor Green
