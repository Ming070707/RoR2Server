$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    if (!(Test-Path -LiteralPath '.\Risk of Rain 2\Risk of Rain 2_Data\Managed\RoR2.Server.dll') -or !(Test-Path -LiteralPath '.env')) {
        throw 'Run .\Prepare.ps1 first.'
    }
    if ($env:DOCKER_HOST -and $env:DOCKER_HOST -notlike 'npipe://*') { throw 'Use a local Docker Desktop engine.' }
    $endpoint = docker context inspect --format '{{.Endpoints.docker.Host}}'
    if ($LASTEXITCODE -ne 0 -or $endpoint -notlike 'npipe://*') { throw 'Choose the local Docker Desktop context.' }
    docker info --format '{{.ServerVersion}}' 2>$null | Out-Null
    if ($LASTEXITCODE) {
        $start = Start-Process -FilePath (Get-Command docker.exe).Source -ArgumentList 'desktop','start' -WindowStyle Hidden -PassThru
        if (!$start.WaitForExit(120000) -or $start.ExitCode) { throw 'Docker Desktop could not start.' }
    }
    docker compose up -d --build
    if ($LASTEXITCODE) { throw 'Server startup failed.' }
    & "$PSScriptRoot\Test-Server.ps1"
} finally { Pop-Location }
