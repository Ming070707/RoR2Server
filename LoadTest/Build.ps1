param([int]$Revision=1,[switch]$Bootstrap)
$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot
$outDir = Join-Path $project 'output\lab'
$managed = Join-Path $project 'Risk of Rain 2\Risk of Rain 2_Data\Managed'
New-Item -Path $outDir -ItemType Directory -Force | Out-Null
$sdk = dotnet --version
$compiler = Join-Path (Split-Path (Get-Command dotnet).Source) "sdk\$sdk\Roslyn\bincore\csc.dll"
$refs = Get-ChildItem -LiteralPath $managed -Filter '*.dll' | Where-Object {
    $_.Name -match '^(mscorlib|netstandard|System|System.Core|RoR2|Facepunch.Steamworks|UnityEngine.*|com.unity.multiplayer-hlapi.Runtime|HG.*|Unity.Mathematics|Unity.Collections)\.dll$'
} | ForEach-Object { "/reference:$($_.FullName)" }
function Build-LabModule([string]$Name,[string]$OutputName) {
    dotnet $compiler /nologo /target:library /nostdlib+ /optimize+ /nowarn:0618 @refs "/out:$outDir\$OutputName.dll" "$PSScriptRoot\$Name.cs"
    if ($LASTEXITCODE) { throw "$Name compilation failed" }
}
if ($Bootstrap) {
    Build-LabModule BenchClock BenchClock
    dotnet build "$PSScriptRoot\Instrument" -c Release -p:NuGetAudit=false --nologo
    if ($LASTEXITCODE) { throw 'Build failed' }
    dotnet "$PSScriptRoot\Instrument\bin\Release\net8.0\Instrument.dll" $managed $outDir
    if ($LASTEXITCODE) { throw 'Instrumentation failed' }
}
if (Test-Path -LiteralPath "$PSScriptRoot\Lab.cs") { Build-LabModule Lab "Probe$Revision" }
