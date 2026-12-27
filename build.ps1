# Builds the mod and copies it into the game. Close the game first.
param([switch]$SelfTest, [switch]$NoInstall, [string]$Game)
$ErrorActionPreference = 'Stop'
if (-not $Game -and (Test-Path "$PSScriptRoot\game-path.txt")) { $Game = (Get-Content "$PSScriptRoot\game-path.txt" -Raw).Trim() }
if (-not $Game) { throw 'Say where the game is with -Game, or put its folder in game-path.txt.' }
# A copy of the .NET SDK in tools\dotnet comes first, then the installed one.
$dotnet = Join-Path $PSScriptRoot 'tools\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = (Get-Command dotnet).Source }
$csc = Get-ChildItem (Join-Path (Split-Path $dotnet) 'sdk\*\Roslyn\bincore\csc.dll') | Select-Object -Last 1 -ExpandProperty FullName
if (-not $csc) { throw 'The .NET SDK is missing.' }
$managed = Join-Path $Game 'Combolands_Data\Managed'
$core = Join-Path $Game 'BepInEx\core'
$out = Join-Path $PSScriptRoot 'bin'
New-Item -ItemType Directory -Force $out | Out-Null
$name = if ($SelfTest) { 'CombolandsCoop.SelfTest.dll' } else { 'CombolandsCoop.dll' }
$cscArgs = @('/nologo', '/nostdlib', '/target:library', '/optimize', '/langversion:latest', '/deterministic', "/pathmap:$PSScriptRoot=.", '/nowarn:1701,1702', "/out:$out\$name")
if ($SelfTest) { $cscArgs += '/define:SELFTEST' }
$cscArgs += Get-ChildItem $managed -Filter *.dll | ForEach-Object { "/r:$($_.FullName)" }
$cscArgs += "/r:$core\BepInEx.dll", "/r:$core\0Harmony.dll"
$cscArgs += Get-ChildItem (Join-Path $PSScriptRoot 'src') -Recurse -Filter *.cs | ForEach-Object { $_.FullName }
$rsp = Join-Path $out 'build.rsp'
$cscArgs | ForEach-Object { if ($_ -match ' ') { '"' + $_ + '"' } else { $_ } } | Set-Content $rsp -Encoding utf8
& $dotnet $csc /noconfig "@$rsp"
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
if (-not $NoInstall) {
    $plugins = Join-Path $Game 'BepInEx\plugins\CombolandsCoop'
    New-Item -ItemType Directory -Force $plugins | Out-Null
    # Only one of the two builds may be installed at a time.
    foreach ($old in 'CombolandsCoop.dll', 'CombolandsCoop.SelfTest.dll') { $f = Join-Path $plugins $old; if (Test-Path $f) { Remove-Item $f } }
    Copy-Item "$out\$name" $plugins
    "Installed $name"
}