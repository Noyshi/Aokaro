<!-- Copyright (c) 2026 Noyshi -->
<p align="center">
  <img src="docs/assets/aokaro.png" alt="Aokaro" width="160" height="160">
</p>

<h1 align="center">Aokaro</h1>

<p align="center">Windows x64 上的 Galgame 存档管理工具：定位存档目录、查看匹配文件，并把存档备份到任意位置，换机后再还原。</p>

<p align="center">
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-GPL--3.0-blue.svg" alt="License: GPL-3.0"></a>
  <a href="https://dotnet.microsoft.com/"><img src="https://img.shields.io/badge/.NET-10-512BD4.svg" alt=".NET 10"></a>
  <a href="#下载与安装"><img src="https://img.shields.io/badge/Windows-x64-0078D4.svg" alt="Windows x64"></a>
</p>

> **状态：beta。** 备份、还原和元数据缓存都会改动本机文件。首次使用前请先手动复制一份重要存档；项目不对因使用本工具造成的存档丢失或损坏负责。
>
> 当前源码版本为 **0.5.15**。可安装的版本以 [Releases](https://github.com/Noyshi/Aokaro/releases) 为准。

## 界面预览

| 首页 | 游戏库 |
| :---: | :---: |
| ![Aokaro 首页](docs/assets/home.png) | ![Aokaro 游戏库](docs/assets/library.png) |
| **存档位置** | **作品资料** |
| ![存档位置](docs/assets/locations.png) | ![作品资料](docs/assets/metadata.png) |

## 功能

### 存档定位与备份

- 扫描单款游戏目录、包含多款游戏的上级目录，或从本机 Steam 已安装游戏中选择要导入的作品。
- 按引擎特征查找 Ren'Py、吉里吉里/KAG、NScripter/ONScripter、TyranoScript、Unity、RPG Maker、Wolf RPG、AliceSoft、Artemis、CatSystem2、CMVS、EAGLS、Yuka、Siglus、Ethornell、VersaEngine 等引擎的存档位置。
- 一个游戏有多个候选位置时分别显示标签、路径、文件和状态，可用「多路径」筛选查看。
- 支持手动补充存档目录。备份为独立 ZIP，提交前校验 ZIP 内容和文件数量。
- 还原时先确认目标目录；覆盖同名文件前自动生成一条「还原前备份」，目录中的其他文件保持不变。

### 作品资料

- 支持月幕Galgame（YmGal）、VNDB、CnGal、Steam 和 TouchGal 五个在线来源；也可手动填写名称、简介、封面、背景和角色资料。
- 可开关来源、拖动排序，按顺序检索或混合检索；支持手动匹配来源和作品编号/链接。
- 下载竖版封面、横版背景、简介、角色、会社、类型和简体中文标题，缓存后离线可用。
- 可锁定单款作品的资料、清理未匹配缓存，或移出游戏时一并删除离线资料。

### 游戏库与启动

- 游戏库、最近在玩、收藏、已通关四个入口；最近在玩按游玩状态和最近启动排序，其余视图可按名称、添加时间或发行厂商排序。
- 通过 Aokaro 启动游戏时按进程计时，记录总时长、启动次数和最近启动时间。
- 可编辑显示名称、简介、封面、横版背景和角色资料，并指定启动程序；Steam 库游戏默认由 Steam 启动。
- 启动器、文件夹、存档目录和详情页互相联动；详情页按封面、资料、简介、角色和存档位置分区展示。

### 桌面体验

- C# + 原生 WinUI 3，Mica 背景、原生标题栏和可收起的 NavigationView。
- 跟随 Windows 应用主题；游戏库和详情页使用懒加载封面，减少滚动卡顿。
- 自包含发布，安装包按当前用户安装，不要求目标机器预装 .NET 或 Windows App SDK 运行时。

## 下载与安装

1. 从 [Releases](https://github.com/Noyshi/Aokaro/releases) 下载 Aokaro-<版本>-Setup.exe。
2. 运行安装包。默认安装到 %LOCALAPPDATA%\Programs\Aokaro，不需要管理员权限。
3. 首次启动后选择游戏目录，或从本机 Steam 已安装游戏中选择作品，确认要加入游戏库的内容。
4. 打开游戏详情，检查存档位置后执行备份。建议在游戏关闭时备份。

系统要求：Windows 10 1809 或更高版本 / Windows 11，x64。安装包自带 .NET 和 Windows App SDK 运行库。

## 数据与隐私

- Aokaro 不含遥测、分析或广告 SDK，不会自动上传游戏库、存档或使用记录。
- 只有在你启用相应来源并触发匹配时，程序才会向该来源的 API 发送作品名、来源编号或链接。TouchGal 还需要你自行配置 API Token。
- TouchGal Token 使用当前 Windows 用户的 DPAPI 保护，保存在用户数据目录的 UserData/TouchGal.credential；不会写入日志、安装包或更新清单。
- 更新检查读取 HTTPS 更新清单。源码构建默认关闭更新检查；发布构建可在打包时启用。
- 备份是本地 ZIP 文件，不会上传。元数据缓存在用户数据目录，可在设置中清理。

默认数据目录是安装目录下的 Data。安装器会设置 AOKARO_HOME 和 AOKARO_DATA；便携运行时可自行指定 AOKARO_DATA。设置、备份记录和元数据缓存都在该目录下，具体路径可在「设置」中查看。

## 从源码构建

需要 Windows x64 和 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。只构建桌面程序时不需要 FluentSetup 或 Obfuscar：

    git clone https://github.com/Noyshi/Aokaro.git
    cd Aokaro
    dotnet build winui/Aokaro.csproj -c Release

运行调试构建：

    dotnet build winui/Aokaro.csproj -c Debug
    .\winui\bin\Debug\net10.0-windows10.0.19041.0\win-x64\Aokaro.exe

只发布桌面程序：

    dotnet publish winui/Aokaro.csproj -c Release -r win-x64 --self-contained true -o dist/winui/publish

构建安装包需要 FluentSetup CLI 和 Obfuscar 2.2.50；winui/build.ps1 会统一处理版本校验、发布、混淆和安装器生成。

## 识别规则

| 引擎 | 路径来源 |
| --- | --- |
| Ren'Py | 检查游戏内 saves，从可读脚本、RPYC 编译脚本和 RPA 归档读取用户存档 ID，支持便携模式和环境变量覆盖。运行时生成的存档目录仍需手动添加 |
| 吉里吉里 / KAG | XP3 文件头、启动脚本或标准引擎程序名。读取外置 .cf、可执行文件内嵌 datapath 和安装目录变体，实测作品另有逐款确认的位置 |
| NScripter / ONScripter | 文本脚本或标准 XOR 脚本中的 savedir，或游戏目录内的引擎存档文件 |
| TyranoScript | 读取松散文件或 Electron ASAR 中的配置，识别文件存档；WebStorage 会在 Chromium Local Storage 中校验 projectID 后显示。未校验到的位置可手动添加 |
| Unity | 读取 UnityPlayer.dll 与 `<游戏>_Data/app.info` 中的公司与产品名，定位 `%USERPROFILE%\AppData\LocalLow\<公司>\<产品>`；目录尚未生成时标为待确认 |
| RPG Maker MV / MZ、XP / VX / VX Ace | 读取 `www/js/rpg_core.js`、`System.json` 或 `game.ini`/RGSS 运行库，定位 `save` 或安装目录 |
| Wolf RPG | 根据 `data.wolf` 或 `wolfrpg.dll` 定位 `SaveData`/`save` |
| AliceSoft、Artemis、CatSystem2、CMVS、EAGLS、Yuka、Siglus、Ethornell、VersaEngine | 根据引擎文件和存档特征定位。实测作品使用盘点中的原版、汉化版和用户目录规则 |

底栏的未匹配数字按含可执行文件的目录计数。通用引擎可能同时用于视觉小说和其他类型的游戏；程序使用专用引擎特征，覆盖范围取决于实际游戏版本。存档目录可能在第一次存档后才出现。运行时计算、加密包、第三方引擎和厂商定制可能需要手动关联；没有可靠引擎匹配时会以“未识别”条目保留目录，仍可加入游戏库、自动检索元数据并手动补充存档位置。

扫描只读取文件和静态元数据。备份时检测存档文件变化，校验 ZIP 后再提交备份。内置规则在 [catalog.json](catalog.json)。

## 项目结构

    winui/                  WinUI 3 桌面应用
    catalog.json            内置存档规则
    docs/assets/            README 界面预览图
    winui/Assets/           内嵌图片、字体、来源图标和第三方声明

## 参与贡献

欢迎提交 Issue、Pull Request、存档规则和界面反馈。

- 报告无法识别的游戏时，请附上游戏名称、版本、引擎（如已知）、目录结构和存档路径；不要上传完整游戏或受版权保护的资源。
- 存档规则应尽量给出可复现的目录结构和证据，避免只针对单个机器的绝对路径。

## 许可证与第三方组件

Aokaro 以 **GNU General Public License v3.0 only（GPL-3.0-only）** 发布，见 [LICENSE](LICENSE)。你可以运行、研究、修改和再分发本项目；再分发修改版本时须遵守 GPL 的源码提供和同许可证要求。

第三方运行时、字体、来源图标、元数据服务和游戏素材的许可与商标归属见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

## 上游参考

- Ren'Py [Windows 路径逻辑](https://github.com/renpy/renpy/blob/master/renpy.py) · [存档位置实现](https://github.com/renpy/renpy/blob/master/renpy/savelocation.py) · [RPA 格式](https://github.com/renpy/renpy/blob/master/renpy/loader.py)
- 吉里吉里 Z [命令行与路径](https://wamsoft.github.io/krkrz_dev/en/guide/CommandLine/) · [Windows 引擎源码](https://github.com/krkrz/krkrz/blob/master/base/win32/SysInitImpl.cpp)
- ONScripter [savedir 命令](https://github.com/liruohan399/onscripter-jh/blob/master/ScriptParser_command.cpp) · [脚本格式](https://github.com/liruohan399/onscripter-jh/blob/master/ScriptHandler.cpp)
- TyranoScript [配置](https://github.com/ShikemokuMK/tyranoscript/blob/master/data/system/Config.tjs) · [存储实现](https://github.com/ShikemokuMK/tyranoscript/blob/master/tyrano/libs.js)
- AliceSoft [xsystem4](https://github.com/nunuhara/xsystem4) · [存档格式工具](https://github.com/nunuhara/alice-tools)

感谢所有提供游戏样本、路径反馈、翻译和测试帮助的玩家与维护者。
