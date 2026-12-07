# 私人组网 · 公开版

用自己的服务器把 Windows 电脑、Android 和 Windows 控制端接进同一个账号私网。账号服务发放私网配置，EasyTier 负责连接，Sunshine 和 Moonlight 负责桌面串流。

## 下载

从 [GitHub Releases](https://github.com/pigpighub/private-network-public/releases) 下载。

| 组件 | 安装包 | 源码 |
| --- | --- | --- |
| Windows 被控端 | Private-Network-Windows-x64 ZIP | [Windows](windows/) |
| Android 控制端 | Moonlight-VPlus APK | [Android](android/) |
| Windows 控制端 | Private-Network-Controller-x64 ZIP | [Windows 控制端](windows/Controller.cs) |
| Linux 服务端 | Private-Network-Server TAR.GZ | [账号门户](portal/) · [中继](relay/) · [部署](server/) |

## 开始使用

1. 按[服务端说明](server/README.md)部署 Linux 服务，生成负责人邀请码并注册。
2. 在被控电脑解压 Windows 被控端，运行 Private-Network.exe，填写服务器 HTTPS 地址和账号。
3. 在 Android 的组网面板或 Windows 控制端填同一地址，登录同一账号，再选择电脑。Windows 控制端入口是 Private-Network-Controller.exe，完整解压后使用。

各端单独安装。Android 使用自己的应用标识，已有软件可以一起留在设备上。自建服务端生成自己的密钥和邀请码。

[构建与上游源码](SOURCES.md) · [版本记录](CHANGELOG.md) · [许可证](LICENSE)
