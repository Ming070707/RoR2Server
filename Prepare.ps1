param(
    [string] $GamePath = 'E:\SteamLibrary\steamapps\common\Risk of Rain 2',
    [string] $SteamPath = (Get-ItemProperty -LiteralPath HKCU:\Software\Valve\Steam -ErrorAction SilentlyContinue).SteamPath,
    [switch] $CheckOnly,
    [switch] $BaseOnly,
    [switch] $IncludeTest
)
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $GamePath).Path
$stage = Join-Path $PSScriptRoot 'Risk of Rain 2'
$relative = 'Risk of Rain 2_Data\Managed\RoR2.dll'
$original = Join-Path $source $relative
$project = Join-Path $PSScriptRoot 'RoR2Patcher\RoR2Patcher.csproj'
$tool = Join-Path $PSScriptRoot 'RoR2Patcher\bin\Release\net8.0\RoR2Patcher.dll'
if ($source -eq $stage -or $source.StartsWith($stage + '\', [StringComparison]::OrdinalIgnoreCase) -or $stage.StartsWith($source + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Choose a separate original Steam installation as input.'
}
$stock = (Get-FileHash -LiteralPath $original -Algorithm SHA256).Hash
$known = 'F76C85160547BB488998A60DA7A3E889DDF2A4E8885E2252C7E3403D30D20E4A'
if ($stock -ne $known) { Write-Warning 'Different from stock Steam 27247517. Re-test the host and a real client.' }
Write-Host "Input SHA-256 $stock"
dotnet build $project -c Release --nologo
if ($LASTEXITCODE) { throw 'Patcher build failed.' }
dotnet $tool --check $original
if ($LASTEXITCODE) { throw 'Incompatible game assembly. No server created.' }
if ($CheckOnly) { return }
if (!$BaseOnly -and $stock -ne $known) { throw 'Integrated features require stock 1.5.1.1 build 27247517.' }
if ($IncludeTest -and $BaseOnly) { throw 'IncludeTest requires the integrated build.' }
if (!(Test-Path -LiteralPath $SteamPath -PathType Container)) { throw 'Specify the Steam installation with -SteamPath.' }
$files = 'Risk of Rain 2.exe','UnityPlayer.dll','UnityCrashHandler64.exe','steam_api64.dll','MonoBleedingEdge','Risk of Rain 2_Data'
$sdk = 'steamclient64.dll','tier0_s64.dll','vstdlib_s64.dll'
foreach ($file in $sdk) {
    if (!(Test-Path -LiteralPath (Join-Path $SteamPath $file))) { throw "Missing Steam runtime: $file" }
}
if (Test-Path -LiteralPath $stage) {
    if (Get-ChildItem -LiteralPath $stage -Force -Recurse -Attributes ReparsePoint) { throw 'Refusing to stage into a linked directory tree.' }
    if ((Get-Item -LiteralPath $stage -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked stage.' }
} else { [void][IO.Directory]::CreateDirectory($stage) }
$stagedDll = Join-Path $stage $relative
$prepared = Join-Path $stage 'Risk of Rain 2_Data\Managed\RoR2.Server.dll'
if ($BaseOnly -and (Test-Path -LiteralPath "$stage\personal-economy")) {
    throw 'Choose a fresh staging directory for -BaseOnly, or disable features via .env instead.'
}
foreach ($file in $files) {
    $item = Join-Path $source $file
    if (Test-Path -LiteralPath $item -PathType Container) {
        robocopy $item (Join-Path $stage $file) /E /XJ /R:1 /W:1 /NFL /NDL /NJH /NJS /NP
        if ($LASTEXITCODE -ge 8) { throw "Copy failed: $file" }
    } else { Copy-Item -LiteralPath $item -Destination $stage -Force }
}
# The client may delete this file on launch. The server copy has its own App ID.
[IO.File]::WriteAllText((Join-Path $stage 'steam_appid.txt'), '632360', [Text.Encoding]::ASCII)
foreach ($file in $sdk) { Copy-Item -LiteralPath (Join-Path $SteamPath $file) -Destination $stage -Force }
if ((Get-FileHash -LiteralPath $stagedDll).Hash -ne $stock) { throw 'Staged game differs from original. Restart with a fresh copy.' }
$startup = Get-Content -LiteralPath (Join-Path $stage 'Risk of Rain 2_Data\Config\server_startup.cfg') -Raw
if ($startup -notmatch '(?m)^\s*exec server;' -or $startup -notmatch '(?m)^\s*host 1;') { throw 'Unexpected server_startup.cfg.' }
dotnet $tool --patch $stagedDll
if ($LASTEXITCODE) { throw 'Patcher failed.' }
if (!$BaseOnly) {
    & "$PSScriptRoot\Build-Features.ps1" -IncludeTest:$IncludeTest
}
$settings = Join-Path $PSScriptRoot '.env'
if (!(Test-Path -LiteralPath $settings)) {
    $enable = [int](!$BaseOnly)
    "ROR2_LOBBY_TRIALS=$enable", "ROR2_PERSONAL_ECONOMY=$enable", "SERVER_PASSWORD=$([Guid]::NewGuid().ToString('N').Substring(0,12))" | Set-Content -Encoding Ascii -LiteralPath $settings
}
Write-Host 'Server staged. From this directory run docker compose up -d --build --force-recreate'
