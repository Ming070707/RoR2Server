# RoR2Server · 雨中冒险 2 独立服务器

为 **Steam Windows x64 1.5.1.1 #1257**（Steam Build 27247517）准备的社区服务端。用 PowerShell 和 Mono.Cecil 从自己的原版安装生成服务端副本，使用 Docker、Wine 和 Xvfb 在 x86-64 Linux 上运行。支持同版本原版 Steam 客户端直接加入，无需客户端 Mod。

仓库只提供源码、配置模板和测试。游戏文件、Steam 运行库、房间密码及个人存档由部署者自行保管。请勿把生成的游戏目录、私钥或个人配置提交到仓库。

## 默认玩法

| 功能 | 玩家会看到什么 |
| --- | --- |
| [8 人直连](RoR2Patcher/Program.cs) | 专用服的 UNet 监听上限跟随房间人数，默认 8 人，可配置为 1 至 8 人。 |
| [大厅选人](LobbySurvivors/LobbySurvivors.cs) | 准备前在聊天框发 `！` 查看可用角色，发 `！5` 或 `!5` 选择编号。保留 DLC 权限检查，不改存档。 |
| [个人宝箱](PersonalChests/PersonalChests.cs) | 每人每个支持的箱子可付费开启一次。开箱动画结束后，其他人可以再开。普通掉落仍可让给队友。 |
| [独立金币](PersonalEconomy/PersonalEconomy.cs) | 击杀、开金币桶和拾取金币按归属结算。召唤物击杀追溯到主人。开局资金、任务奖励和月球币沿用游戏规则。 |
| [Boss 奖励](PersonalEconomy/Build/Program.cs) | 通过 BossGroup 生成的物品按参与者直接发到背包，包含本关已阵亡的玩家。各自按原掉落表抽取。 |
| [静默托管](entrypoint.sh) | 无图形和音频设备，默认 2 个 Unity 工作线程。可改成固定 4 线程。 |

普通箱、大箱、隐形箱、分类箱、装备桶、部分钥匙箱和轮盘箱等使用[白名单](PersonalChests/PersonalChests.cs)。轮盘箱由付款人按停。金币桶仍为全场一次。启用谵妄神器时保留原版开箱规则。指挥神器的地面选物界面不适用于直接放进背包的 Boss 道具。没有启用全队自动共享装备。

## 首次启动

1. 在 Windows 准备 PowerShell 7、.NET 9 SDK、.NET 8 运行时和 Docker Desktop（Linux 容器）。需要可用的 Steam 客户端安装和对应版本的原版游戏。首次构建需从 NuGet 还原 Mono.Cecil。
2. 在项目根目录运行以下命令，把游戏路径改成实际安装位置。服务器副本约占 4 GB，运行时容器还会创建一份可写副本。

```powershell
$game = 'E:\SteamLibrary\steamapps\common\Risk of Rain 2'
.\Prepare.ps1 -GamePath $game -CheckOnly
.\Prepare.ps1 -GamePath $game
.\Start-Server.ps1
```

3. 等待 Steam 匿名服务登录、大厅加载和 UDP 监听检查通过。首次准备会生成私有的 `.env` 和随机房间密码。重复运行保留原来的 `.env`。仅在本机查看密码，避免公开粘贴配置或完整日志。
4. 玩家进入游戏主菜单，关闭跨平台联机并在修改后重启游戏。选好自己的档案，按 Ctrl + Alt + 反引号键（Esc 下方）打开控制台。按下面的顺序输入，替换密码及服务器地址。

```text
cl_password "你的房间密码"
connect "127.0.0.1:27015"
```

免密房间在 `.env` 中显式设置 `SERVER_PASSWORD=`，客户端可以省略第一行。有旧密码时先执行 `cl_password ""`。默认只绑定回环地址。异地联机请继续阅读下方的部署步骤。

## 部署到 Linux VPS

在 Windows 上完成准备后，通过私有渠道把下列文件和目录传到同一部署目录。**仅克隆仓库不能直接启动游戏**。

- `Risk of Rain 2/`（包含生成的服务端程序集、lobby-survivors 和 personal-economy）
- `.env`、`docker-compose.yml`、`Dockerfile`、`.dockerignore`、`config.cfg`、`entrypoint.sh`

保留 Linux 脚本的 LF 换行，确保容器用户 UID 10001 可读游戏目录。在 `.env` 设置 `BIND_ADDRESS` 为服务器本机网卡上的 IPv4 地址，按需设置 `PORT`。若通过 NAT 连接，请把公网游戏 UDP 端口转发到实际监听端口。限制入站来源，只开放需要使用的端口。默认关闭公开广播。

```sh
docker compose config --quiet
docker compose up -d --build --force-recreate
docker compose logs --tail 80
```

确认日志包含 `Lobby survivor trials enabled (fixed)`、`Personal chests, individual gold and direct boss rewards enabled` 和 `Loaded scene lobby`。客户端将本机地址换成服务器公网地址和游戏端口。修改配置后需要重建容器，建议在空服时操作。运行 `docker compose down` 可停服。

## 参数与排错

| .env 变量 | 默认值 | 说明 |
| --- | --- | --- |
| BIND_ADDRESS | 127.0.0.1 | Docker 发布端口所用的本机 IP |
| PORT | 27015 | 游戏 UDP 端口 |
| STEAM_QUERY_PORT / STEAM_SERVER_PORT | 27016 / 27017 | 查询和 Steam 服务端口，与游戏端口分开 |
| MAX_PLAYERS | 8 | 1 到 8 |
| SERVER_PASSWORD | 自动生成 | 6 至 64 位字母、数字、下划线或短横线。可显式留空 |
| SERVER_HOSTNAME | Private RoR2 | 房间名 |
| ROR2_JOB_WORKERS | 2 | 固定线程数，或使用 Unity 默认值 `auto` |
| ROR2_LOBBY_TRIALS | 1 | 大厅选人开关 |
| ROR2_PERSONAL_ECONOMY | 1 | 个人宝箱、独立金币和 Boss 直发的组合开关，依赖选人模块和固定线程版本 |
| GAMEMODE | ClassicRun | 优先使用已验证的经典模式 |

- 只想要基础专用服务器时，在干净目录运行 `.\Prepare.ps1 -GamePath $game -BaseOnly`。在旧目录可将两个玩法开关同时设为 0。
- 实验性动态调度见 [WorkerControl](WorkerControl/WorkerPolicy.cs)。先运行 `.\Build-Features.ps1 -BuildAdaptive`，再设置 `ROR2_JOB_WORKERS=adaptive` 和 `ROR2_PERSONAL_ECONOMY=0`。动态调度在 2 到 4 线程之间切换，未证实稳定优于固定 2 线程。
- 游戏更新后请先检查版本。构建工具会检查程序集结构，组合玩法限定此版本。入口脚本校验模块的依赖和哈希，过期模块可能被跳过。遇到问题先检查日志，切勿用客户端 DLL 直接替换服务端成品。
- [构建与验证记录](TESTING.md) · [可选 UDP 回程优化和 TCP 对照](NETWORK.md)

## 来源与许可

基于 [coreep/RoR2Server 的 223d443](https://github.com/coreep/RoR2Server/commit/223d44345641a06bdc839fa643f1b56e67f0ad53)，上游为 [albodin/RoR2Server](https://github.com/albodin/RoR2Server)。服务端项目沿用 [GPL-3.0](LICENSE)。项目使用 [Mono.Cecil](https://github.com/jbevain/cecil) 读取和生成程序集。游戏本体和 Steam 运行库不在本项目的开源许可范围内。
