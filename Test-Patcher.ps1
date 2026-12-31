param([string] $GamePath = 'E:\SteamLibrary\steamapps\common\Risk of Rain 2')
$ErrorActionPreference = 'Stop'
$relative = 'Risk of Rain 2_Data\Managed'
$sourceDll = Join-Path $GamePath "$relative\RoR2.dll"
$tool = Join-Path $PSScriptRoot 'RoR2Patcher\bin\Release\net8.0\RoR2Patcher.dll'
$prepared = Join-Path $PSScriptRoot "Risk of Rain 2\$relative\RoR2.Server.dll"
$initial = (Get-FileHash -LiteralPath $sourceDll).Hash
& "$PSScriptRoot\Prepare.ps1" -GamePath $GamePath -CheckOnly
dotnet $tool --verify $prepared
if ($LASTEXITCODE) { throw 'Server verification failed.' }
foreach ($wrong in $prepared, $tool) {
    $message = dotnet $tool --check $wrong 2>&1
    if ($LASTEXITCODE -ne 1 -or "$message" -notmatch 'Incompatible assembly') {
        throw "Unexpected check for $wrong"
    }
}
if ((Get-FileHash -LiteralPath $sourceDll).Hash -ne $initial) { throw 'Steam DLL changed.' }
$global:LASTEXITCODE = 0
Write-Host 'PASS: clean input, verified server, invalid inputs rejected, Steam DLL unchanged.'
