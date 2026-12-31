#!/bin/bash
set -euo pipefail
data="Risk of Rain 2_Data"
src=/source
for f in "Risk of Rain 2.exe" "$data/Managed/RoR2.Server.dll" "$data/Config/server_startup.cfg" steamclient64.dll tier0_s64.dll vstdlib_s64.dll; do
    [[ -s "$src/$f" ]] || { echo "Missing $f. Run Prepare.ps1 first." >&2; exit 1; }
done
for key in PORT STEAM_QUERY_PORT STEAM_SERVER_PORT; do
    [[ ${!key} =~ ^[1-9][0-9]{0,4}$ ]] && (( ${!key} <= 65535 )) || { echo "Invalid $key"; exit 1; }
done
[[ $PORT != "$STEAM_QUERY_PORT" && $PORT != "$STEAM_SERVER_PORT" && $STEAM_QUERY_PORT != "$STEAM_SERVER_PORT" ]] || { echo "Choose distinct UDP ports"; exit 1; }
[[ $MAX_PLAYERS =~ ^[1-8]$ && $STEAM_HEARTBEAT =~ ^[01]$ ]] || { echo "Invalid player count or heartbeat"; exit 1; }
[[ $GAMEMODE =~ ^(ClassicRun|WeeklyRun|EclipseRun|InfiniteTowerRun)$ ]] || { echo "Invalid game mode"; exit 1; }
# An explicitly empty value requests the game's password-free lobby.
[[ -z $SERVER_PASSWORD || $SERVER_PASSWORD =~ ^[a-zA-Z0-9_-]{6,64}$ ]] || { echo "Set SERVER_PASSWORD to empty or 6-64 letters, numbers, _ or -"; exit 1; }
[[ $SERVER_HOSTNAME =~ ^[[:alnum:][:blank:]_.-]{1,64}$ ]] || { echo "Invalid server name"; exit 1; }
echo "Staging a writable copy of the server..."
cp -R --no-preserve=ownership,mode "$src/." /game/
if [[ ${ROR2_JOB_WORKERS:-auto} == adaptive ]]; then
    # Never apply an older instrumented assembly to a newer game build.
    ctrl=/game/worker-control
    base=$(sha256sum "$data/Managed/RoR2.Server.dll")
    [[ -s "$ctrl/base.sha256" && ${base%% *} == "$(cat "$ctrl/base.sha256")" ]] || {
        echo "Missing or stale worker-control package. Rebuild it or set ROR2_JOB_WORKERS=2." >&2
        exit 1
    }
    cp "$ctrl/WorkerControl.dll" "$data/Managed/WorkerControl.dll"
    cp "$ctrl/RoR2.Adaptive.dll" "$data/Managed/RoR2.Server.dll"
fi
if [[ ${ROR2_LOBBY_TRIALS:-0} == 1 ]]; then
    lobby=/game/lobby-survivors
    variant=fixed
    if [[ ${ROR2_JOB_WORKERS:-auto} == adaptive ]]; then variant=adaptive; fi
    base=$(sha256sum "$data/Managed/RoR2.Server.dll")
    # On a game update the original server must still be able to launch.
    if [[ -s "$lobby/$variant.sha256" && -s "$lobby/$variant.dll" && -s "$lobby/LobbySurvivors.dll" &&
          ${base%% *} == "$(cat "$lobby/$variant.sha256")" ]]; then
        cp "$lobby/LobbySurvivors.dll" "$data/Managed/LobbySurvivors.dll"
        cp "$lobby/$variant.dll" "$data/Managed/RoR2.Server.dll"
        echo "Lobby survivor trials enabled ($variant)"
    else
        echo "Missing or stale lobby-survivors package. Launching without trial commands." >&2
    fi
fi
if [[ ${ROR2_PERSONAL_ECONOMY:-0} == 1 ]]; then
    # The integrated build targets the fixed-worker server with lobby hooks.
    economy=/game/personal-economy
    base=$(sha256sum "$data/Managed/RoR2.Server.dll")
    if [[ -s "$economy/base.sha256" && ${base%% *} == "$(cat "$economy/base.sha256")" &&
          -s "$economy/SHA256SUMS" && -s "$economy/RoR2.dll" &&
          -s "$economy/PersonalChests.dll" && -s "$economy/PersonalEconomy.dll" ]] &&
       (cd "$economy" && sha256sum --check --strict --status SHA256SUMS) &&
       cmp -s "$economy/LobbySurvivors.dll" "$data/Managed/LobbySurvivors.dll"; then
        cp "$economy/PersonalChests.dll" "$economy/PersonalEconomy.dll" "$data/Managed/"
        cp "$economy/RoR2.dll" "$data/Managed/RoR2.Server.dll"
        echo "Personal chests, individual gold and direct boss rewards enabled"
    else
        echo "Missing or stale personal-economy package. Keeping baseline server." >&2
    fi
fi
mv -f "$data/Managed/RoR2.Server.dll" "$data/Managed/RoR2.dll"
envsubst < /app/config.cfg > "$data/Config/server.cfg"
# Private, writable container config only. Never expose a host audio device.
printf 'volume_master 0;\nvolume_music 0;\nvolume_sfx 0;\n' > "$data/Config/config.cfg"
touch "$data/Config/server_pregame.cfg"
export WINEDLLOVERRIDES='winealsa.drv,winepulse.drv='
export SteamAppId=632360 SteamGameId=632360
echo "Starting dedicated host on UDP $PORT (query $STEAM_QUERY_PORT)"
# Limit only the Unity JobQueue. UNet, physics timestep and the host CPU
# quota are independent. Other installations keep Unity's hardware default.
job_args=()
case "${ROR2_JOB_WORKERS:-auto}" in
    auto) ;;
    adaptive) job_args=(-job-worker-count 4) ;;
    *)
        [[ $ROR2_JOB_WORKERS =~ ^[1-9][0-9]*$ ]] || { echo "Invalid ROR2_JOB_WORKERS" >&2; exit 1; }
        job_args=(-job-worker-count "$ROR2_JOB_WORKERS")
        ;;
esac
echo "Unity job workers requested: ${ROR2_JOB_WORKERS:-auto}"
exec xvfb-run -a -s '-screen 0 1024x768x24' /usr/lib/wine/wine64 "Risk of Rain 2.exe" -batchmode -nographics -noaudio --disableCrossplay "${job_args[@]}" -logFile -
