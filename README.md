<p align="center">
  <img src="docs/assets/aokaro.png" width="96" alt="Aokaro">
</p>

<h1 align="center">Aokaro</h1>

<p align="center">面向 Windows x64 的 Galgame 存档定位与管理工具</p>

<p align="center">
  <a href="https://github.com/Noyshi/Aokaro/releases/latest"><img alt="release" src="https://img.shields.io/github/v/release/Noyshi/Aokaro?label=release&color=5b8def&style=flat-square"></a>
  <a href="https://github.com/Noyshi/Aokaro/releases"><img alt="downloads" src="https://img.shields.io/github/downloads/Noyshi/Aokaro/total?label=downloads&color=4caf50&style=flat-square"></a>
  <img alt="platform" src="https://img.shields.io/badge/platform-Windows%20x64-0078d4?style=flat-square">
  <img alt="license" src="https://img.shields.io/badge/license-Proprietary-ffa500?style=flat-square">
  <a href="https://noyshi.github.io/Aokaro/"><img alt="website" src="https://img.shields.io/badge/website-online-5b8def?style=flat-square"></a>
</p>

---

Aokaro 帮你找出 Galgame 的存档目录，查看匹配到的文件，并备份或还原存档。可以集中查看不同硬盘和 Steam 游戏库的存档，也能从游戏卡片直接启动游戏。

> 本仓库不包含源代码。程序本体暂时不公开源代码，只发布安装包与更新日志。

## 界面预览

<p align="center">
  <img src="docs/assets/library.jpg" width="100%" alt="游戏库">
</p>

<p align="center">
  <img src="docs/assets/locations.jpg" width="49%" alt="存档识别">
  <img src="docs/assets/backups.jpg" width="49%" alt="备份与还原">
</p>

## 功能

- **定位与查看存档** — 根据游戏引擎和文件特征查找存档，查看匹配的文件。同一游戏有多个存档位置时分别列出，也可以手动补充路径。
- **备份与还原** — 将存档打包成 ZIP，按时间查看备份记录。还原时可指定目标目录，覆盖同名文件前会先备份。
- **管理游戏来源** — 添加多个游戏目录、Steam 库或单个游戏文件夹，确认入库后集中管理它们的存档。
- **游戏启动** — 游戏卡片附带启动入口，首次选择启动程序后会记住该选择。

> 引擎兼容性仍在测试中，部分引擎或游戏版本可能暂时无法识别。如果某款游戏没有识别到，或检测不到存档，请通过软件内「关于 → 报告错误」反馈游戏名称和版本。

## 系统要求

- Windows 10 / 11，64 位
- 不需要 .NET 运行时或其它依赖，安装包自带

## 更新日志

版本变更见 [Releases](../../releases)。

## 反馈

- 应用内「关于」页 → 报告错误 / 建议功能
- 邮箱：Noyshi@foxmail.com

## 许可

详见 [LICENSE](LICENSE)。

---

<p align="center"><sub>© 2026 Noyshi</sub></p>
