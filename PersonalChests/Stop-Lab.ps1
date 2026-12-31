param([ValidateSet('control','personal')][string[]]$Sides=@('control','personal'),[ValidatePattern('^[a-z0-9-]+$')][string]$Round='run')
$ErrorActionPreference='Stop'
$dir=Join-Path (Split-Path $PSScriptRoot) 'output\chests-1511'
foreach($side in $Sides) {
    $id=(Get-Content -Raw -LiteralPath "$dir\$side\container.id").Trim()
    if($id -notmatch '^[a-f0-9]{64}$'){throw 'Invalid container id'}
    $label=docker --context desktop-linux inspect -f '{{index .Config.Labels "ror2.lab"}} {{.HostConfig.NetworkMode}} {{.Name}}' $id
    if($LASTEXITCODE -or $label -ne "chests-1511-$side none /ror2-chests-1511-$side"){throw 'Wrong container'}
    docker --context desktop-linux logs $id 2>&1 | Select-String -Pattern '^(\[(CHEST|LAB|LobbySurvivors|PersonalChests)\]|Loaded scene |Isolated server )' |
        ForEach-Object {$_.Line} | Set-Content -Encoding utf8 "$dir\$Round-$side.log"
    docker --context desktop-linux stop --timeout 3 $id
    if($LASTEXITCODE){throw 'Failed to stop'}
    docker --context desktop-linux rm $id
    if($LASTEXITCODE){throw 'Failed to remove lab'}
}
