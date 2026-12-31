#!/bin/bash
set -euo pipefail
[[ ${ROR2_LAB:-} == local-only && ( $SIDE == personal || $SIDE == control ) ]]
test ! -e /sys/class/net/eth0
data="Risk of Rain 2_Data"
cp -R --no-preserve=ownership,mode /source/. /game/
if [ "$SIDE" = personal ];then cp /bench/PersonalEconomy.dll "$data/Managed/PersonalEconomy.dll";fi
for name in RoR2 BenchClock LobbySurvivors PersonalChests;do cp "/bench/$name.dll" "$data/Managed/$name.dll"; done
export SERVER_PASSWORD=$(cat /proc/sys/kernel/random/uuid)
export PORT=28332 STEAM_QUERY_PORT=28116 STEAM_SERVER_PORT=28117 MAX_PLAYERS=8
export STEAM_HEARTBEAT=0 SERVER_HOSTNAME=EconomyTest GAMEMODE=ClassicRun
envsubst < /app/config.cfg > "$data/Config/server.cfg"
printf 'volume_master 0;\nvolume_music 0;\nvolume_sfx 0;\n' > "$data/Config/config.cfg"
touch "$data/Config/server_pregame.cfg"
export WINEDLLOVERRIDES='winealsa.drv,winepulse.drv='
export SteamAppId=632360 SteamGameId=632360
echo "Isolated server $SIDE"
exec xvfb-run -a -s '-screen 0 1024x768x24' /usr/lib/wine/wine64 "Risk of Rain 2.exe" -batchmode -job-worker-count 2 -nographics -noaudio --disableCrossplay -logFile -
