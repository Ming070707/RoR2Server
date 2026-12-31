# 构建与验证

测试基线为原版 Windows Steam 1.5.1.1 #1257，Steam Build 27247517。发布时使用 PowerShell 7、.NET SDK 9.0.301、.NET 8 运行时和 Mono.Cecil 0.11.6。

## 生产副本

```powershell
$game = 'E:\SteamLibrary\steamapps\common\Risk of Rain 2'
.\Prepare.ps1 -GamePath $game
.\Test-Patcher.ps1 -GamePath $game
docker compose config --quiet
python -m unittest discover -s ServerRepair -v
```

基础补丁检查每个目标方法及所需指令，只生成 `RoR2.Server.dll`。组合构建依次加入选人、个人宝箱和个人经济。启动容器时以只读方式挂载副本，在容器内检查每层依赖的 SHA-256，然后将最终程序集写入容器的可写目录。

下列指纹来自已运行的固定 2 线程、8 人、开启全部玩法模块的服务器。发布前从独立目录用原版游戏重建，四个文件逐项一致。源码或工具链变化后，应重新运行结构检查，不能仅用旧指纹判断新版本是否正确。

| 文件 | SHA-256 |
| --- | --- |
| RoR2.dll | `e064c661aa4101b7eb7dfe1e885aa83acd6e78d959efa1806b1adbf82ef425bc` |
| LobbySurvivors.dll | `24fc355bce488a24e91b98e40e08c60639096dd2f6180c462688e188f45ebb50` |
| PersonalChests.dll | `0988ac51218c1bd82c27e118637e58d0d9df8b601d5233b573e3235905be3f0a` |
| PersonalEconomy.dll | `85490719944371602374baf3924ff37c7382bbf3ea19dde3c6ddbd395b610627` |

可以读取 `Risk of Rain 2\personal-economy\SHA256SUMS` 对照这些文件。修改 C# 功能模块后执行 `.\Build-Features.ps1`，重新生成组合版本。

## 开发测试

生成测试程序集和可选的动态线程控制器，再检查新增调用、网络字段、原版逻辑和测试钩子隔离。

```powershell
.\Build-Features.ps1 -IncludeTest -BuildAdaptive
.\PersonalChests\Verify.ps1
.\PersonalEconomy\Verify.ps1
.\PersonalChests\Probe.ps1
.\PersonalEconomy\Probe.ps1
```

测试版放在 `output` 下，禁止将测试版或 BenchClock 复制到生产目录。可选的双容器对照测试要求启动 Docker Desktop、存在 `desktop-linux` 上下文和足够的内存。先完成上述构建，再依次运行以下命令。实验容器使用独立名称和禁用网络的环境。

```powershell
docker compose build
.\PersonalChests\Test.ps1
.\PersonalEconomy\Test.ps1
```

## 验证边界

已检查补丁生成、异常输入拒绝、动态线程策略、玩法模块注入、两种网络助手编译、Compose 配置和回程队列的 6 个离线用例。发布过程没有重启在线服务器或再次组织八人整局测试。跨平台、其他构建、第三方客户端 Mod 和各类特殊试炼不在本次兼容保证范围内。
