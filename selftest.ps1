# Runs two hidden copies of the game against each other, then puts the normal mod back.
# -Drops has the friend leave, crash and rejoin at awkward moments.
# -Full plays whole runs to their real end instead. It takes several minutes.
param([switch]$Pictures, [switch]$Full, [switch]$Drops, [string]$Game)
$ErrorActionPreference = 'Stop'
if (-not $Game -and (Test-Path "$PSScriptRoot\game-path.txt")) { $Game = (Get-Content "$PSScriptRoot\game-path.txt" -Raw).Trim() }
if (-not $Game) { throw 'Say where the game is with -Game, or put its folder in game-path.txt.' }
if (Get-Process Combolands -ErrorAction SilentlyContinue) { throw 'Close Combolands first.' }
$dir = Join-Path $PSScriptRoot ('bin\test-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Force $dir | Out-Null
$saves = Join-Path $env:USERPROFILE 'AppData\LocalLow\Crux Games\Combolands'
$before = Get-ChildItem $saves -Filter *.save | ForEach-Object { "$($_.Name) $((Get-FileHash $_.FullName).Hash)" }
Copy-Item $saves "$dir\save-backup" -Recurse
& "$PSScriptRoot\build.ps1" -SelfTest -Game $Game
$procs = @()
try {
    $env:COMBOLANDS_COOP_TEST_DIR = $dir; $env:SteamAppId = '4075620'; $env:COMBOLANDS_COOP_TEST_PICTURES = $(if ($Pictures) { '1' }); $env:COMBOLANDS_COOP_TEST_PLAN = $(if ($Full) { 'full' } elseif ($Drops) { 'drops' })
    # One at a time: two copies starting together can leave one without the mod,
    # and an unmodded copy would use the real saves.
    foreach ($role in 'host', 'guest') {
        $env:COMBOLANDS_COOP_TEST = $role
        $proc = Start-Process "$Game\Combolands.exe" -ArgumentList (@('-batchmode') + $(if (-not $Pictures) { '-nographics' }) + '-logFile' + "`"$dir\$role.player.log`"") -PassThru
        $procs += $proc
        $limit = (Get-Date).AddSeconds(8)
        while (-not (Test-Path "$dir\$role.log")) {
            if ((Get-Date) -gt $limit) { throw "The mod did not load in the $role copy." }
            Start-Sleep -Milliseconds 100
        }
    }
    $crashed = $false
    while ($procs | Where-Object { -not $_.HasExited }) {
        if (-not $crashed -and (Test-Path "$dir\guest.crash")) {
            # A real crash: no goodbye. The host finishes the run and starts another before the friend is back.
            $crashed = $true
            $procs[1] | Stop-Process -Force
            while (-not (Test-Path "$dir\host.run3") -and -not $procs[0].HasExited) { Start-Sleep -Milliseconds 200 }
            $env:COMBOLANDS_COOP_TEST = 'guest'; $env:COMBOLANDS_COOP_TEST_PLAN = 'drops2'
            Move-Item "$dir\guest.log" "$dir\guest-before-crash.log"
            $proc = Start-Process "$Game\Combolands.exe" -ArgumentList (@('-batchmode') + $(if (-not $Pictures) { '-nographics' }) + '-logFile' + "`"$dir\guest2.player.log`"") -PassThru
            $procs += $proc
            $limit = (Get-Date).AddSeconds(8)
            while (-not (Test-Path "$dir\guest.log")) {
                if ((Get-Date) -gt $limit) { throw 'The mod did not load in the restarted guest copy.' }
                Start-Sleep -Milliseconds 100
            }
        }
        if (Select-String -Path "$dir\host.log", "$dir\guest.log" -Pattern ' FAIL' -Quiet) { Start-Sleep 1; break }
        Start-Sleep -Milliseconds 250
    }
}
finally {
    $procs | Where-Object { -not $_.HasExited } | Stop-Process -Force
    foreach ($v in 'COMBOLANDS_COOP_TEST', 'COMBOLANDS_COOP_TEST_DIR', 'COMBOLANDS_COOP_TEST_PICTURES', 'COMBOLANDS_COOP_TEST_PLAN', 'SteamAppId') { Remove-Item "Env:$v" -ErrorAction SilentlyContinue }
    Start-Sleep 1
    & "$PSScriptRoot\build.ps1" -Game $Game
}
foreach ($role in 'host', 'guest-before-crash', 'guest') { if ($role -eq 'guest-before-crash' -and -not $Drops) { continue }; "--- $role"; if (Test-Path "$dir\$role.log") { Get-Content "$dir\$role.log" } else { 'no log' } }
if (-not $Full -and -not $Drops) { foreach ($n in 0, 1, 2, 3, 4, 5, 6, 'S', 'M', 'R') {
    $a = "$dir\host.picture$n"; $b = "$dir\guest.picture$n"
    if ((Test-Path $a) -and (Test-Path $b)) {
        $diff = @(Compare-Object (Get-Content $a) (Get-Content $b))
        "after turn ${n}: $($diff.Count) differences   [$((Get-Content $a -TotalCount 2) -join ' | ')]"
        $diff | Select-Object -First 8 | ForEach-Object { "  $($_.SideIndicator) $($_.InputObject)" }
    } else { "after turn ${n}: not captured" }
} }
$after = Get-ChildItem $saves -Filter *.save | ForEach-Object { "$($_.Name) $((Get-FileHash $_.FullName).Hash)" }
"real saves unchanged: $(-not (Compare-Object @($before) @($after)))"
"results in $dir"
