[CmdletBinding()]
param([ValidatePattern('^[a-z0-9-]+$')][string]$Round='repeat')
$ErrorActionPreference='Stop'
$dir=Join-Path (Split-Path $PSScriptRoot) 'output\economy-1511'
function Wait-EconomyLabResult([string]$Side,[string]$Marker,[int]$Timeout){
    $id=(Get-Content -Raw -LiteralPath "$dir\$Side\container.id").Trim()
    if($id -notmatch '^[a-f0-9]{64}$'){throw 'Invalid id'}
    $deadline=[DateTime]::UtcNow.AddSeconds($Timeout)
    do {
        $lines=docker --context desktop-linux logs --tail 900 $id 2>&1 |
            Select-String -Pattern '^\[(ECON|LAB)\]' | ForEach-Object {$_.Line}
        if($lines -match '^\[LAB\] halted|^\[ECON\] (STOP|DONE failures=[1-9])'){throw "$Side failed. Read $Round-$Side.log"}
        if($lines -match $Marker){
            if($lines -match '^\[ECON\] FAIL'){throw "$Side failed assertions"}
            Write-Host ($lines -match $Marker)
            return
        }
        if((docker --context desktop-linux inspect -f '{{.State.Running}}' $id) -ne 'true'){throw "Stopped: $Side"}
        Start-Sleep -Seconds 3
    }while([DateTime]::UtcNow -lt $deadline)
    throw "Timeout: $Side"
}
$active=@()
foreach($side in 'control','personal') {
    if((docker --context desktop-linux ps -aq --filter "name=^/ror2-economy-1511-$side$") -or $LASTEXITCODE){throw 'Check Docker Desktop and existing lab containers first'}
}
& "$PSScriptRoot\Build.ps1" -IncludeTest
& "$PSScriptRoot\Verify.ps1" | Set-Content -Encoding utf8 "$dir\verification.log"
& "$PSScriptRoot\Probe.ps1"
try {
    foreach($side in 'control','personal'){
        & "$PSScriptRoot\Start-Lab.ps1" -Sides $side
        $active+=$side
    }
    Wait-EconomyLabResult control 'DONE failures=0 personal=False' 300
    Wait-EconomyLabResult personal 'DONE failures=0 personal=True' 330

} finally {
    if($active.Count){& "$PSScriptRoot\Stop-Lab.ps1" -Sides $active -Round $Round}
}
