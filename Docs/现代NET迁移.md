# Volmica · .NET 10 构建与验证

此分支以 `3be838a` 的 .NET Framework 4.8 版为对照，保留 WPF、Windows Forms 托盘、Windows x64、SQLite 和 Windows 10 22H2 的启动门槛。项目使用 `net10.0-windows10.0.19041.0` 选择 WinRT API，实际最低系统版本仍由 DesktopWindows 检查。当前预发布版为 `1.3.1-rc.3`，正式版源码保留在 [v1.3.0](https://github.com/Yhmx6/Volmica/tree/v1.3.0)。

## 构建

安装 [Windows x64 .NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 和 PowerShell 7。仓库的 global.json 指定 SDK 10.0.405，隔离验证按同一版本检查。可用独立 SDK 目录，把下面的 `$dotnet` 改为相应可执行文件的绝对路径。无需卸载 .NET Framework。

在仓库根目录的 PowerShell 中生成离线帮助，再按锁文件恢复依赖和编译。

```powershell
$dotnet = (Get-Command dotnet.exe).Source
& .\Docs\MakeGuide.ps1
& $dotnet restore Tests\Tests.csproj --configfile NuGet.Config --locked-mode
& $dotnet build Tests\Tests.csproj --no-restore -c Release
```

主程序的开发构建位于 `SpaceManager\bin\x64\Release\net10.0-windows10.0.19041.0`。它需要 .NET 10 Windows Desktop Runtime。入口是 Volmica.exe，应用代码位于 Volmica.dll，保留同目录的依赖及 runtimes 子目录。仅用宿主 EXE 的指纹不能识别源代码版本，还需核对 DLL。

## 便携试用

```powershell
& .\Build.ps1 -DotNet $dotnet -PortableOnly
```

此命令生成带运行时的 win-x64 多文件包和逐文件清单，默认执行无窗口检查。输出位于 `dist\<版本>-net10`。每次使用全新的输出目录。不要覆盖既有便携目录。保留 portable.mode 标记，资料位于该副本的 Data 目录。首次验证请使用空白目录或可丢弃的自建样本。回到旧版时关闭试验版，继续使用原有程序及其原资料目录。

### 可选的启动优化

使用 `& .\Build.ps1 -DotNet $dotnet -PortableOnly -ReadyToRun` 生成独立的 `dist\<版本>-net10-r2r`。脚本先按测试项目原锁文件构建，再在产品还原与发布时启用 [ReadyToRun](https://learn.microsoft.com/dotnet/core/deploying/ready-to-run)。离线源还需包含与运行时配套的 Microsoft.NETCore.App.Crossgen2.win-x64（当前为 10.0.16）。切换两种发布方式时请重新还原。

此选项预编译应用和部分依赖，保留分层编译及原始 WinRT 投影。预编译包通过运行时配置关闭旧的反射式首屏预热。常规构建不变。比较时应使用同一版本的自包含运行时、同样的合成索引和窗口尺寸，分别记录进程启动至完整地图可交互的时间、内存及包体。WPF 渲染回调间隔不能用来推断显示器实际帧率。

## 混合构建和安装器

纯托管构建不依赖 Rust。混合版本在构建时显式绑定本机库，参考[计算库说明](../Native/README.md)。以下命令使用与已编译 DLL 相同的 Rust 工具链。安装助手使用 .NET Framework 4.8 引用程序集编译，向导使用 Unicode NSIS 3.13。桌面主程序与安装辅助程序各自使用自己的运行时。

```powershell
$sourceRoot = (Resolve-Path .).Path
$env:CARGO_ENCODED_RUSTFLAGS = @("--remap-path-prefix=$sourceRoot=/_/src",'-C','link-self-contained=yes','-C','link-arg=-Wl,--no-insert-timestamp') -join [char]31
cargo test --manifest-path Native/Cargo.toml --release --locked --offline
cargo build --manifest-path Native/Cargo.toml --release --locked --offline
$kernel = (Resolve-Path 'Native/target/release/volmica_kernel.dll').Path
$notices = Join-Path (rustc --print sysroot) 'share/doc/rust'
$nsis = (Get-Command makensis.exe).Source
& .\Build.ps1 -DotNet $dotnet -ReadyToRun -VolmicaKernel $kernel -RustNotices $notices -MakeNSIS $nsis
```

- 若使用独立包缓存，传入 `-FrameworkReferences` 指向 Microsoft.NETFramework.ReferenceAssemblies.net48 1.0.3 的 `build\.NETFramework\v4.8`。默认使用 NuGet 缓存中的该目录。离线还原可显式传入 `-OfflineSource`。请按仓库锁文件和 global.json 使用匹配的 SDK。
- 混合包产物目录附带 `-hybrid`。只有提供 `-MakeNSIS` 且未要求 `-PortableOnly` 时才额外生成安装器。先从 SDK 发布文件清单核对原生库和运行时依赖，再逐个嵌入程序和声明。安装清单排除 `portable.mode`，辅助程序校验后由安装事务移入目标。应用与运行时均不裁剪，不合并为单文件。更新 .NET 运行时时需要重新构建自包含包。
- 安装事务按清单处理文件和语言目录，在失败时保留或恢复旧程序和入口。只支持已知旧版及完整核对过的先前发行包，拒绝不匹配的同号构建。若为历史 1.3.0 RC 3 修订版定制 1.3.0 升级包，先逐项核实原程序、说明和组件，再通过 `-VerifiedLocalPredecessor` 绑定该版 19 个文件的组合指纹。带本机例外的输出目录另附 `-local`，仅用于本机。不要把这个参数加入公共构建。
- 先从托盘退出并备份完整资料目录。回退时先卸载新程序，再恢复与旧程序相符的资料副本。请保留目录旁的事务记录，使用同一安装包恢复中断的操作。安装器不处理用户资料库。用户设置和数据兼容性要独立验证。
- 文件名以本次发布清单为准，构建时使用新的输出目录以避免上次产物混入。参见 [Microsoft 自包含部署](https://learn.microsoft.com/en-us/dotnet/core/deploying/)、[NSIS File 指令](https://github.com/NSIS-Dev/Documentation/blob/main/docs/Commands/File.md)、[.NET SDK 重复发布与本机库问题](https://github.com/dotnet/sdk/issues/52151)。该问题用于说明复核文件清单的必要性，不代表当前 SDK 一定会复现。

## 1.3.1 RC 3 交付与重建

当前产品版本为 `1.3.1-rc.3`，文件版本为 `1.3.1.3`。程序集兼容版本仍为 `1.3.0.0`，诊断与“帮助与关于”按产品版本显示。此预发布版使用 .NET 10.0.405 SDK、10.0.16 运行时、Rust 1.101.0 Windows GNU、Unicode NSIS 3.13 与 PowerShell 7。混合包采用上面的 ReadyToRun 构建路径。MinGW 链接器对非 ASCII 路径的支持有限，遇到无法定位系统库或输出目录时，请将工具链和 Cargo 构建目录放到纯英文路径。

`PackageSource.ps1` 归档当前源码，排除构建输出、测试样本及本机设置。交付的便携包使用文件名 `Volmica-1.3.1-rc.3-win-x64-portable.zip`。核验时请对照同一版本的 SHA256SUMS.txt。[当前验证范围](验证范围.md#rc-131)

本版安装器仅对相同版本和匹配清单执行修复。更换版本前请[退出、备份并卸载原安装版](使用指南.md#从旧版更新)。历史构建的升级用例不能用作本版直接覆盖的依据。

## 1.3.0 交付与重建

产品版本为 `1.3.0`，文件版本为 `1.3.0.11`。Windows 11 x64 是本次验收范围。使用新目录，用相同的 .NET 10.0.405 SDK、10.0.16 运行时包、Rust 1.101.0 Windows GNU、NSIS 3.13 和 PowerShell 7 重复构建。清单、离线指南、Rust 许可及锁定依赖均为输入。请勿使用本地旧版例外参数。

桌面回归中的 `dpi` 原样检查自动跨屏通知。另设的 `dpi-messages` 仅供非交互测试窗口站在混合缩放设备上验证收到消息后的行为，单独记录实际消息注入次数。详见[验证范围](验证范围.md)。

- 从源码根目录执行 `.\PackageSource.ps1`。它按白名单归档，排除程序输出、工具链、日志和可重新生成的离线指南。便携与源码 ZIP 内的条目按序号排序，日期统一为 2000-01-01。安装包内的文件不嵌入构建机修改时间。依次核对内部载荷和三个归档的 SHA-256，校验不能代替签名。
- 从便携包重测时，使用与本次源码同时编译的测试入口和包内运行时。除常规套件外，独立进程执行 `overlap-only` 和 `first-pair`。仅在另建的测试副本内移开或替换计算库后运行 `missing-pair`。分别确认正常、受限处理器数、回退与取消。启动主程序与运行测试入口的耗时应分开记录。
- 不复用旧程序写过的唯一资料库。模拟账户登记、不可见窗口站与真实安装、系统桌面的验证结果分开记录。只有在可恢复的独立测试账户中才做安装中断和卸载回退。

## 隔离验证

用上面相同的 SDK、NuGet 缓存和 x64 Python 3 运行。测试只使用独立合成样本。测试入口会检查应用宿主、托管程序集、WinRT 和本机 SQLite 依赖的指纹，创建不可见窗口站，验证每一份运行日志。禁止移除 guard.cs 或 station.py 的安全检查。

```powershell
$payload = (Resolve-Path 'SpaceManager\bin\x64\Release\net10.0-windows10.0.19041.0').Path
python -I -B Tests\Isolated\run.py $dotnet $payload 1.3.0 startup nav extra rapid empty privatepage exitdrive
```

## 兼容边界

- 数据库沿用原结构。大快照继续使用原有序列化路径。原先依赖 JavaScriptSerializer 的本地文档改用 System.Text.Json 和旧格式转换器，保留公有字段、旧日期格式和历史任务恢复所需的字节表示。重复字段和非标准 JSON 会被拒绝。
- WinRT 使用 Windows 目标框架提供的投影。卷影存储查询使用 System.Management，NTFS 权限检查改用 FileInfo 与 DirectoryInfo 的访问控制扩展方法，继续拒绝不符合条件的自定义访问控制。
- 不要直接用开发构建打开个人资料库。隔离验证不覆盖真实用户的设备、密钥、数据、任务、系统对话框或硬件帧率。

依据 [微软 WPF 迁移指南](https://learn.microsoft.com/zh-cn/dotnet/desktop/wpf/migration/)、[桌面程序调用 WinRT](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/winrt-apis-desktop-apps)、[.NET 应用部署](https://learn.microsoft.com/zh-cn/dotnet/core/deploying/)和 [.NET 支持周期](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)。
