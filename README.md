# 轻递 (QingDi)

手机拍照、截图后，电脑弹出缩略图预览，点击「复制」或「下载原图」时才传输原文件。不依赖公共中继、云服务、NectarLink 或 OPPO 互联。

## 特点

- **按需传原图**：平时只发送小缩略图；HEIC 在点击复制时由手机转成高质量 JPEG 写入 Windows 剪贴板，下载原图则保留原始字节。
- **直连加密**：TLS 加密连接，电脑主动连接手机，首次连接核对两端相同的 12 位配对码，之后绑定证书指纹。只接受内网地址连接，电脑无需开放监听端口。
- **两种网络用法**：局域网或手机热点下直接连接；校园网有 AP 隔离时，可点 Windows 端「开启直连」建立 Wi-Fi Direct，同时保留原 WLAN 上网。由于安卓对部分 P2P 监听套接字的回程路由限制，Wi-Fi Direct 下采用电脑监听、手机主动连电脑的方向（在手机轻递点「手机主动连电脑」）。
- **普通文件**：在手机文件管理中选择「分享 → 轻递」，或使用相册多选分享，无需「所有文件管理」权限。
- **隐私**：不读取通知、通讯录、通话记录，不申请无障碍权限，不自动上传任何内容。

## Release 附件

- `QingDi.apk`：Android 11 及以上。
- `QingDi.exe`：Windows 10/11 x64，需要 .NET 10 桌面运行时。

## 使用步骤

1. 手机安装并打开「轻递」，授予图片和通知权限，点击「开启轻递」。
2. 局域网/热点互通时：Windows 运行 `QingDi.exe` 输入手机地址点「连接手机」。Wi-Fi Direct 下：点「开启直连」建立直连后电脑自动监听，手机轻递点「手机主动连电脑」即可（首次使用若系统提示防火墙，允许局域网访问）。
3. 核对电脑提示的配对码与手机屏幕上的 12 位数字一致，在手机点击「一致，允许连接」。
4. 允许轻递后台运行并关闭电池优化。之后拍照或截图，电脑右下角会出现预览卡片。

## 本地构建

- Windows：`dotnet publish desktop/QingDi.csproj -r win-x64 --self-contained false -c Release -p:PublishSingleFile=true -o out/Windows`
- Android：`powershell -ExecutionPolicy Bypass -File build-phone.ps1`（JDK 17+ 与 Android SDK 35）
- 端到端测试：`powershell -ExecutionPolicy Bypass -File tests/run.ps1`（使用合成图片，不访问真实相册或剪贴板）
