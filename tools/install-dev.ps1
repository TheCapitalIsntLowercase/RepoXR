# Installs the current build into a Gale (BepInEx) profile, in the same layout as the Thunderstore package:
#   patchers\<Folder>\RepoXR\  RepoXR.Preload.dll + RuntimeDeps\ (natives + subsystem manifest)
#   plugins\<Folder>\RepoXR\   RepoXR.dll + RuntimeDeps\ (managed XR) + repoxrassets + Addressables\
# Whatever was installed under <Folder> is moved to ..\backup\<Folder>-<timestamp> first.
param(
    [string]$Profile = "$env:APPDATA\com.kesomannen.gale\repo\profiles\a",
    [string]$Folder = "DaXcess-RepoXR",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$repo = Resolve-Path (Join-Path $PSScriptRoot "..")
$bin = Join-Path $repo "bin\$Configuration\netstandard2.1"
$assets = Join-Path $repo "assets-out"

foreach ($required in "$bin\RepoXR.dll", "$bin\RepoXR.Preload.dll", "$assets\repoxrassets") {
    if (-not (Test-Path $required)) { throw "Missing $required (run tools\build-assets.ps1 and dotnet build first)" }
}

$patcher = Join-Path $Profile "BepInEx\patchers\$Folder\RepoXR"
$plugin = Join-Path $Profile "BepInEx\plugins\$Folder\RepoXR"

# Back up outside BepInEx, so BepInEx never loads the old copy
$backup = Join-Path $repo "..\backup\$Folder-$(Get-Date -Format yyyyMMdd-HHmmss)"
foreach ($dir in (Split-Path $patcher), (Split-Path $plugin)) {
    if (Test-Path $dir) {
        $kind = Split-Path (Split-Path $dir) -Leaf
        New-Item -ItemType Directory -Force (Join-Path $backup $kind) | Out-Null
        Move-Item $dir (Join-Path $backup $kind)
    }
}

New-Item -ItemType Directory -Force "$patcher\RuntimeDeps", "$plugin\RuntimeDeps" | Out-Null

Copy-Item "$bin\RepoXR.Preload.dll" $patcher
Copy-Item "$assets\RuntimeDeps\UnityOpenXR.dll", "$assets\RuntimeDeps\openxr_loader.dll", "$assets\RuntimeDeps\UnitySubsystemsManifest.json" "$patcher\RuntimeDeps"

Copy-Item "$bin\RepoXR.dll" $plugin
Copy-Item "$assets\repoxrassets" $plugin
Copy-Item "$assets\Addressables" $plugin -Recurse
Copy-Item "$assets\RuntimeDeps\Unity.XR.*.dll" "$plugin\RuntimeDeps"

Write-Host "Installed into $Profile"
if (Test-Path $backup) { Write-Host "Previous install moved to $(Resolve-Path $backup)" }
