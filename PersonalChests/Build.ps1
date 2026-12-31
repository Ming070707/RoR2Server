param([switch]$IncludeTest)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$managed=Join-Path $root 'Risk of Rain 2\Risk of Rain 2_Data\Managed'
$compiler=Join-Path (Split-Path (Get-Command dotnet).Source) "sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
$refs=Get-ChildItem -LiteralPath $managed -Filter '*.dll' | Where-Object {
    $_.Name -match '^(mscorlib|netstandard|System|System.Core|RoR2|Facepunch.Steamworks|UnityEngine.*|com.unity.multiplayer-hlapi.Runtime|HG.*|Unity.Mathematics|Unity.Collections)\.dll$'
} | ForEach-Object { "/reference:$($_.FullName)" }
$out=Join-Path $root 'output\chests-1511'
$base=Join-Path $root 'output\lobby-survivors'
if((Get-FileHash -LiteralPath "$managed\RoR2.Server.dll").Hash -ne (Get-Content -LiteralPath "$base\fixed.sha256" -Raw).Trim()){throw 'Rebuild the lobby module first'}
foreach($name in 'candidate','build','control','personal'){New-Item -Type Directory -Path "$out\$name" -Force|Out-Null}
dotnet $compiler /nologo /target:library /nostdlib+ /optimize+ /deterministic /nowarn:0618 @refs "/out:$out\candidate\PersonalChests.dll" "$PSScriptRoot\PersonalChests.cs"
if($LASTEXITCODE){throw 'Chest helper failed'}
dotnet build "$PSScriptRoot\Build\Build.csproj" -c Release --nologo -p:NuGetAudit=false
if($LASTEXITCODE){throw 'Builder failed'}
foreach($name in 'candidate','control','personal'){Copy-Item -LiteralPath "$base\LobbySurvivors.dll" -Destination "$out\$name" -Force}
if ($IncludeTest) {
    foreach($name in 'control','personal'){Copy-Item -LiteralPath "$root\output\lab\BenchClock.dll" -Destination "$out\$name" -Force}
    Copy-Item "$out\candidate\PersonalChests.dll" "$out\personal" -Force
    Copy-Item "$root\output\lobby-lab\lab.dll" "$out\control\RoR2.dll" -Force
}
dotnet "$PSScriptRoot\Build\bin\Release\net9.0\Build.dll" $managed $base "$out\candidate" $(if($IncludeTest){"$out\personal"}else{"-"})
if($LASTEXITCODE){throw 'Could not integrate personal chests'}
