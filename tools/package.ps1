# Builds the Thunderstore package (same file layout as tools\install-dev.ps1) into ..\release\<name>-<version>.zip
#   manifest.json, icon.png, README.md (thunderstore\), CHANGELOG.md, LICENSE, CREDITS.md
#   BepInEx\patchers\RepoXR\  RepoXR.Preload.dll + RuntimeDeps\ (natives + subsystem manifest)
#   BepInEx\plugins\RepoXR\   RepoXR.dll + RepoXR.pdb + RuntimeDeps\ (managed XR) + repoxrassets + Addressables\
$ErrorActionPreference = "Stop"
$repo = Resolve-Path (Join-Path $PSScriptRoot "..")
$bin = Join-Path $repo "bin\Release\netstandard2.1"
$assets = Join-Path $repo "assets-out"
$meta = Join-Path $repo "thunderstore"

dotnet build $repo -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed" }

$manifest = Get-Content "$meta\manifest.json" -Raw | ConvertFrom-Json
$version = (Select-String -Path "$repo\Source\Plugin.cs" -Pattern 'PLUGIN_VERSION = "([^"]+)"').Matches[0].Groups[1].Value
if ($manifest.version_number -ne $version) { throw "manifest.json is $($manifest.version_number) but Plugin.cs is $version" }

$stage = Join-Path $meta "build"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
$patcher = Join-Path $stage "BepInEx\patchers\RepoXR"
$plugin = Join-Path $stage "BepInEx\plugins\RepoXR"
New-Item -ItemType Directory -Force "$patcher\RuntimeDeps", "$plugin\RuntimeDeps" | Out-Null

Copy-Item "$meta\manifest.json", "$meta\icon.png", "$meta\README.md" $stage
Copy-Item "$repo\CHANGELOG.md", "$repo\LICENSE", "$repo\CREDITS.md" $stage

Copy-Item "$bin\RepoXR.Preload.dll" $patcher
Copy-Item "$assets\RuntimeDeps\UnityOpenXR.dll", "$assets\RuntimeDeps\openxr_loader.dll", "$assets\RuntimeDeps\UnitySubsystemsManifest.json" "$patcher\RuntimeDeps"

Copy-Item "$bin\RepoXR.dll", "$bin\RepoXR.pdb" $plugin
Copy-Item "$assets\repoxrassets" $plugin
Copy-Item "$assets\Addressables" $plugin -Recurse
Get-ChildItem "$assets\RuntimeDeps\*.dll" -Exclude "UnityOpenXR.dll", "openxr_loader.dll" | Copy-Item -Destination "$plugin\RuntimeDeps"

$out = Join-Path $repo "..\release"
New-Item -ItemType Directory -Force $out | Out-Null
$zip = Join-Path (Resolve-Path $out) "$($manifest.name)-$version.zip"
if (Test-Path $zip) { Remove-Item $zip }
# Thunderstore wants forward slashes in zip entries; Compress-Archive on Windows PowerShell 5.1 writes backslashes
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::Open($zip, "Create")
try {
    Get-ChildItem $stage -Recurse -File | ForEach-Object {
        $entry = $_.FullName.Substring($stage.Length + 1).Replace('\', '/')
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $_.FullName, $entry) | Out-Null
    }
}
finally { $archive.Dispose() }

Write-Host "Package: $zip"
