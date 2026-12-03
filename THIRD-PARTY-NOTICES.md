# 第三方组件与素材声明

<!-- Copyright (c) 2026 Noyshi -->

Aokaro 以 GPL-3.0-only 发布，但下列组件、字体、图标和服务素材仍归各自权利人所有，并适用各自的许可证或条款。本文件不是法律意见；如果本表与随附的许可证原文冲突，以许可证原文为准。

完整的许可证和通知文本随源码及安装包放在 winui/Assets/Notices/ 下。发布时不要删除这些文件。

## 运行时与库

| 组件 | 版本/来源 | 许可证 | 通知文件 |
| --- | --- | --- | --- |
| .NET Runtime | 10 | MIT | DotNet-LICENSE.txt、DotNet-THIRD-PARTY-NOTICES.txt |
| Windows App SDK | 2.7.0 | MIT | WindowsAppSDK-LICENSE.txt、WindowsAppSDK-NOTICE.txt |
| WinUI 3 | 随 Windows App SDK | MIT | WinUI-NOTICE.txt |
| C++/WinRT | 随 Windows SDK/App SDK | MIT | CppWinRT-MIT.txt |
| SkiaSharp | 4.158.0 | MIT | SkiaSharp-LICENSE.txt、SkiaSharp-THIRD-PARTY.txt |
| Skia | 随 SkiaSharp | BSD-3-Clause | SkiaSharp-THIRD-PARTY.txt |
| WebView2 | 随 Windows App SDK | Microsoft 软件许可条款 | WebView2-LICENSE.txt、WebView2-NOTICE.txt |
| System.Numerics.Tensors | 随 .NET | MIT | System-Numerics-Tensors-LICENSE.txt、System-Numerics-Tensors-THIRD-PARTY.txt |
| Zstandard | 随依赖 | BSD-3-Clause | Zstandard-BSD.txt |
| Windows ML | 随 Windows App SDK | Microsoft 软件许可条款 | WindowsML-LICENSE.txt、WindowsML-ThirdParty.txt |

SkiaSharp 的原生库可能包含额外的第三方代码，完整列表以 SkiaSharp-THIRD-PARTY.txt 为准。

## 构建与安装工具

以下工具用于构建或生成安装包，不作为 Aokaro 源码的一部分再分发：

| 工具 | 版本 | 许可证 |
| --- | --- | --- |
| FluentSetup | 构建时使用 | MIT（见 FluentSetup-MIT.txt、FluentSetup-ThirdParty.txt） |
| Obfuscar | 2.2.50 | MIT |

安装包可能包含 FluentSetup 生成的安装器存根及其运行时组件；这些组件的许可文本随安装包或上述通知文件提供。

## 字体

| 字体 | 用途 | 许可 |
| --- | --- | --- |
| MiSans（多字重） | 界面中文/多语言字形 | 小米 MiSans 字体许可，全文见 MiSans-License.pdf |
| Saira | 数字、拉丁标题和界面强调 | SIL Open Font License 1.1，见 Saira-OFL.txt |

字体文件随应用一起分发，但不得单独售卖、重新授权或作为字体产品再分发。MiSans 的具体允许范围以 PDF 原文为准。

## 来源图标与名称

winui/Assets/Providers/ 下的 Cn、Steam、TouchGal、Vn、Ym 图标用于标识对应的元数据来源，分别属于其服务提供方。图标不适用 GPL-3.0；Aokaro 与这些服务没有隶属或背书关系。

月幕Galgame（YmGal）、VNDB、CnGal、Steam、TouchGal 等名称和商标归各自权利人所有。代码中出现的名称仅用于说明数据来源和兼容性。

## 游戏素材与元数据

- 游戏封面、背景、角色图、简介、会社和类型信息由各来源 API 返回，版权归游戏发行商、开发商或原权利人所有。
- Aokaro 不随源码分发游戏本体、立绘、音乐、存档或破解补丁；运行时下载的封面仅缓存在本机供界面展示。
- 用户自行上传的封面、背景和角色图片由用户提供，Aokaro 仅在本机保存和展示。
- 用户应遵守所在地区法律和各来源的服务条款；不要用本工具批量抓取、再分发或商业利用受版权保护的内容。
- 截图 docs/assets/ 中的游戏画面和封面仅用于介绍 Aokaro 的功能，版权归各自权利人所有。

## 游戏引擎与兼容性

Ren'Py、吉里吉里/KAG、NScripter/ONScripter、TyranoScript、AliceSoft、Artemis、CatSystem2、CMVS、EAGLS、Yuka、Siglus、Ethornell、VersaEngine 等名称用于说明存档识别范围。Aokaro 与这些引擎的维护者没有隶属关系，也不分发引擎代码。

## 再分发者注意事项

如果你分发修改版或安装包：

- 保留 LICENSE、NOTICE 和 winui/Assets/Notices/ 下的全部许可文本。
- 遵守 GPL-3.0-only 的源码提供要求。
- 替换 Aokaro 名称和图标，避免与官方发布混淆，见 TRADEMARK.md。
- 不要把 Noyshi 的更新地址、签名密钥或发布通道改成你自己的之后继续沿用官方名称。
- 自行确认所用字体、图标和安装器组件的许可适用于你的分发方式。
