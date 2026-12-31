param([switch]$IncludeTest)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$managed=Join-Path $root 'Risk of Rain 2\Risk of Rain 2_Data\Managed'
$compiler=Join-Path (Split-Path (Get-Command dotnet).Source) "sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
$refs=Get-ChildItem -LiteralPath $managed -Filter '*.dll' | Where-Object {
    $_.Name -match '^(mscorlib|netstandard|System|System.Core|RoR2|Facepunch.Steamworks|UnityEngine.*|com.unity.multiplayer-hlapi.Runtime|HG.*|Unity.Mathematics|Unity.Collections)\.dll$'
} | ForEach-Object { "/reference:$($_.FullName)" }
$dir=Join-Path $root 'output\lobby-survivors'
New-Item -ItemType Directory -Path $dir -Force |Out-Null
dotnet $compiler /nologo /target:library /nostdlib+ /optimize+ /deterministic /nowarn:0618 @refs "/out:$dir\LobbySurvivors.dll" "$PSScriptRoot\LobbySurvivors.cs"
if($LASTEXITCODE){throw 'Lobby helper compilation failed'}
dotnet build "$PSScriptRoot\Build\Build.csproj" -c Release -p:NuGetAudit=false --nologo
if($LASTEXITCODE){throw 'Lobby builder compilation failed'}
function Add-LobbyCommand([string]$inputPath,[string]$variant,[string]$target){
    dotnet "$PSScriptRoot\Build\bin\Release\net8.0\Build.dll" $managed $inputPath $target $variant
    if($LASTEXITCODE){throw "Variant $variant failed"}
}
Add-LobbyCommand "$managed\RoR2.Server.dll" fixed $dir
$ctrl=Join-Path $root 'output\worker-control'
if(Test-Path -LiteralPath "$ctrl\RoR2.Adaptive.dll"){
    if ((Get-Content -Raw "$ctrl\base.sha256").Trim() -ne (Get-Content -Raw "$dir\fixed.sha256").Trim()){throw 'Rebuild worker-control before packaging'}
    Add-LobbyCommand "$ctrl\RoR2.Adaptive.dll" adaptive $dir
}
if($IncludeTest){
    $lab=Join-Path $root 'output\lobby-lab'
    New-Item -ItemType Directory -Force -Path $lab|Out-Null
    Copy-Item -LiteralPath "$dir\LobbySurvivors.dll" -Destination $lab -Force
    Copy-Item -LiteralPath "$root\output\lab\BenchClock.dll" -Destination $lab -Force
    Add-LobbyCommand "$root\output\lab\RoR2.Bench.dll" lab $lab
    dotnet $compiler /nologo /target:library /nostdlib+ /optimize+ /deterministic /nowarn:0618 @refs "/out:$lab\Probe1.dll" "$PSScriptRoot\Trial.cs"
    if($LASTEXITCODE){throw 'Trial compilation failed'}
}
