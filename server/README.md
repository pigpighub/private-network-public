# 部署组网服务

需要 Python 3.11、Linux、EasyTier 2.6.4 和一个能签发 HTTPS 证书的域名。示例把门户和协调节点放在同一台服务器。

1. 下载并解压 [EasyTier 官方 Linux 包](https://github.com/EasyTier/EasyTier/releases/tag/v2.6.4)，把 easytier-core 放进 PATH。复制 coordinator.toml.example 为 coordinator.toml，运行 `easytier-core -c server/coordinator.toml`。公网放行 TCP 和 UDP 11010。
2. 在仓库或服务端包顶层运行 `python3 -m venv .venv`、`.venv/bin/pip install -r portal/requirements.txt`。设置 `MESH_PEERS="tcp://mesh.example.com:11010 udp://mesh.example.com:11010"`，域名替换为自己的服务器。用 `.venv/bin/python -m server.manage init` 初始化本地数据库和密钥，再用 `.venv/bin/python -m server.manage owner-invite` 生成负责人邀请码。
3. 运行 `.venv/bin/python -m server.manage serve`。按 Caddyfile.example 将 HTTPS 反向代理到 127.0.0.1:18787。浏览器打开 `https://mesh.example.com/join/` 注册。客户端填写 `https://mesh.example.com`。

用进程管理器长期运行协调节点及账号门户，并为账号门户保存 MESH_PEERS。可用 MESH_STATE_DIR 指定数据路径，默认是当前服务账号的 `~/.local/share/private-network`。更换服务器时备份此目录。

## 可选 WebSocket 中继

在中继机上为 RELAY_STATE 建立仅服务账号可读的数据目录，将同一部署的 relay.key 放入。设置 RELAY_ACCOUNT_ENDPOINT 为 `https://mesh.example.com/join/relay`，RELAY_PORT 为 18091，再运行 `python3 relay/hk_relay.py`。可用 RELAY_CORE 指定 easytier-core 的位置。用 Caddyfile.example 配置中继域名，在门户进程设置 `MESH_RELAY_URL=wss://relay.example.com` 后重启门户。

## 验证

运行 `python -m unittest discover -s portal` 执行邀请码、账号隔离和设备登录的测试。使用两个设备登录同一账号，从控制端连一次被控端，再在 Windows 的「查看连接」检查当前链路。
