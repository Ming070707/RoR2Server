# 可选网络服务

基本联机只需要游戏 UDP 端口。下列服务独立运行，默认不会由 Compose 启动。延迟和丢包取决于线路，建议先比较直连和备用入口，再选择实际使用的方式。

| 服务 | 默认入口 | 玩家如何使用 |
| --- | --- | --- |
| [ServerRepair](ServerRepair/relay.py) | UDP 8215 | 原版客户端直接连接该端口。短时缓存和补发仅针对服务器回程。 |
| [UdpRepair](UdpRepair/relay.py) | UDP 8213 | 搭配 XianLink，游戏连接本机 UDP 18212。 |
| [TcpLink](TcpLink/bridge.py) | TCP 8214 | 实验性 TLS/TCP 封装，搭配 XianTcp，游戏连接本机 UDP 18214。丢包时可能增加排队延迟。 |

## 不改客户端的备用入口

Linux 主机安装 Python 3.11 或更新版本。先确认原版客户端可以通过 UDP 直连。按 [systemd 服务模板](ServerRepair/ror2-xian-repair.service) 把 relay.py 安装到 /opt/ror2-xian-repair/，服务文件放到 /etc/systemd/system/。三个模板都支持读取 `/etc/ror2-relays.env`。

```dotenv
ROR2_BIND=127.0.0.1
ROR2_GAME_PORT=27015
ROR2_REFERENCE=
```

`ROR2_BIND` 是本机实际持有的 IPv4 地址，需与游戏的 `BIND_ADDRESS` 一致。公网部署请填写具体网卡地址。游戏端口需与 `PORT` 一致，各入口端口不能重叠。所有转发均以本机游戏为固定目标。不要使用通配地址作为转发目标。

`ROR2_REFERENCE` 留空时只转发，适合先验证端口。要启用回程判断，请填写自己管理或获准探测的参考节点 IPv4。需要系统允许非特权 ICMP ping 套接字。活跃期间的探测间隔为 20 毫秒。参考线路与玩家线路的故障时段不同，可能误判。无法打开探测套接字时会退回直接转发。

```sh
sudo systemctl daemon-reload
sudo systemctl enable --now ror2-xian-repair.service
sudo systemctl status ror2-xian-repair.service
```

仅将所需入口开放给自己的玩家。服务启动后可在同一房间比较直连端口与 8215。修改环境文件后重启对应的转发服务即可。

## 两种需要助手的实验方案

- UDP 服务文件在 [UdpRepair](UdpRepair/ror2-xian-link.service)，运行目录为 `/opt/ror2-xian-link`。服务器和助手分别需要一份相同的 `link.key`，内容为随机 32 字节的 64 位十六进制文本。
- TCP 服务文件在 [TcpLink](TcpLink/ror2-xian-tcp.service)，运行目录为 `/opt/ror2-xian-tcp`。服务器需要独立的 `tcp.key`、服务器证书 `tls.crt` 与私钥 `tls.key`。客户端需要对应的 `tcp.key` 和证书 DER 的 SHA-256 十六进制指纹文件 `cert.sha256`。私钥只留在服务器。
- 各自的 Python 文件和密钥路径见服务模板。凭据须自行生成并通过私有渠道配置。助手的文件放在各自可执行文件旁边，切勿将密钥放进 Git。
- 在 Windows 上用下列命令生成助手，然后将环境变量 `ROR2_SERVER_ADDRESS` 设为自己服务器的公网 IPv4，在同一个终端启动对应助手。连接后按提示在游戏控制台输入本机地址。

```powershell
dotnet publish .\UdpRepair\XianLink.csproj -c Release -o .\output\XianLink
dotnet publish .\TcpLink\XianTcp.csproj -c Release -o .\output\XianTcp
```

离线回归测试可运行 `python -m unittest discover -s ServerRepair -v`。测试使用模拟时钟和套接字，不向公网发包。
