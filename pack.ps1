# Packs the last normal build into a zip to unzip into the game folder.
# -WithLoader also puts in BepInEx from tools\bepinex, for a friend. Don't publish that one: BepInEx has its own license.
param([switch]$WithLoader)
$ErrorActionPreference = 'Stop'
$version = [regex]::Match((Get-Content "$PSScriptRoot\src\Plugin.cs" -Raw), 'ModVersion = "([^"]+)"').Groups[1].Value
$name = "CombolandsCoop-$version" + $(if ($WithLoader) { '-for-friend' })
$stage = "$PSScriptRoot\bin\pack-$name"
if (Test-Path $stage) { Remove-Item $stage -Recurse }
New-Item -ItemType Directory -Force "$stage\BepInEx\plugins\CombolandsCoop" | Out-Null
if ($WithLoader) { Copy-Item "$PSScriptRoot\tools\bepinex\*" $stage -Recurse -Force }
Copy-Item "$PSScriptRoot\bin\CombolandsCoop.dll" "$stage\BepInEx\plugins\CombolandsCoop" -Force
$zip = "$PSScriptRoot\$name.zip"
if (Test-Path $zip) { Remove-Item $zip }
# Forward slashes in the names, so that every unzip program makes the folders.
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$out = [IO.Compression.ZipFile]::Open($zip, 'Create')
try {
    Get-ChildItem $stage -Recurse -File -Force | ForEach-Object {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($out, $_.FullName, $_.FullName.Substring($stage.Length + 1).Replace('\', '/')) | Out-Null
    }
}
finally { $out.Dispose() }
$zip
