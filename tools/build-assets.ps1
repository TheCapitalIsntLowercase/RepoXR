# Builds RepoXR's Unity side (asset bundle, Addressables, Unity 6 XR runtime) from a RepoXR-Unity checkout
# and stages it for the plugin build:
#   assets-out\       repoxrassets, Addressables\, RuntimeDeps\  (packaged next to RepoXR.dll)
#   deps\             managed XR assemblies the plugin compiles against
param(
    [string]$UnityProject = (Join-Path $PSScriptRoot "..\..\RepoXR-Unity"),
    [string]$UnityVersion = "6000.3.28f1",
    [string]$Unity = "C:\Program Files\Unity\Hub\Editor\$UnityVersion\Editor\Unity.exe"
)

$ErrorActionPreference = "Stop"
$repo = Resolve-Path (Join-Path $PSScriptRoot "..")
$out = Join-Path $repo "assets-out"
$log = Join-Path $repo "assets-build.log"

if (-not (Test-Path $Unity)) { throw "Unity $UnityVersion not found at $Unity (install it through Unity Hub)" }
$UnityProject = Resolve-Path $UnityProject

Write-Host "Building $UnityProject with Unity $UnityVersion (log: $log)"
$p = Start-Process -FilePath $Unity -Wait -PassThru -NoNewWindow -ArgumentList @(
    "-batchmode", "-quit", "-projectPath", "`"$UnityProject`"",
    "-executeMethod", "RepoXR.Editor.BuildRepoXR.BuildAll",
    "-repoxrOut", "`"$out`"", "-logFile", "`"$log`"")

if ($p.ExitCode -ne 0) {
    Select-String -Path $log -Pattern "error|Exception" | Select-Object -Last 15 | ForEach-Object { $_.Line }
    throw "Unity build failed (exit $($p.ExitCode)), see $log"
}

$deps = Join-Path $repo "deps"
New-Item -ItemType Directory -Force $deps | Out-Null
Copy-Item (Join-Path $out "RuntimeDeps\*.dll") $deps -Exclude "UnityOpenXR.dll", "openxr_loader.dll" -Force

Write-Host "Staged:"
Get-ChildItem $out -Recurse -File | ForEach-Object { "  " + $_.FullName.Substring($out.Length + 1) }
