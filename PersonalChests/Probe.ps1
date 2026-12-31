param([ValidateSet('control','personal')][string[]]$Sides=@('control','personal'),[ValidateSet('Trial','Survey')][string]$Test='Trial',[ValidateRange(1,9)][int]$Revision=1)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$managed=Join-Path $root 'Risk of Rain 2\Risk of Rain 2_Data\Managed'
$compiler=Join-Path (Split-Path (Get-Command dotnet).Source) "sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
$refs=Get-ChildItem -LiteralPath $managed -Filter '*.dll' | Where-Object {
    $_.Name -match '^(mscorlib|netstandard|System|System.Core|RoR2|Facepunch.Steamworks|UnityEngine.*|com.unity.multiplayer-hlapi.Runtime|HG.*|Unity.Mathematics|Unity.Collections)\.dll$'
} | ForEach-Object { "/reference:$($_.FullName)" }
$dir=Join-Path $root 'output\chests-1511'
dotnet $compiler /nologo /target:library /nostdlib+ /optimize+ /deterministic /nowarn:0618 @refs "/out:$dir\build\Probe$Revision.dll" "$PSScriptRoot\$Test.cs"
if($LASTEXITCODE){throw 'Test compilation failed'}

foreach($side in $sides) {
    $tmp=Join-Path "$dir\$side" "pending.bin"
    $target=Join-Path "$dir\$side" "Probe$Revision.dll"
    Copy-Item -LiteralPath "$dir\build\Probe$Revision.dll" -Destination $tmp -Force
    [IO.File]::Move($tmp,$target,$true)
}
