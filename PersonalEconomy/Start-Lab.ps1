param([ValidateSet('control','personal')][string[]]$Sides=@('control','personal'))
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$dir=Join-Path $root 'output\economy-1511'
foreach($side in $Sides) {
    $bench=Join-Path $dir $side
    if(!(Test-Path -LiteralPath "$bench\RoR2.dll")){throw 'Build both copies with Build.ps1 -IncludeTest first.'}
    if(!(Test-Path -LiteralPath "$bench\BenchClock.dll")){throw 'Need BenchClock.dll from the lab.'}
    # BenchClock must not load the previous replay before the new run finishes.
    if((docker --context desktop-linux ps -aq --filter "name=^/ror2-economy-1511-$side$") -or $LASTEXITCODE){throw 'Check existing lab containers first'}
    foreach($revision in 2..9) {
        $probe=Join-Path $bench "Probe$revision.dll"
        if(Test-Path -LiteralPath $probe){
            Move-Item -LiteralPath $probe -Destination "$dir\build\previous-$side-Probe$revision.dll" -Force
        }
    }
    $script=[IO.File]::ReadAllText("$PSScriptRoot\lab.sh").Replace([string][char]13,'')
    [IO.File]::WriteAllText("$bench\lab.sh",$script)
    $argsLab=@('--context','desktop-linux','run','-d','--pull=never','--name',"ror2-economy-1511-$side",
        '--label',"ror2.lab=economy-1511-$side",'--network','none','--init','--cpus=4','--memory=5g','--memory-swap=5g','--pids-limit','512',
        '--cap-drop=ALL','--security-opt','no-new-privileges:true','--log-opt','max-size=16m','--log-opt','max-file=2',
        '--mount',"type=bind,source=$root\Risk of Rain 2,target=/source,readonly",
        '--mount',"type=bind,source=$bench,target=/bench,readonly",'-e','ROR2_LAB=local-only','-e',"SIDE=$side",
        '-e','LANG=C.UTF-8','--entrypoint','/bin/bash','local/ror2-compat:1.5.1.1','/bench/lab.sh')
    $id=docker @argsLab
    if($LASTEXITCODE -or $id -notmatch '^[a-f0-9]{64}$'){throw "Failed to create $side"}
    Set-Content -Encoding ascii "$bench\container.id" $id
    Write-Host "$side $id"
}
