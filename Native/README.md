# 可选的本地计算库

目标为 Windows x64、.NET 10 和 Rust 2024。项目使用根目录许可，不依赖第三方 crate。测试工具链为官方 x86_64-pc-windows-gnu 1.101.0，使用随工具链分发的 MinGW 链接组件。普通托管构建不需要 Rust。混合打包显式传入 DLL 的绝对路径。下例从仓库根目录执行，假定已按仓库说明还原锁定的 NuGet 依赖。

```powershell
$sourceRoot = (Resolve-Path .).Path
$env:CARGO_ENCODED_RUSTFLAGS = @("--remap-path-prefix=$sourceRoot=/_/src",'-C','link-self-contained=yes','-C','link-arg=-Wl,--no-insert-timestamp') -join [char]31
cargo test --manifest-path Native/Cargo.toml --release --locked --offline
cargo build --manifest-path Native/Cargo.toml --release --locked --offline
$lib=(Resolve-Path Native/target/release/volmica_kernel.dll).Path
dotnet build Tests/Tests.csproj --configuration Release --no-restore "-p:VolmicaKernel=$lib"
```

指定 `VolmicaKernel` 的混合构建默认使用 `auto`，只让符合条件的搜索尝试原生路径。纯托管构建没有绑定库，保留 C# 和 SQL。构建将选定库的 SHA-256 写入程序集，仅在库与程序集配对且通过 ABI、入口和试算检查后启用。指纹用于识别混装，不能替代数字签名。

仅在启动新进程时读取 `VOLMICA_RUST`。`off` 关闭全部原生路径，`auto` 启用有条件的搜索。专项对照可选 `probe`、`scan`、`account`、`search`、`journal`、`image` 或 `all`，不接受外部库路径。未知值关闭原生计算。测试宿主的 `kernel-check abi` 需在绑定了库的 `probe` 或 `all` 模式下运行，`kernel-check fallback` 验证关闭或库不可用时的回退。

上述链接参数适用 Windows GNU 工具链。固定 Rust 和链接器版本，映射本地源码路径并关闭自动插入 PE 时间。换工具链需重新核对许可与指纹，参阅 [Rust 编译参数](https://doc.rust-lang.org/rustc/command-line-arguments.html) 和 [GNU ld 选项](https://sourceware.org/binutils/docs/ld/Options.html)。

## 接口 1.3

- C ABI 导出 `volmica_abi` 和 `volmica_run`。前者应返回 0x00010003。库位置固定为 AppContext.BaseDirectory 下的 volmica_kernel.dll。加载时校验版本、入口及试算，任一不满足则该进程使用托管路径。
- 每次同步借用一批不重叠的输入与暂存输出，单个缓冲区上限 128 MiB。长度单位为字节，整数按小端排列。额外参数为两个 i64。取消标志是调用期内有效的原子 i32。调用方在释放前注销取消回调。Rust 不保留借用缓冲区或连接指针，不回调业务代码。搜索快照按下节的独立句柄管理。命中计数仅用于诊断，不记录路径和内容。
- 非负返回值表示条目数。-1 表示参数或格式不受支持，-2 表示取消，-3 表示截获可展开的 panic。任何负数都必须丢弃整批输出。托管端在调用前后检查取消，取消时不重算。其余错误回到原算法或返回不可确认。内部错误会在当前进程停用对应操作，格式不适用只影响本批。跨进程崩溃隔离不在此接口的保证范围内。
- 只在原有调用点执行。文件访问权限、身份复核、隐私、任务和页面生命周期、SQLite 写事务、发布代和缓存版本仍由 C# 负责。不得用原生预读值直接执行文件操作。

参考 [Rust FFI](https://doc.rust-lang.org/nomicon/ffi.html)、[可捕获的 panic](https://doc.rust-lang.org/std/panic/fn.catch_unwind.html)、[.NET 加载本地库](https://learn.microsoft.com/en-us/dotnet/standard/native-interop/native-library-loading)。[csbindgen](https://github.com/Cysharp/csbindgen) 可生成较大接口的绑定，采用 MIT 许可。本库接口较小，未引入生成器。

## 操作和退路

| 模块 | 原生输入及结果 | 保留在托管端的检查 |
| --- | --- | --- |
| scan | 每页最多 64 KiB，返回名称范围、属性、文件号、时间和占用 | Win32 读取、记录边界与文件名检查、父句柄相对查询、特殊文件及硬链接的完整句柄复核 |
| account | 同一代内按完整键分组，每批最多 8192 行，选最新属性来源。各目录最多 16384 行，按计费标签检查整数求和 | 身份键、所有权冲突、主路径记账、根增量、SQL 写入与事务。先核对最新成员，再按标签验算分配量、逻辑量及文件数。上限、字段、溢出或结果不符时走原计算 |
| search | 每组最多 256 项，共享前后缀、压缩连续重复字节和编号差值，返回总数与当前页编号。预算不足时可逐行比较 | 读事务、版本、对象优先、容量排序与回表。隐私、按名称、旧索引、日志非空等条件走 SQL |
| journal | 只读 V2 日志页，返回父文件号和新建目录号 | 监听、记录范围、重放上限、日志与游标终验、祖先复核和补扫。解析拒绝后如原路径也无法确认，整轮放弃 |
| image | 不透明 BGR 整帧转 Pbgra32，玻璃底片按托管曝光表运算 | WIC 解码、方向和缩放、透明图、身份和可见性校验、过期请求与缓存。出错重读原图或重算底片 |

图像模块在运行时确认 x64 SSSE3 后，按四个像素一组从后向前展开不透明 BGR24。其余像素及不支持的环境沿用逐像素转换。不启用 image 时缩略图交给 WIC。玻璃底片在 .NET 支持 AVX2 且分段至少 1024 字节时使用四像素双精度计算，尾部和旧处理器沿用标量路径。原生失败仍使用原始底片和独立标量实现恢复。

扫描和搜索沿用原有后台任务，接口本身同步。玻璃底片沿用 WPF 现有调用时机，调用不切换线程。图像、目录解码、计量和日志解析默认由托管端执行。不得用热查询数据推断首查速度。

## 搜索的读取和释放

- 自动选择额外要求主文件至少 48 MiB、当前代合计至少 65,536 行。只判断是否达到下限，同一稳定版本复用判断。初始低于下限的库不会触发装载。隐私查询、旧库或不稳定索引不参与。
- 通用门槛为已启用此模块、1 至 32 卷、按容量排序、无隐藏条件、主库至少 16 MiB、已存在搜索索引且 WAL 可确认为空。查询最多 4096 个 UTF-16 代码单元，每页最多 512 项。其余使用现有 SQL。别名为空时读取原名，非空时读取原有规范化别名，NULL 旧行退回 SQL。
- 通过已冻结的 SQLitePCL 提供程序定位实际 SQLite 模块。没有加载第二份数据库引擎。C# 只在只读连接调用 `volmica_cache_open`，Rust 在该连接注册七个聚合函数（vm_estimate、vm_dirs、vm_side、vm_names、vm_hits、vm_dir_hits、vm_side_hits）与一个标量函数（vm_literal），全部使用 [SQLITE_DIRECTONLY](https://sqlite.org/c3ref/c_deterministic.html)。不启用扩展加载，不改表，不生成缓存文件。SQLite 版本须支持该标志，项目锁定 SourceGear.sqlite3 3.55.0。参见 [函数注册与销毁](https://sqlite.org/c3ref/create_function.html) 和 [聚合状态](https://sqlite.org/c3ref/aggregate_context.html)。
- 显式 `search` 和 `all` 按容量索引抽取至多 1024 项，用实际压缩大小预测预算。编号可能存在空洞，预测超限时再通过 by_parent 窄索引保守复核全代行数。目录汇总进入有界暂存区。文件按已有覆盖索引读出，Rust 在合并时逐项检查容量、NULL 和编号顺序。任一阶段失败整批作废。预算估计仅用来决定是否保留快照，不能替代最终检查。
- 默认自动模式在至少 4 个逻辑处理器、两个不同活动代且每代最大编号至少 16384、合计至多 245760 时，可用三个独立读取任务核对文件与目录。主连接先固定读事务。仅限 WAL 模式且日志为空，两个辅助连接先读结构再复核相同的文件身份、时间、大小与空日志，各自核对卷代号和修订。主读事务保留到辅助读取全部结束。任一条件变化均放弃合并，取消不重试。可选的 volmica_cache_merge 接收三个独立的存活句柄，只合并同一查询的命中项，验证顺序后复用原分页与失效机制。无该导出时沿用串行读取。
- 联合搜索逐卷验证活动代和修订。文件通过覆盖索引按容量降序、代号与条目号升序归并。较小卷的编号上界合计不超过 131072、名称抽样符合条件时，先尝试用 vm_side 逐卷追加到同一个暂存区。最大卷直接按索引遍历。只有逐对复核过顺序的尾段才免于排序，不能假设 SQLite 以特定顺序交付聚合输入。若暂存容量不足，改用 SQLite 归并所有文件并单独准备目录。取消时不重试。同一代只出现一次。多卷条目号超过 48 位则用 SQL，单卷的整名快照支持完整正 i64。只对选中的一页解码并按原卷回表。任一修订改变均重新验证整组，未尝试跨不明写入复用部分卷。
- 自动模式总是按当前查询词筛选。目录和小卷先匹配再排序，不暂存原名。较小卷的编号上界合计不超过 262144 时尝试暂存。每条命中用 5 位卷序号和 27 位行号保存，转换后逐项验证能还原，越界回到原查询。每个索引最多保留一词，读取完成、事务关闭且取消和失效检查通过后才能发布。自动模式以及显式模式预测整组名称超限时，连接本地的 vm_hits 只保留精确词和有序命中编号，单词上限 8 MiB。下次读取同时复核字节键与索引版本。超限或旧别名退到流式 vm_literal 和 SQL，无法处理的行由 coalesce 使用原逻辑。搜索试验不改变数据库。
- 所有 FileIndex 已发布的原生缓冲区总计不超过 32 MiB，显式模式每个索引最多保留 12 个查询。在当前索引内按最近访问次序淘汰，其他索引占满预算时本次只读不挂缓存。目录和小卷合并的临时数组合计限 8 MiB。进程峰值还包含 SQLite 映射页、运行时和其他暂存。SQLite 通过 xDestroy 释放自己的引用，C# 的 SafeHandle 通过 `volmica_cache_close` 释放其余引用。快照不保留数据库连接。构建后以单调时钟限定 60 秒。定时器主动释放，命中前也检查到期时间，避免延迟回调让后续查找继续复用。隐私切换、关闭窗口或检测到版本变化时清除，正在执行的调用可以安全收尾。超预算或缺少必要字段时，同一版本短时间内不重复构建。

### 托管与 SQL 路径

未选择原生搜索时，对应的大索引可以复用最近一次规范化查询的文件与目录总数和两段编号。首次位置与最近浏览位置合计最多 512 个（代号，条目号）对，编号数据最多 8 KiB，另有查询词、计数、对象和定时器开销。滚动到范围外时，可在同一 SQL 查询中收集相邻三页的编号。向前折返时优先覆盖前面的范围。页码和页长始终按调用方要求返回。

应用与分类匹配每次重算。文件名、路径和归属从当前读事务重新取得。计数与编号没有独立文件，不跨进程。复用前核对文件身份、时间、大小、WAL 和所有参与卷的代与修订。只在容量排序、无隐私条件、完整加速列且索引及页长符合上述要求时保留。首次发布后至多 60 秒，替换最近范围不会延长有效期。隐私切换和关闭窗口会同时清除两条路径的缓存。诊断项 cached 只统计原生快照。

## 验证入口

从独立的空工作目录调用构建产物 SpaceManager.Tests.dll。使用 `index-benchmark seed` 创建 NTFS 样本，在同一目录运行 `index-benchmark batch` 和 `index-benchmark regular`。前者显式使用目录预读，带 testRoot 的完整更新不具备这一条件。用 `search-benchmark 1m seed` 建立独立百万行库，`search-benchmark 1m listen` 按行接收 normal、short、inside、deep、name、some、cancel、end 等测试名。另有 `kernel-check image` 和 `kernel-check journal`，仅使用内存图像或构造日志页。比较时记录相同负载的首查、热查、CPU 和进程累计峰值，并按返回顺序核对每一页。真实卷和交互桌面不在这些测试内。

`search-benchmark mixed seed` 建立带文件夹、空汇总、组合字符和多种扩展名的百万条样本。`search-benchmark limit seed` 建立有大量填充字符的长名称库，`search-benchmark wide seed` 生成打散字符的长名称库，单独验证预算不足的路径。双卷样本使用 `search-benchmark union seed`。对应的 `listen` 支持 middle、endpage、cancel-inside、memory 和 page1 至 page64 等命令（页码从 0 开始，normal 为首页），`trace` 额外列出阶段计时。诊断中的 -1 代表旧程序集没有该读数。用同一宿主分别加载对照构建和候选构建，避免拿已热身的第二次调用与进程首次查询直接比较。

结构和语义见 [目录数据](https://learn.microsoft.com/en-us/windows/win32/api/winbase/ns-winbase-file_id_extd_dir_info)、[V2 记录](https://learn.microsoft.com/en-us/windows/win32/api/winioctl/ns-winioctl-usn_record_v2)、[日志缓冲区遍历](https://learn.microsoft.com/en-us/windows/win32/fileio/walking-a-buffer-of-change-journal-records)、[SQLite LIKE](https://sqlite.org/lang_expr.html#like)、[SQLite upper](https://sqlite.org/lang_corefunc.html#upper)、[WIC 像素格式](https://learn.microsoft.com/en-us/windows/win32/wic/-wic-codec-native-pixel-formats)。
