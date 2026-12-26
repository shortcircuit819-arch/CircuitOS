<#
.SYNOPSIS
    Installs a published CircuitOS release, updates it from inside the app, and checks that games and viewer data survived.

.DESCRIPTION
    Runs on a clean machine such as a CI runner. It refuses to run where CircuitOS is already installed, and
    uses a disposable data folder. Without -FeedPath the installed app checks the public release feed, exactly
    as a streamer's copy does.

.EXAMPLE
    .\Test-CircuitOSUpdate.ps1 -FromVersion 1.1.0 -ToVersion 1.2.0 -FeedPath dist\velopack
#>
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$FromVersion,
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$ToVersion,
    [string]$FeedPath,
    [int]$Port = 8791,
    [string]$RepoUrl = "https://github.com/shortcircuit819-arch/CircuitOS"
)

$ErrorActionPreference = "Stop"
$installRoot = Join-Path $env:LOCALAPPDATA "CircuitOS"
if (Test-Path -LiteralPath $installRoot) { throw "CircuitOS already has a folder at $installRoot. Run this on a clean machine only." }

$work = Join-Path ([IO.Path]::GetTempPath()) ("circuitos-update-test-" + [guid]::NewGuid().ToString("N"))
$data = Join-Path $work "data"
$null = New-Item -ItemType Directory -Path $data -Force
$base = "http://127.0.0.1:$Port"

function Invoke-App([string]$Path, $Body = $null, [int]$TimeoutSec = 30) {
    if ($null -eq $Body) { return Invoke-RestMethod -Uri "$base$Path" -TimeoutSec $TimeoutSec }
    return Invoke-RestMethod -Uri "$base$Path" -Method Post -ContentType "application/json" -Body ($Body | ConvertTo-Json -Depth 50) -TimeoutSec $TimeoutSec
}

function Wait-Version([string]$Version, [int]$Seconds) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    $last = "no answer"
    while ((Get-Date) -lt $deadline) {
        try {
            $last = (Invoke-App "/api/health" -TimeoutSec 3).version
            if ($last -eq $Version) { return }
        } catch { $last = $_.Exception.Message }
        Start-Sleep -Milliseconds 700
    }
    throw "CircuitOS $Version did not answer within $Seconds seconds (last: $last)."
}

# Every saved game file, as text. An update must not rewrite what a streamer made.
function Get-GameFiles {
    $files = [ordered]@{}
    foreach ($name in "system-profile.json", "components.json", "featured-boost.json", "overlay-config.json", "inventory.json") {
        Get-ChildItem -Path (Join-Path $data "profiles\*\$name") | Sort-Object FullName |
            ForEach-Object { $files["$($_.Directory.Name)/$name"] = Get-Content -Raw -LiteralPath $_.FullName }
    }
    return $files
}

function Set-CustomGame([string]$Item, [string]$Label, [string]$Panel, [string]$Accent) {
    $game = (Invoke-App "/api/profile").profile
    $game.itemSingular = $Item
    $null = Invoke-App "/api/profile" $game
    $overlay = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot "..\..\data\overlay-config.template.json") | ConvertFrom-Json
    $overlay.labels.newItem = $Label
    $overlay.appearance.panelColor = $Panel
    $overlay.appearance.accentColor = $Accent
    $null = Invoke-App "/api/overlay-config" @{ config = $overlay }
}

function Get-Holdings([string]$ProfileId) {
    $viewers = (Get-Content -Raw -LiteralPath (Join-Path $data "profiles\$ProfileId\inventory.json") | ConvertFrom-Json)
    return ($viewers.PSObject.Properties | Sort-Object Name | ForEach-Object { "$($_.Name)=$($_.Value.components | ConvertTo-Json -Depth 10 -Compress)" }) -join ";"
}

try {
    Write-Host "Installing published CircuitOS $FromVersion..."
    $setup = Join-Path $work "Setup.exe"
    Invoke-WebRequest -Uri "$RepoUrl/releases/download/v$FromVersion/CircuitOS-win-Setup.exe" -OutFile $setup
    $install = Start-Process -FilePath $setup -ArgumentList "--silent" -Wait -PassThru
    if ($install.ExitCode -ne 0) { throw "Setup exited with code $($install.ExitCode)." }
    $exe = Join-Path $installRoot "current\CircuitOS.exe"
    if (-not (Test-Path -LiteralPath $exe)) { throw "Setup did not create $exe." }
    # Setup may open the app; this test starts its own copy with disposable data.
    Get-Process CircuitOS -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } | Stop-Process -Force

    if ($FeedPath) { $env:CIRCUITOS_UPDATE_FEED = (Resolve-Path -LiteralPath $FeedPath).Path }
    Start-Process -FilePath $exe -ArgumentList "--data", "`"$data`"", "--port", $Port
    Wait-Version $FromVersion 60

    # A new install has no game until first-run setup is finished, so finish it with the starter game.
    $starter = Invoke-App "/api/config"
    $systemProfile = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot "..\..\data\system-profile.json") | ConvertFrom-Json
    $null = Invoke-App "/api/first-run" @{ configuration = @{ components = $starter.components; boost = $starter.boost }; profile = $systemProfile }
    $profileId = (Invoke-App "/api/profiles").activeProfileId
    foreach ($viewer in 1..3) {
        $null = Invoke-App "/api/runtime/action" @{ action = "redeem"; profileId = $profileId; viewerId = "test$viewer"; viewerName = "test_viewer_$viewer" }
    }
    $before = Get-Holdings $profileId
    if (-not $before) { throw "The test pulls were not saved." }

    Set-CustomGame "Treat" "FRESH FROM THE OVEN" "#5a2a6e" "#ffd166"
    $second = Invoke-App "/api/profiles" @{ operation = "create"; name = "Second game" }
    $null = Invoke-App "/api/profiles" @{ operation = "switch"; id = $second.id }
    Set-CustomGame "Shell" "WASHED ASHORE" "#0b5d5a" "#ff7f50"
    $filesBefore = Get-GameFiles
    if ($filesBefore.Count -lt 9 -or "$($filesBefore.Values)" -notlike "*WASHED ASHORE*" -or "$($filesBefore.Values)" -notlike "*FRESH FROM THE OVEN*") {
        throw "The customized games were not saved: $($filesBefore.Keys -join ', ')"
    }
    $overlayBefore = Invoke-App "/overlay-config.json" | ConvertTo-Json -Depth 20 -Compress

    $check = Invoke-App "/api/updates/check" @{} 60
    if (-not $check.available -or $check.latestVersion -ne $ToVersion) { throw "$FromVersion did not find ${ToVersion}: $($check | ConvertTo-Json -Compress)" }
    Write-Host "$FromVersion found $($check.latestVersion). Updating..."
    # The app is replaced while it answers, so a dropped connection here is expected. The version check decides.
    try {
        $apply = Invoke-App "/api/updates/apply" @{} 180
        if ($apply.error) { throw "UPDATE_DECLINED $($apply.error)" }
    } catch { if ("$_" -like "*UPDATE_DECLINED*") { throw } }
    Wait-Version $ToVersion 120

    $after = Get-Holdings $profileId
    if ($after -ne $before) { throw "Viewer items changed during the update.`nBefore: $before`nAfter: $after" }
    $filesAfter = Get-GameFiles
    foreach ($file in $filesBefore.Keys) {
        if ($filesAfter[$file] -cne $filesBefore[$file]) { throw "$file changed during the update.`nBefore: $($filesBefore[$file])`nAfter: $($filesAfter[$file])" }
    }
    $overlayAfter = Invoke-App "/overlay-config.json" | ConvertTo-Json -Depth 20 -Compress
    if ($overlayAfter -cne $overlayBefore) { throw "The overlay's settings changed during the update.`nBefore: $overlayBefore`nAfter: $overlayAfter" }
    $null = Invoke-App "/api/runtime/action" @{ action = "redeem"; profileId = $profileId; viewerId = "test4"; viewerName = "test_viewer_4" }
    Write-Host "Updated $FromVersion to $ToVersion. Both games, their overlay colors and wording, and viewer items are unchanged, and a new pull works." -ForegroundColor Green
}
finally {
    Remove-Item Env:\CIRCUITOS_UPDATE_FEED -ErrorAction SilentlyContinue
    Get-Process CircuitOS -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$installRoot*" } | Stop-Process -Force
}
