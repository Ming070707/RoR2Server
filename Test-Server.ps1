param([ValidateRange(1,900)][int]$TimeoutSeconds = 210)
$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    $until = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    do {
        $cid = docker compose ps -q ror2-server
        if ($LASTEXITCODE -or !$cid) { throw 'No running server. Check docker compose logs --tail 80.' }
        $logs = docker logs --tail 800 $cid 2>&1 | Out-String
        $addr = docker compose exec -T ror2-server sh -c 'p=$(printf "%04X" "$PORT"); grep -qi ":$p " /proc/net/udp /proc/net/udp6 && echo "$PORT"'
        if ($addr -and $logs.Contains('steamworksServer.IsValid=True') -and $logs.Contains('Loaded scene lobby')) {
            docker compose exec -T ror2-server sh -c 'grep -q "Logged On.*processing complete" "/game/logs/connection_log_$PORT.txt"'
            if ($LASTEXITCODE -eq 0) {
                [PSCustomObject]@{
                    Server = 'Steam GameServer'
                    Steam = 'Logged on'
                    UDP = (docker compose port --protocol udp ror2-server $addr)
                    Lobby = 'Loaded'
                }
                return
            }
        }
        Start-Sleep -Seconds 3
    } while ([DateTime]::UtcNow -lt $until)
    throw 'Could not verify the UDP socket, lobby and Steam login. Check docker compose logs and /game/logs in the container.'
} finally { Pop-Location }
