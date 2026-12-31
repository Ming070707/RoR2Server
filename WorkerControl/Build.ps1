$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$managed=Join-Path $root 'Risk of Rain 2\Risk of Rain 2_Data\Managed'
$dir=Join-Path $root 'output\worker-control'
New-Item -ItemType Directory -Path $dir -Force | Out-Null
$compiler=Join-Path (Split-Path (Get-Command dotnet).Source) "sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
$refs=Get-ChildItem -LiteralPath $managed -Filter '*.dll' | Where-Object {
    $_.Name -match '^(mscorlib|netstandard|System|System.Core|RoR2|UnityEngine.*|com.unity.multiplayer-hlapi.Runtime|HG.*|Unity.Mathematics|Unity.Collections)\.dll$'
} | ForEach-Object { "/reference:$($_.FullName)" }
$original=(Get-FileHash -LiteralPath "$managed\RoR2.Server.dll").Hash
dotnet $compiler /nologo /target:library /nostdlib+ /optimize+ /deterministic /nowarn:0618 @refs "/out:$dir\WorkerControl.dll" "$PSScriptRoot\WorkerPolicy.cs" "$PSScriptRoot\AdaptiveWorkers.cs"
if ($LASTEXITCODE) { throw 'Controller compile failed' }
dotnet build "$PSScriptRoot\Build\Build.csproj" -c Release --nologo -p:NuGetAudit=false
if ($LASTEXITCODE) { throw 'Hook builder compile failed' }
dotnet "$PSScriptRoot\Build\bin\Release\net8.0\Build.dll" $managed $dir
if ($LASTEXITCODE) { throw 'Worker tests or hook verification failed' }
if ((Get-FileHash -LiteralPath "$managed\RoR2.Server.dll").Hash -ne $original) { throw 'Base DLL changed' }
[IO.File]::WriteAllText("$dir\base.sha256",$original.ToLowerInvariant())
