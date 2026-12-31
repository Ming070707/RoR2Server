param([switch]$IncludeTest)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$managed=Join-Path $root 'Risk of Rain 2\Risk of Rain 2_Data\Managed'
$compiler=Join-Path (Split-Path (Get-Command dotnet).Source) "sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
$refs=Get-ChildItem -LiteralPath $managed -Filter '*.dll' | Where-Object {
    $_.Name -match '^(mscorlib|netstandard|System|System.Core|RoR2|Facepunch.Steamworks|UnityEngine.*|com.unity.multiplayer-hlapi.Runtime|HG.*|Unity.Mathematics|Unity.Collections)\.dll$'
} | ForEach-Object { "/reference:$($_.FullName)" }
$out=Join-Path $root 'output\economy-1511'
$base=Join-Path $root 'output\chests-1511\candidate'
if((Get-FileHash -LiteralPath "$base\LobbySurvivors.dll").Hash -ne (Get-FileHash -LiteralPath "$root\output\lobby-survivors\LobbySurvivors.dll").Hash){throw 'Rebuild the chest module first'}
foreach($name in 'candidate','build','control','personal'){New-Item -Type Directory -Path "$out\$name" -Force|Out-Null}
dotnet $compiler /nologo /target:library /nostdlib+ /optimize+ /deterministic /nowarn:0618 @refs "/out:$out\candidate\PersonalEconomy.dll" "$PSScriptRoot\PersonalEconomy.cs"
if($LASTEXITCODE){throw 'Economy helper failed'}
dotnet build "$PSScriptRoot\Build\Build.csproj" -c Release --nologo -p:NuGetAudit=false
if($LASTEXITCODE){throw 'Builder failed'}
foreach($name in 'candidate','control','personal'){
    Copy-Item -LiteralPath "$base\LobbySurvivors.dll","$base\PersonalChests.dll" -Destination "$out\$name" -Force
}
if ($IncludeTest) {
    foreach($name in 'control','personal'){Copy-Item -LiteralPath "$root\output\lab\BenchClock.dll" -Destination "$out\$name" -Force}
    Copy-Item "$out\candidate\PersonalEconomy.dll" "$out\personal" -Force
}
dotnet "$PSScriptRoot\Build\bin\Release\net9.0\Build.dll" $managed $base "$out" $(if($IncludeTest){"lab"}else{"release"})
if($LASTEXITCODE){throw 'Could not integrate economy'}
Get-ChildItem -LiteralPath "$out\candidate" -Filter '*.dll'|ForEach-Object {(Get-FileHash $_.FullName).Hash.ToLower()+'  '+$_.Name} | Set-Content -Encoding ascii "$out\candidate.sha256"
