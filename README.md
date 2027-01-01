# Volmica

**[Volmica 1.3.0](https://github.com/Yhmx6/Volmica/releases/tag/v1.3.0) · Windows x64 正式版**　程序和安装器均未签名。本版在 Windows 11 上验收，自带 .NET 10 桌面运行时。安装助手依赖系统的 .NET Framework 4.8。

[便携版 ZIP](https://github.com/Yhmx6/Volmica/releases/download/v1.3.0/Volmica-1.3.0-win-x64-portable.zip)　·　[安装器 EXE](https://github.com/Yhmx6/Volmica/releases/download/v1.3.0/Volmica-1.3.0-win-x64-setup.exe)　·　[源码 ZIP](https://github.com/Yhmx6/Volmica/releases/download/v1.3.0/Volmica-1.3.0-source.zip)　·　[SHA-256](https://github.com/Yhmx6/Volmica/releases/download/v1.3.0/SHA256SUMS.txt)

### [1.3.1 RC 3 · Windows x64 预发布版](https://github.com/Yhmx6/Volmica/releases/tag/v1.3.1-rc.3)

想试用新的深色玻璃、后台索引和空间详情，可以下载下面的预发布版。日常使用可继续选择上方的 **1.3.0 正式版**。

[便携版 ZIP](https://github.com/Yhmx6/Volmica/releases/download/v1.3.1-rc.3/Volmica-1.3.1-rc.3-win-x64-portable.zip)　·　[安装器 EXE](https://github.com/Yhmx6/Volmica/releases/download/v1.3.1-rc.3/Volmica-1.3.1-rc.3-win-x64-setup.exe)　·　[源码 ZIP](https://github.com/Yhmx6/Volmica/releases/download/v1.3.1-rc.3/Volmica-1.3.1-rc.3-source.zip)　·　[SHA-256](https://github.com/Yhmx6/Volmica/releases/download/v1.3.1-rc.3/SHA256SUMS.txt)

- 选择磁盘后可以在后台建立索引。展开进度条的“详情”查看各盘阶段。打开大目录时，先显示已核对的项目，再更新完整列表。
- 在“空间详情”中点“打开文件夹”可进入资源管理器。点“应用与归属”打开第二层，返回时保留原详情。
- “个性化”把明暗模式、壁纸和玻璃选项放到同一页。主题统一为玻璃，保留旧设置的明暗偏好。暗色下减少卡片反光，亮壁纸上的文字更清楚。

**试用前**　程序和安装器均未签名。建议先从托盘退出旧版，把便携包完整解压到新的可写目录。要换用安装版，请先备份资料，再卸载原安装版。此预发布包不支持跨版本直接覆盖。[安装与回退](Docs/使用指南.md#从旧版更新)　·　[本次验证范围](Docs/验证范围.md#rc-131)

### 正式版 1.3.0

**第一次使用**　核对校验值，完整解压便携包到新的可写目录，保留 `portable.mode`。双击 `Volmica.exe`，可以稍后再扫描。按 F1 打开离线指南。已有旧版时，先从托盘退出并备份完整资料目录。请勿直接覆盖旧目录。

**这次更新**　改进多盘搜索、启动和文件变化后的局部刷新。玻璃主题支持窄窗和一屏总览。安装中断后可以用同一安装包和路径重试。跨屏时若缩放异常，请退出后重新打开。刷新用时随文件数量、权限和盘位变化。

[安装和回退](Docs/使用指南.md)　·　[验证范围和已知限制](Docs/验证范围.md)　·　[构建与重建](Docs/现代NET迁移.md)　·　[原生计算库](Native/README.md)　·　[源码公开，限非商业使用](LICENSE.txt)

**Windows 磁盘空间管理工具**　·　原名 Windows 空间管理器

把散落在多块硬盘里的应用、游戏和文件归拢到一张空间地图里。方块面积对应占用大小，跨盘分布也能直接看清——比如微信本体在 C 盘、聊天记录在 D 盘，或者游戏装在好几块盘上时，哪一项最吃空间不用再一层层翻文件夹。

### 核心视图

- **分类与一屏总览**：既能进具体分类逐项查，也能切到「一屏总览」把同类项目放在一起比（演示场景下可同时对比 28 个应用或 17 款游戏，如《地平线 5》与《博德之门 3》合计超 300 GB）。
- **单盘切换**：点一下盘符就能看某块盘的剩余容量与占用结构（如演示中的 D 盘剩余 40 GB）。

### 玻璃主题与自定义

在 **个性化** 页面切换浅色和深色，直接选择预设壁纸、本机图片或纯色。两种模式共用一套壁纸和玻璃效果。可在同一页预览调整，点“应用”保存。

> **演示说明**　以下配图和视频来自较早版本的玻璃主题，部分按钮和布局与当前预发布版有差异。浅色与深色模式都能自选壁纸，切换模式沿用最近应用的同一张图。壁纸不随程序分发。应用和游戏使用真实标识，磁盘、占用与使用记录均为示例。界面按 GiB 显示，D 盘剩余约 40.5 GiB。[数据与图标来源](Docs/预览说明.md)

[历史预发布版 RC 3](https://github.com/Yhmx6/Volmica/releases/tag/v1.3.0-rc.3)　·　[上一正式版 1.2.0](https://github.com/Yhmx6/Volmica/releases/tag/v1.2.0)

[**13 秒动效与切页对照**](https://yhmx6.github.io/Volmica/motion.html)　·　[**观看 84 秒功能演示**](https://yhmx6.github.io/Volmica/)　·　[原版 34 秒](https://yhmx6.github.io/Volmica/#short)　·　[实拍图册](https://yhmx6.github.io/Volmica/#overview)　·　[性能对照](https://yhmx6.github.io/Volmica/性能对照.html)　·　[正式版 v1.2.0](https://github.com/Yhmx6/Volmica/releases/tag/v1.2.0)

[![浅色玻璃主题下的全部磁盘总览](Docs/images/p18-overview.webp)](https://yhmx6.github.io/Volmica/#overview)

### 实拍对照

| 正常浏览 | 一屏总览 |
| --- | --- |
| [![应用正常浏览](Docs/images/p18-apps.webp)](https://yhmx6.github.io/Volmica/#apps) | [![28 个应用一屏总览](Docs/images/p18-apps-all.webp)](https://yhmx6.github.io/Volmica/#apps-all) |
| [![游戏正常浏览](Docs/images/p18-games.webp)](https://yhmx6.github.io/Volmica/#games) | [![17 款游戏一屏总览](Docs/images/p18-games-all.webp)](https://yhmx6.github.io/Volmica/#games-all) |

[应用管理](https://yhmx6.github.io/Volmica/#library)　·　[使用统计](https://yhmx6.github.io/Volmica/#stats)　·　[下载完整版](https://github.com/Yhmx6/Volmica/releases/download/v1.2.0-ui.preview.18/glass-features.mp4)　·　[下载原版短片](https://github.com/Yhmx6/Volmica/releases/download/v1.2.0-ui.preview.18/glass-demo.mp4)　·　[下载 14 张窗口实拍](https://github.com/Yhmx6/Volmica/releases/download/v1.2.0-ui.preview.18/glass-screenshots.zip)

### 换上自己的壁纸

[![浅色玻璃主题的壁纸设置，选择本机图片并调整透明度](Docs/images/p18-light-custom.webp)](https://yhmx6.github.io/Volmica/#light-custom)

查看同一张空间地图在三张自选背景下的效果　[星河](https://yhmx6.github.io/Volmica/#stars-ready)　·　[时钟阁楼](https://yhmx6.github.io/Volmica/#clocks-ready)　·　[暮色窗景](https://yhmx6.github.io/Volmica/#city-ready)。

### 切页与方块配色（预览 20 实测）

工作区会保留列表筛选、选中项和滚动位置。切盘支持中途折返，设置中可关闭动效。玻璃主题下，方块不透明度和色彩浓度都调到 100% 后，分类显示独立实色，应用方块使用图标主色。

在隔离窗口站中，81 次返回已访问页的首帧中位数由预览 19 的 29.43 毫秒降到 2.57 毫秒。首次展开应用分类仍需约 144 毫秒。这里测量的是 WPF 绘制回调。[查看动效样例、测试方法和原始数据](https://yhmx6.github.io/Volmica/motion.html)

### 扫描和运行性能（预览 18）

与预览 17 在同一台电脑上对照，五种自建 NTFS 测试目录的全流程耗时中位数下降 22.6% 至 30.1%。100 万条模拟记录建索引从 40.28 秒缩短到 19.63 秒。该项未计入真实整盘枚举，不能据此估算整盘扫描时间。

大目录新增文件时的累计 CPU 时间增加了 8.3%，刚建库后首次读取摘要与小快照首次保存也有额外开销。[逐轮读数](https://yhmx6.github.io/Volmica/性能对照.html)　·　[方法与边界](Docs/扫描性能与回归验证.md)

### 历史版本 · RC 3 更新内容

- **启动和搜索**　减少总览首次打开时的重复工作，加快旧索引的文件名搜索。加速旧索引仍由你主动选择。
- **取消和退出**　等待数据库写入时可以取消扫描。关闭期间保留待复查目录，搜索取消后丢弃尚未交付的旧结果。
- **资料恢复**　损坏的任务记录单独标记。偏好归属无法确定时，程序会暂停读取使用历史，保留正常应用的标签和原始数据。
- **更新安装**　识别已核对的 RC 1 与公开 RC 2 安装内容，保留已有快捷方式选择。文件不匹配或上次事务未完成时停止跨版更新。

[历史版 1.3.0 RC 3 构建记录](Docs/候选验收.md) · [诊断日志](Docs/使用指南.md#导出诊断日志) · [安装与修复](Docs/使用指南.md#安装与桌面快捷方式) · [上一版 RC 2](https://github.com/Yhmx6/Volmica/releases/tag/v1.3.0-rc.2)

### 历史版本 · Volmica 1.3.0 RC 3 使用方式

从预览 21 起，主程序更名为 `Volmica.exe`。原有的资料库路径、索引身份和单实例机制保持兼容。演示视频与性能数据沿用更名前的版本。

RC 3 的程序和安装包均未签名，需要 .NET Framework 4.8。仅在 Windows 10 22H2 x64（19045）进行隔离验证。Windows 11 和真实安装、升级、卸载尚未实测。程序内版本为 `1.3.0-rc.3`，更新前请从托盘退出旧版并备份完整资料目录。

1. 下载[便携版](https://github.com/Yhmx6/Volmica/releases/download/v1.3.0-rc.3/Volmica-1.3.0-rc.3-win-x64-portable.zip)，核对 [SHA-256](https://github.com/Yhmx6/Volmica/releases/download/v1.3.0-rc.3/SHA256SUMS.txt)，完整解压到新的可写目录，保留 `portable.mode`。
2. 从托盘退出旧版，运行 `Volmica.exe`。便携版在程序旁的 `Data` 保存数据。请保留原目录及数据备份。
3. 选择本机 NTFS 磁盘后开始扫描。F5 更新，F1 打开离线使用说明。点左上角「…」进入个性化和设置。
4. 右击具体项目可移入隐私空间，仅在当前资料库中隐藏。原文件仍在原位，未加密。可在设置中移出。

本机索引和图标识别不需要模型。可选的模型服务默认关闭，发送摘要前会显示预览并要求确认。请勿在公开问题中附上个人数据库、密钥或未脱敏路径。

[从源码构建](Docs/现代NET迁移.md)　·　[版本记录](CHANGELOG.md)　·　[RC 3 验证记录](Docs/验证范围.md)　·　[第三方组件](ThirdParty/关于第三方组件.txt)

### 使用许可

Volmica 的项目代码采用 [PolyForm Noncommercial License 1.0.0](LICENSE.txt)。在许可允许的非商业用途下，可以使用、修改和分发。商业使用须另获授权。分发时应附许可全文或[许可原文网址](https://polyformproject.org/licenses/noncommercial/1.0.0)，并保留许可要求的必要声明。具体条件以许可原文为准。

本项目公开源码，许可限制商业用途。第三方组件遵循[各自的许可](ThirdParty/关于第三方组件.txt)。演示中的应用商标、图标及自选壁纸等素材归各自权利人所有。
