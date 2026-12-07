# 源码与构建

递归克隆公开仓库。Android 的原生子项目由 Git 子模块固定。需要更新子模块时，先在隔离构建环境完成编译和实机检查。

## Windows

- Windows x64 与 .NET Framework 4.x 自带 C# 编译器。解压 [EasyTier 2.6.4 Windows x64](https://github.com/EasyTier/EasyTier/releases/tag/v2.6.4)，准备目录中的运行库及许可证，作为 Build-Windows.ps1 的 EasyTierDirectory。
- Build-Windows.ps1 另需原版 Foundation Sunshine v2026.1031 Windows 安装器和本项目的 SunshineCaptureBinary。Foundation 基线为 [204a9682](https://github.com/AlkaidLab/foundation-sunshine/commit/204a96826606b3a34cf2cd813aed0f0a9bba7db0)，加 [直采与固定帧率补丁](windows/foundation-sunshine-2060.patch)。使用上游 Windows CMake 构建流程、Windows AMD64 FFmpeg、Boost 1.92.0 和 OpenSSL 3.6.2。发布的 Windows 包内含对应已校验二进制。自行编译的程序需要同步更新 Build-Windows.ps1 和 SunshineHost.cs 的 SHA-256。
- 用 build/Build-Controller.ps1 把上述 Windows 应用与官方 [Moonlight Qt 6.2.0 x64 便携包](https://github.com/moonlight-stream/moonlight-qt/releases/tag/v6.2.0) 一起打包。控制端的组网、主机选择和账号配对实现在本仓库，Moonlight Qt 未修改，配套上游源码列为发布附件。

## Android

- 安装 JDK 17、Android SDK 36、Build Tools 36.0.0、NDK 28.2.13676358 和 CMake 3.22.1。使用 build/Build-Android.ps1，传入子模块 android/third-party/moonlight-audio-haptics 路径及自己的 Android 签名环境变量。
- Android 源自 [Moonlight V+](https://github.com/qiin2333/moonlight-vplus)，公开仓库包含本版应用源码和子模块锁定引用。
- EasyTier Android 组网库基于 [8428a89d](https://github.com/EasyTier/EasyTier/commit/8428a89d)，加 [实时转发](android/patches/easytier-8428a89d-live-forwards.patch) 和 [UDP 缓冲](android/patches/easytier-8428a89d-udp-buffer.patch) 补丁。使用对应 Android NDK，执行 `cargo ndk -t arm64-v8a build --release --locked -p easytier-ffi -p easytier-android-jni`。可用自己构建的同 ABI 库替换 android/app/src/main/jniLibs 下的预编译库，再构建 APK。
- 公开附件的未签名本地构建二进制以同长度中性路径替换了编译机绝对路径。重建可用编译器路径重映射。APK 在打包时签名。

## 许可证

本项目发布源码使用 GPL-3.0，第三方组件保留各自许可证。Moonlight V+ 与 Moonlight Qt 使用 GPL-3.0，EasyTier 使用 LGPL-3.0，Foundation Sunshine 使用 GPL-3.0，Moonlight Audio Haptics 使用 Apache-2.0。对应依赖的声明以各组件源码和发行包为准。
