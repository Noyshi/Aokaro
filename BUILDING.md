# 构建与发布

<!-- Copyright (c) 2026 Noyshi -->

本文面向从源码构建 Aokaro 的贡献者和维护者。

## 环境

- Windows 10 1809+ / Windows 11，x64。
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。只构建桌面程序时不需要 Visual Studio。
- PowerShell 5.1 或 PowerShell 7。
- 构建安装包额外需要：
  - [FluentSetup](https://github.com/TIANLI0/FluentSetup) CLI，默认放在 D:\Cres\Tools\FluentSetup。
  - Obfuscar 2.2.50，默认放在 D:\Cres\Tools\Obfuscar\2.2.50。
  - 安装命令：dotnet tool install Obfuscar.GlobalTool --version 2.2.50 --allow-roll-forward --tool-path D:\Cres\Tools\Obfuscar\2.2.50。

D:\Cres 只放共享工具和缓存；构建中间文件、临时文件、发布目录和安装包都应在仓库的 dist/winui 下。可用 -ToolchainRoot 指向其他工具根目录，但该目录下仍需有 Tools\dotnet\dotnet.exe、Tools\FluentSetup\fsetup.exe 和 Tools\Obfuscar\2.2.50\obfuscar.console.exe。

## 只构建桌面程序

    dotnet build winui/Aokaro.csproj -c Release

调试运行：

    dotnet build winui/Aokaro.csproj -c Debug
    .\winui\bin\Debug\net10.0-windows10.0.19041.0\win-x64\Aokaro.exe

发布自包含目录（不生成安装包）：

    dotnet publish winui/Aokaro.csproj -c Release -r win-x64 --self-contained true -o dist/winui/publish

发布目录必须包含 Aokaro.pri、App.xbf、Aokaro.dll 和 Assets\Fonts\Saira-Regular.ttf。项目文件里的 PublishUnpackagedXamlResources 目标负责把 WinUI 资源补进发布目录。

源码构建的更新检查默认关闭。需要在发布构建中启用时，传入：

    dotnet publish winui/Aokaro.csproj -c Release -r win-x64 --self-contained true ^
      -p:AokaroUpdatesEnabled=true -o dist/winui/publish

更新地址由安装器或构建脚本注入；直接发布不会自动得到可用的更新源。

## 用构建脚本发布

在仓库根目录运行：

    .\winui\build.ps1

脚本会：

1. 校验 winui/Aokaro.csproj 的 <Version>、winui/app.manifest 的 assemblyIdentity.version 和 winui/installer/fluentsetup.json 的 app.version 完全一致。
2. 用 dotnet publish 生成自包含发布目录。
3. 检查 Aokaro.pri、App.xbf、Aokaro.dll 和字体是否齐全，并拒绝散落的提供方图标/二维码图片。
4. 用 Obfuscar 混淆游戏库和 Steam 扫描代码，保存映射表到 dist/winui/obfuscation。
5. 用 FluentSetup 校验并生成 Aokaro-<版本>-Setup.exe，最后执行 inspect --verify。

只发布桌面程序、不生成安装包：

    .\winui\build.ps1 -SkipInstaller

指定工具链或输出目录：

    .\winui\build.ps1 -ToolchainRoot 'D:\Cres' -PublishFolder 'dist\winui\publish' -InstallerFolder 'dist\winui\installer'

PublishFolder 和 InstallerFolder 必须是仓库内的相对路径。脚本拒绝覆盖同版本安装包，因此每次打包前都要递增版本。

## 版本递增

打包前同时修改以下三处，保持版本一致：

- winui/Aokaro.csproj 的 <Version>。
- winui/app.manifest 的 assemblyIdentity.version（例如 0.6.0.0）。
- winui/installer/fluentsetup.json 的 app.version。

发布说明放在 release-notes/v<版本>.md。安装包文件名必须是 Aokaro-<版本>-Setup.exe。

## 更新清单与发布

默认更新清单地址是 https://noyshi.github.io/Aokaro/stable.json，安装包下载地址是：

    https://github.com/Noyshi/Aokaro/releases/download/v<版本>/Aokaro-<版本>-Setup.exe

构建脚本会生成同版本的 Aokaro-<版本>-stable.json。发布顺序：

1. 递增版本并构建安装包。
2. 在 GitHub Releases 创建同版本 Release，上传安装包和发布说明。
3. 确认安装包可以从 Release 下载。
4. 如启用更新检查，把生成的 stable 清单更新到 docs/stable.json 并推送 GitHub Pages。
5. 如需签名，使用经授权的 Authenticode 证书和可信时间戳，并在签名后重新生成清单中的 SHA-256 和字节数。

Fork 或二次分发时，请把 winui/build.ps1 里的默认更新地址、GitHub Release 地址和 publisher 改成自己的信息；不要继续指向 Noyshi 的发布通道。

## 网站

docs/ 是 GitHub Pages 的发布目录，也是网站源文件所在位置。修改后直接提交 docs/ 并推送到默认分支；Pages 会从该目录发布。发布前在本地打开 docs/index.html 检查导航、截图和下载链接。

## 常见问题

- **找不到 dotnet / SDK**：确认 -ToolchainRoot\Tools\dotnet\dotnet.exe 存在，或改用系统 dotnet 直接执行上面的 publish 命令。
- **找不到 fsetup**：安装 FluentSetup 并确认路径；只构建桌面程序可用 -SkipInstaller。
- **同版本安装包已存在**：递增版本后重新构建；不要替换已发布的安装包。
- **发布目录缺少 Aokaro.pri / App.xbf**：确认使用了仓库内的 csproj，并检查 PublishUnpackagedXamlResources 目标是否执行。
- **安装后启动失败**：确认安装包是自包含发布，且目标机没有强制拦截未签名程序；在干净测试机上复现并保留安装日志。
