## Windows 空间管理器

把散落在多块硬盘里的应用、游戏和文件归拢到一张空间地图里。方块面积对应占用大小，跨盘分布也能直接看清——比如微信本体在 C 盘、聊天记录在 D 盘，或者游戏装在好几块盘上时，哪一项最吃空间不用再一层层翻文件夹。

### 核心视图

- **分类与一屏总览**：既能进具体分类逐项查，也能切到「一屏总览」把同类项目放在一起比（演示场景下可同时对比 28 个应用或 17 款游戏，如《地平线 5》与《博德之门 3》合计超 300 GB）。
- **单盘切换**：点一下盘符就能看某块盘的剩余容量与占用结构（如演示中的 D 盘剩余 40 GB）。

### 玻璃主题与自定义

支持浅色和深色模式下的独立壁纸。进入 **个性化 → 壁纸设置 → 自定义** 选本机图片后，可单独调节背景模糊、磨砂强度和玻璃透明度；在深色夜景底图下，数值与层级依然保持可读。

> **演示说明**　截图和视频均来自玻璃主题的实际窗口。浅色与深色模式都能自选壁纸，切换模式沿用最近应用的同一张图。壁纸不随程序分发。应用和游戏使用真实标识，磁盘、占用与使用记录均为示例。界面按 GiB 显示，D 盘剩余约 40.5 GiB。[数据与图标来源](Docs/预览说明.md)

[**下载预览 20 · 便携版**](https://github.com/Yhmx6/windows-space-manager/releases/download/v1.2.0-ui.preview.20/SpaceManager-1.2.0-ui.preview.20-win10-x64-portable.zip)　·　[**13 秒动效与切页对照**](https://yhmx6.github.io/windows-space-manager/motion.html)　·　[**观看 84 秒功能演示**](https://yhmx6.github.io/windows-space-manager/)　·　[原版 34 秒](https://yhmx6.github.io/windows-space-manager/#short)　·　[实拍图册](https://yhmx6.github.io/windows-space-manager/#overview)　·　[性能对照](https://yhmx6.github.io/windows-space-manager/性能对照.html)　·　[正式版 v1.2.0](https://github.com/Yhmx6/windows-space-manager/releases/tag/v1.2.0)

[![浅色玻璃主题下的全部磁盘总览](Docs/images/p18-overview.webp)](https://yhmx6.github.io/windows-space-manager/#overview)

### 实拍对照

| 正常浏览 | 一屏总览 |
| --- | --- |
| [![应用正常浏览](Docs/images/p18-apps.webp)](https://yhmx6.github.io/windows-space-manager/#apps) | [![28 个应用一屏总览](Docs/images/p18-apps-all.webp)](https://yhmx6.github.io/windows-space-manager/#apps-all) |
| [![游戏正常浏览](Docs/images/p18-games.webp)](https://yhmx6.github.io/windows-space-manager/#games) | [![17 款游戏一屏总览](Docs/images/p18-games-all.webp)](https://yhmx6.github.io/windows-space-manager/#games-all) |

[应用管理](https://yhmx6.github.io/windows-space-manager/#library)　·　[使用统计](https://yhmx6.github.io/windows-space-manager/#stats)　·　[下载完整版](https://github.com/Yhmx6/windows-space-manager/releases/download/v1.2.0-ui.preview.18/glass-features.mp4)　·　[下载原版短片](https://github.com/Yhmx6/windows-space-manager/releases/download/v1.2.0-ui.preview.18/glass-demo.mp4)　·　[下载 14 张窗口实拍](https://github.com/Yhmx6/windows-space-manager/releases/download/v1.2.0-ui.preview.18/glass-screenshots.zip)

### 换上自己的壁纸

[![浅色玻璃主题的壁纸设置，选择本机图片并调整透明度](Docs/images/p18-light-custom.webp)](https://yhmx6.github.io/windows-space-manager/#light-custom)

查看同一张空间地图在三张自选背景下的效果　[星河](https://yhmx6.github.io/windows-space-manager/#stars-ready)　·　[时钟阁楼](https://yhmx6.github.io/windows-space-manager/#clocks-ready)　·　[暮色窗景](https://yhmx6.github.io/windows-space-manager/#city-ready)。

### 预览 20 · 切页与方块配色

工作区会保留列表筛选、选中项和滚动位置。切盘支持中途折返，设置中可关闭动效。玻璃主题下，方块不透明度和色彩浓度都调到 100% 后，分类显示独立实色，应用方块使用图标主色。

在隔离窗口站中，81 次返回已访问页的首帧中位数由预览 19 的 29.43 毫秒降到 2.57 毫秒。首次展开应用分类仍需约 144 毫秒。这里测量的是 WPF 绘制回调。[查看动效样例、测试方法和原始数据](https://yhmx6.github.io/windows-space-manager/motion.html)

### 扫描和运行性能（预览 18）

与预览 17 在同一台电脑上对照，五种自建 NTFS 测试目录的全流程耗时中位数下降 22.6% 至 30.1%。100 万条模拟记录建索引从 40.28 秒缩短到 19.63 秒。该项未计入真实整盘枚举，不能据此估算整盘扫描时间。

大目录新增文件时的累计 CPU 时间增加了 8.3%，刚建库后首次读取摘要与小快照首次保存也有额外开销。[逐轮读数](https://yhmx6.github.io/windows-space-manager/性能对照.html)　·　[方法与边界](Docs/扫描性能与回归验证.md)

### 使用预览版

1. Windows 10 22H2 x64，.NET Framework 4.8。下载[未签名的便携预览版](https://github.com/Yhmx6/windows-space-manager/releases/tag/v1.2.0-ui.preview.20)，完整解压到新的可写目录，保留 `portable.mode`。
2. 从托盘退出旧版，运行 `SpaceManager.exe`。便携版在程序旁的 `Data` 保存数据。请保留原目录及数据备份。
3. 选择本机 NTFS 磁盘后开始扫描。F5 更新，F1 打开离线使用说明。点左上角「…」进入个性化和设置。
4. 右击具体项目可移入隐私空间，仅在当前资料库中隐藏。原文件仍在原位，未加密。可在设置中移出。

本机索引和图标识别不需要模型。可选的模型服务默认关闭，发送摘要前会显示预览并要求确认。请勿在公开问题中附上个人数据库、密钥或未脱敏路径。

[从源码构建](Docs/开发说明.md)　·　[版本记录](CHANGELOG.md)　·　[测试与边界](Docs/验证范围.md)　·　[第三方组件](ThirdParty/关于第三方组件.txt)

本仓库公开项目源码，暂未指定项目级开源许可证。第三方组件及示例中的商标、图标各有其权利归属。
