param([switch]$IncludeTest, [switch]$BuildAdaptive)
$ErrorActionPreference='Stop'
$stage = Join-Path $PSScriptRoot 'Risk of Rain 2'
$managed = Join-Path $stage 'Risk of Rain 2_Data\Managed'
$work = Join-Path $PSScriptRoot 'output'
$base = Join-Path $managed 'RoR2.Server.dll'
if (!(Test-Path -LiteralPath $base)) { throw 'Run Prepare.ps1 before building features.' }
if ((Get-FileHash "$managed\RoR2.dll").Hash -ne 'F76C85160547BB488998A60DA7A3E889DDF2A4E8885E2252C7E3403D30D20E4A') {
    throw 'Expected a stock Steam 1.5.1.1 #1257 DLL in the server staging directory.'
}
if ($IncludeTest) { & "$PSScriptRoot\LoadTest\Build.ps1" -Bootstrap }
if ($BuildAdaptive) { & "$PSScriptRoot\WorkerControl\Build.ps1" }
& "$PSScriptRoot\LobbySurvivors\Build.ps1" -IncludeTest:$IncludeTest
& "$PSScriptRoot\PersonalChests\Build.ps1" -IncludeTest:$IncludeTest
& "$PSScriptRoot\PersonalEconomy\Build.ps1" -IncludeTest:$IncludeTest
function Copy-ServerModule([string]$From, [string]$To, [string[]]$Names) {
    [IO.Directory]::CreateDirectory($To) | Out-Null
    foreach ($name in $Names) {
        $src = Join-Path $From $name
        $dst = Join-Path $To $name
        Copy-Item -LiteralPath $src -Destination $dst -Force
        if ((Get-FileHash -LiteralPath $src).Hash -ne (Get-FileHash -LiteralPath $dst).Hash) {
            throw "Copy verification failed for $name"
        }
    }
}
$lobby = "$stage\lobby-survivors"
$economy = "$stage\personal-economy"
$files = @('LobbySurvivors.dll','fixed.dll','fixed.sha256')
if ($BuildAdaptive) {
    Copy-ServerModule "$work\worker-control" "$stage\worker-control" @('RoR2.Adaptive.dll','WorkerControl.dll','base.sha256')
    $files += 'adaptive.dll','adaptive.sha256'
}
Copy-ServerModule "$work\lobby-survivors" $lobby $files
$payload = @('RoR2.dll','LobbySurvivors.dll','PersonalChests.dll','PersonalEconomy.dll')
Copy-ServerModule "$work\economy-1511\candidate" $economy $payload
[IO.File]::WriteAllText("$economy\base.sha256",(Get-FileHash "$lobby\fixed.dll").Hash.ToLowerInvariant())
$lines = foreach ($name in $payload) {
    (Get-FileHash "$economy\$name").Hash.ToLowerInvariant() + '  ' + $name
}
[IO.File]::WriteAllText("$economy\SHA256SUMS", ($lines -join [char]10) + [char]10)
Write-Host 'Integrated server modules verified and staged.'
