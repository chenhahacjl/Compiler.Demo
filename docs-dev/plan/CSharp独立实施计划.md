# C# 独立实施计划（脱离 Cocoa.Cs 路线图）

> 规划标记：🧭 规划/待办（2026-12-17 建立；定位见 docs-dev/README）
> 状态：🔄 进行中（2026-12-23：P0 自举门禁已修复并刷新 bootstrap；P1 首片落地自举 BCL File/Directory/Path 与 CLI `--help/new/list/clean`；P1 第二片落地自举 CLI `build`（`.coproj`/`.cosln`）、SDK 集合按需加载与 BCL 补齐；P1 第三片落地 `.coa` 语义加载、`OutputType=Cocoa` 发射与 `build-sdk` 切自举 CLI；P1 第四片补齐 `add/remove reference` 与 `inspect`；P1 第五片修复自举 `.coa` checksum（`string(x)` 装箱与 `Sha256` 位长）；P1 第六片落地时间戳增量缓存（`--no-incremental`、`File.GetLastWriteTimeUtcTicks`）与剩余 CLI `run`/`dump` 面（`run` 项目模式 build-then-launch + 脚本解释器、`dump` `.coa` 可读大纲）；P2 第二十片已落地 IL 栈操作/前缀 opcode 表与汇编器栈模型补齐、`sizeof(用户 struct)` 真实发射）；当前基线 bootstrap=645,120 B（fixpoint sha 相等）/ B1=B2=540,160 B）
> 定位：把「Cocoa 编译器 / CLI / SDK / 测试 / 工具链不再依赖 C# 代码与 C# 构建」定为目标与可验收口径；档 A 为近期硬目标，档 B（仓库零 C#，含 IDE）单列远期。
> 相关：[自举实施计划.md](自举实施计划.md) · [编译器功能迁移实施计划.md](编译器功能迁移实施计划.md) · [工具链路线与已知限制.md](工具链路线与已知限制.md) · [未完成盘点.md](未完成盘点.md) · [AGENT.md](../../AGENT.md)
> 最后更新：2026-12-27

---

## 1. 目标口径

### 档 A（近期硬目标）：编译器与工具链 C# 独立

下列活动**不再需要 `src/Cocoa.Cs` 的源码、C# 项目构建或 C# CLI 产物**：

- 自举构建自身（`tools\build-selfhost.cmd` 绿，B1/B2 字节级一致）
- CLI 构建单个文件、`.coproj` / `.cosln` 项目、SDK、运行与清理等日常命令
- 标准库（`System.Core` / `System.Collections` 等）的 `.coa` 构建与消费
- 自举测试套件的编译与运行
- native 后端自举（自举编译器能产出可运行的 native 程序，并最终自编译 native bootstrap）

档 A 完成后，`src\Cocoa.Cs` 仅作为**开发期参考实现 / oracle（差分基准）**保留，可随时撤回，不参与发布与 CI 门禁。

### 档 B（远期）：仓库零 C#

在档 A 基础上继续：

- `src\Cocoa.IDE`（97 个 `.cs` + 10 个 `.axaml`，Avalonia 宿主）重写为 Cocoa UI/Skia，或正式停止使用
- `Cocoa.Engine`、`Cocoa.Build`、C# 测试/探针全部迁移或删除
- 删除 `src\Cocoa.Cs`（当前 993 个 `.cs` 源文件：测试 371、核心/CodeGen/Hosting/Tools 622）

档 B 是独立大工程（尤其 IDE 重写），不与档 A 混排期。

### 非目标 / 边界

- **不要求立即脱离 .NET 运行时**：档 A 允许自举产物是 net9.0 IL DLL（只需 .NET 9 运行时 + PowerShell 驱动自举构建）；彻底脱离 .NET 运行时属于 P3 的 native bootstrap 终态。
- `src\Cocoa.SDK\**`、`src\Cocoa.UI\**`、`src\Cocoa.UI.Skia\**` 本身就是 Cocoa `.co` 源码（分别 68 / 99 / 6 个文件），不属于 C# 依赖。
- Skia 原生 DLL / Win32 API 等第三方/系统原生资产不属于 C# 依赖。
- 语言与运行时功能缺口（如接口 `is/as`、native `DateTime.UtcNow`、native 大输入内存失控）按原计划处理，其中阻塞档 A 验收的项并入本路线。

---

## 2. 当前现状（2026-12-17 重读项目 + 实测，HEAD `17312a9d`）

### 2.1 已具备的资产

- **自举编译器源码**：`src\Cocoa.Co\Cocoa.Compiler\` 共 127 个 `.co` 文件，另有 `src\Cocoa.Co\Cli\Main.co`；全量拼接为 **128 个 `.co` 文件**（**1,547,130 B**，2026-12-23 P1 第五片后）。
- **自举源码覆盖**：Syntax / Symbols / Binding / CodeGen 均已在 `.co` 树中，包含 `NativeEmitter.co`、`LirToAssembler.co`、`X64Assembler.co`、`Interpreter.co`、`InterpreterBackend.co`、`PeImage.co`、`ManagedPEWriter.co` 等。
- **自举构建脚本**：`tools\build-selfhost.cmd` → `tools\build-selfhost.ps1`，将 `Cocoa.Compiler\**\*.co` 递归全量拼接（无排除列表）+ `Cli\Main.co`，用固化 bootstrap `tools\cocoa-co\bootstrap\Cocoa.Cli.dll` 编译并检查 SHA256 相等；只需 .NET 9 运行时 + PowerShell。
- **自举 CLI 入口**（`Cli\Main.co`）：默认 `<file.co>`（token/tree/symbols/bound dump）、`run <file.co>`（自举 Interpreter 执行）、`compile <file.co> [output.dll] [libSourceFiles]`（IL/PE 输出）、`--help/-h/-?`/`--version/-V`、`new`（console/library/cocoa/solution）、`list templates|projects|references`、`clean`（`obj`/`<OutputPath>`/`bin`）、`build`（`.coproj`/`.cosln` managed 构建：输出布局/runtimeconfig/`Content CopyToOutput`/递归 glob/引用校验/`.dll` 复制/库工程无 Main 合成重试/SDK 集合源码按需加载与裸 `System.*` `.coa` 解析；Cocoa 输出、native、`.coa` 语义加载、增量缓存待后续 P1）。
- **自举侧语言与发射能力**：2026-11-17～12-10 已交付接口分派、try/catch/finally、函数值最小形态、out/ref、is/as、属性元数据、facade 重定向、struct 值类型、泛型集合/接口、foreach/索引器、装箱/拆箱、集合表达式目标类型、nint/nuint、默认可见性、嵌套类型等（详见 `AGENT.md` 与各 B* 提交记录；其中 `B3x`～`B9` 主要在 C# 宿主探针下验证）。
- **自举测试**：`src\Cocoa.Co\Cocoa.Tests\` 已有 17 个 `.co` 文件（含 `Main.co`/`TestRunner.co` 与 Lexer/Parser/Binder/IlEmitter/X64Assembler/Attribute 等用例）。
- **运行时与 UI**：`System.UI`（保留式控件树）与 `System.UI.Skia` 已为 `.co` 源码；IDE 为 C# Avalonia。

### 2.2 P0 阻断与修复（2026-12-17）

2026-12-17 P0 修复前，在当前 HEAD 直接运行 `tools\build-selfhost.cmd`（未改任何源码）：

| 项 | 实测结果 |
|---|---|
| 退出码 | **1**（`FIXPOINT FAILED: self-host output differs from bootstrap`） |
| 仓库内 bootstrap | `tools\cocoa-co\bootstrap\Cocoa.Cli.dll` = **429,568 B**，最后更新 2026-11-25（`ba829cc5`） |
| 本次自举产物 | `%TEMP%\cocoa-selfhost-out.dll` = **507,904 B**，SHA256 与 bootstrap 不相等 |
| 用新产物再运行 | `dotnet <out.dll> compile <master> <out2.dll>` 抛出 `InvalidProgramException: Common Language Runtime detected an invalid IL program` |
| 崩溃位置 | `IlMetadataBuilder.EmitTables(Boolean, Boolean)` ← `TablesHex` ← `BuildDllHex` ← `BuildDllHexWithLibrary` |

原因判断（基于提交与文件时间线）：

- bootstrap 固定在 2026-11-25（`ba829cc5` struct 值类型轮）；此后 `src\Cocoa.Co` 合入 **30+ 个提交**（`B3x`～`B9`、facade、泛型、可见性、嵌套类型、集合、UI 相关调用等），但 bootstrap 从未重新生成。
- 旧 bootstrap 编译当前 121 文件源码虽能产出 DLL，但产出的 B1 自身 IL 存在 JIT 拒绝的方法（`IlMetadataBuilder.EmitTables`，疑似自举发射器局部签名/栈类型推断或新语法路径暴露的缺陷——需 P0 用探针定位，不能在文档里下最终结论）。
- `build-selfhost.ps1` 按目录递归拼接全部 `.co`，**不存在“排除 5 个 native/interpreter 文件”的配置**；旧文档中“bootstrap 需排除 NativeEmitter/LirToAssembler/X64Assembler/Interpreter/InterpreterBackend 5 文件”的说法已过时（这 5 个文件已包含在全量拼接中，缺的是 native 链路接入自举 CLI 的端到端验证）。

**P0 修复结果（2026-12-17 同日完成）**：
- **根因**：① committed bootstrap（2026-11-25）早于 B3o `.Length` 局部推断等修复，编译当前源码时把 `IlMetadataBuilder.EmitTables` 的 `methodImplCount = _methodImplClass.Length` 等局部退化成 `object`，导致 ilverify/JIT `InvalidProgramException`；② `.co` Binder 缺 `File.ReadAllText`/`ReadAllBytes` 返回类型推断，自举 CLI `Main.co` 的 `src`/`source` 局部退化为 `object`（3 条 ilverify 错误）。
- **修复**：`Binder.co` `InferTypeOfExpression` 补 `ReadAllText -> string`、`ReadAllBytes -> u8[]`（`SdkInjectionProbe` 新增 `file-readalltext-infer` 回归）；用 C# 轨 `RebuildB1Probe` 重建 B1，再经 `SelfHostCliProbe` 重建 CLI 并复制为 `tools\cocoa-co\bootstrap\Cocoa.Cli.dll`。
- **验证**：`RebuildB1Probe` 产 B1 = **502,784 B**（ilverify 0 errors）；CLI/bootstrap = **505,344 B**（ilverify 0 errors）；`FixpointProbe` B2==B1 通过；`SelfHostCliProbe` cli==cli2 通过；`SelfHostSelfTestProbe` 通过（FAIL: 0）；`SdkInjectionProbe` 2/2 通过；`tools\build-selfhost.ps1`：bootstrap=out=505,344 B、`sha256_equal=True`、退出 0。
- **2026-12-17 COCOA 品牌轮后刷新**：Logo 嵌入 Co `CocoaBranding`/`ManagedPeWriter`/`CoaWriter`/CLI 后重新走 C# 轨 `RebuildB1Probe` 与 `SelfHostCliProbe`：B1 = **505,856 B**（ilverify 0 errors）、CLI/bootstrap = **508,416 B**（ilverify 0 errors）；`FixpointProbe`、`SelfHostCliProbe`、`SelfHostSelfTestProbe`、`SdkInjectionProbe` 复验通过；`tools\build-selfhost.ps1`：bootstrap=out=508,416 B、`sha256_equal=True`、退出 0。
- **2026-12-17 P1 首片**：自举编译器新增 File/Directory/Path BCL facade（`File.Exists/Delete`、`Directory.Exists/CreateDirectory/GetCurrentDirectory/GetFiles/Delete`、`Path.Combine/GetFullPath/GetFileName/GetDirectoryName/GetFileNameWithoutExtension/GetExtension`）并修复 RequestBcl 合并与 `convertMemberRow` 行顺序；自举 CLI 增加 `--help`、`new`、`list`、`clean`。`RebuildB1Probe` 产 B1 = **509,440 B**（ilverify 0 errors）、CLI/bootstrap = **532,992 B**（ilverify 0 errors）；`FixpointProbe`、`SelfHostCliProbe`（扩展 new/list/clean/BCL 回归）、`SelfHostSelfTestProbe`、`SdkInjectionProbe` 通过；`tools\build-selfhost.ps1`：122 文件/1,408,233 B，bootstrap=out=532,992 B、`sha256_equal=True`、退出 0。
- **2026-12-17 P1 第二片**：自举 BCL 新增 `Directory.GetDirectories`、`File.Copy`、`File.ReadAllBytes`、`Environment.GetEnvironmentVariable`，并修复 `.ToString()` 未登记 `usesConvert` 导致 `Convert.ToString(object)` MemberRef token=0（`BadImageFormatException: Bad method token`）；自举 CLI `build` 支持 `.coproj`/`.cosln`、`-o/-f/-r/-b/--dotnet-runtime/--debug/--release/--sdk/--platform/--no-incremental`、递归 `**` glob、`Content CopyToOutput`、runtimeconfig、库工程合成空 Main 重试、引用校验/`.dll` 复制/裸 `System.*` `.coa` 解析、SDK 集合源码按需注入（List/Dictionary/HashSet/Queue/Stack/NonGeneric/Enumerable/ImmutableArray）；`SelfHostCliProbe` 扩展 build 与 BCL 探针回归。`RebuildB1Probe` 产 B1 = **510,464 B**（ilverify 0 errors）、CLI/bootstrap = **556,032 B**（ilverify 0 errors）；`FixpointProbe`、`SelfHostCliProbe`、`SelfHostSelfTestProbe`、`SdkInjectionProbe`（2/2）通过；`tools\build-selfhost.ps1`：122 文件/1,447,546 B，bootstrap=out=556,032 B、`sha256_equal=True`、退出 0。
- **2026-12-23 P1 第三/四片后刷新**：自举 CLI 完成 `.coa` 语义加载、`OutputType=Cocoa` 发射、`build-sdk` 切自举 CLI，以及 `add/remove reference` + `inspect`；通过重命名替换解除僵尸 dotnet 占锁并写入 fixpoint bootstrap = **597,504 B**（SHA256 `5957F5FF975D315D…`）；`tools\build-selfhost.ps1`：128 个 `.co`/1,545,617 B，bootstrap=out=597,504 B、`sha256_equal=True`；`RebuildB1Probe` B1 = **540,160 B**、`FixpointProbe` `B2==B1`；`SelfHostCliProbe` 与 `SelfHostSelfTestProbe` 复跑 2/2 通过。
- **2026-12-23 P1 第五片**：修复自举 `.coa` checksum 两处根因——`IlEmitter` 的 `string(x)` 按 `ExprTypeOf` 推导实参类型并映射可装箱类型（`char`/`bool`/`string`/`f64`/`i32`，`f32` 升 `f64`，用户 enum/struct 需有装箱 token）+ 先 `EmitExpressionAs` 再 `box`；`ExprTypeOf` 补字符串下标 → `char`、`ToString`/`substring` → `string`、`ToCharArray` → `char[]`；`Sha256.co` 显式 `let bitLen: i64 = i64(n) * 8`（规避自举 Binder 将二元整数表达式保守推断为 `i32` 导致 `>> 32` 被 IL 掩码为 `>> 0`）。`SelfHostCliProbe` 新增 `string(char)`/`string('B')`/`string(s[0])`/`string(bool expr)` 实跑断言与 `.coa` checksum 对 .NET SHA256 精确比对；`SelfHostCliProbe`、`SelfHostSelfTestProbe`、`RebuildB1Probe`（B1 = 540,160 B）、`FixpointProbe` 通过；刷新 fixpoint bootstrap = **598,016 B**（SHA256 `BC9D8C2FCC673694…`）；`tools\build-selfhost.ps1`：128 个 `.co`/1,547,130 B，bootstrap=out=598,016 B、`sha256_equal=True`；全量 `Cocoa.Tests.SelfHosting` 批 305 项 = 294 通过 / 9 跳过 / 2 预存失败（B0/B1 `BootstrapperInterpreterTests`，与基线一致；58m12s）。
- **2026-12-23 P1 第六片**：落地时间戳增量缓存与剩余 CLI `run`/`dump` 面。增量语义对齐 C# `IncrementalCheck.IsUpToDate`：产物存在且无任何输入 `LastWriteTimeUtcTicks` 超过产物时间戳 → 视为最新（`--no-incremental` 跳过短路）；新增 Cocoa-only facade 成员 `File.GetLastWriteTimeUtcTicks(path): i64`（BCL 无此方法，C# 前端经 `TryEmitCocoaOnlyFacadeMember` 名字特例、自举经 `RequestBcl` 延迟解析 `File.GetLastWriteTimeUtc`+`DateTime.get_Ticks`）。`run` 保留脚本模式（`run <file.co>` 走进程内自举解释器），新增项目模式（`-p/--path`、`.coproj`/`.cosln`、默认目录单项目解析、build-then-launch 经 `ProcessSyscall.LaunchProcess`，实参以空格拼接——对 C# `ArgumentList` 的引号限制如实记载）；自举产物以 managed-DLL 字节写 `.exe`（无 apphost），故 `run` 用 `dotnet "<exe>" <args>` 启动（C# `RunCommand` 直启 apphost，差异文档化）。`dump` 为尽力而为的可读大纲：由 `CoaReader` 的 `(fn …)`/`(glb …)`/`(body …)` 与文本扫描给出清单/签名/`requires`/`namespaces`/`== bodies ==` 块计数，完整 `BoundNodePrinter` 函数体属后续片（如实记载）。配套修复：`ProcessSyscall.LaunchProcess` 的 C# 前端旧发射栈序错误（先压满三实参致 ctor 取到 workdir）与自举侧 `SetCallDelta` 对齐；`System.Diagnostics.Process`/`ProcessStartInfo` 需独立 `AssemblyRef`（非 CoreLib），否则运行期 `TypeLoadException`；LaunchProcess 发射不再调用 `Dispose`（`get_ExitCode` 后栈顶为退出码，`Dispose` 收到错误接收者 → 访问违例；`Process` 由 GC 终结，与 C# `RunCommand` 的 `using` 语义差异文档化）；自举脚本解释器 `EvalLiteral` 补字符串字面量分支（此前落 `ParseInt` 得 0）；`CoaReader.Tokenize` token 数组 1024 固定上限改按需扩容 `PushToken`（否则 `dump` 处理 `System.Core.coa` 逾万 token 抛 `IndexOutOfRangeException`）。`SelfHostCliProbe` 扩展：增量 no-op/rebuild/`--no-incremental`/touch/delete/missing-input、`run` 项目模式参数与退出码透传、默认目录解析、脚本模式、错误分支（未知选项/缺失项目/非 `.coproj`|`.cosln`/缺失文件）、`dump` happy/错误路径；`SelfHostCliProbe`、`SelfHostSelfTestProbe`、`RebuildB1Probe`（B1 = 540,160 B）、`FixpointProbe` 通过；刷新 fixpoint bootstrap = **613,376 B**；`tools\build-selfhost.ps1`：128 个 `.co`/1,582,682 B，bootstrap=out=613,376 B、`sha256_equal=True`。

### 2.3 仍有 C# 依赖的清单

| 面 | 现状（证据） | 目标阶段 |
|---|---|---|
| 自举门禁 / bootstrap | ✅ 2026-12-23 P1 第六片后刷新（bootstrap=out=613,376 B，SHA256 相等，B1=B2=540,160 B；`tools\build-selfhost.ps1` 128 个 `.co`/1,582,682 B）；仍无自动“bootstrap 与源码同步”门禁 | ✅ P0 完成 |
| C# CLI ↔ 自举 CLI | C# `Cocoa.Cli` 支持 `build/new/list/add reference/remove reference/run/clean/dump/inspect/-i` 及直接编译；自举 `Cli/Main.co` 已补 dump/run/compile + `--help`/`new`/`list`/`clean`/`build`（`.coproj`/`.cosln` managed、源码 glob/Content/引用校验/SDK 集合按需注入）、`add/remove reference`（行式编辑 `.coproj`）、`inspect <file.coa>`（顶层节 + 符号签名；行为差异见 CHANGELOG）与 `--no-incremental` 时间戳增量缓存；`run` 含脚本模式与项目模式（`-p` build-then-launch）、`dump` 为尽力而为可读大纲（无完整 `BoundNodePrinter` 函数体）；仍缺 native 输出（P3）与 REPL（可后置）等 | P1（进行中） |
| SDK 构建 | ✅ P1 第三片：`tools\build-sdk.cmd` → `tools\build-sdk.ps1` 全程自举 CLI（冻结 bootstrap 编译 master.co 得新 cli.dll → 构建 SDK；C# `Cocoa.Cli` 既不构建也不调用），产物 `tools\cocoa-sdk`（gitignore） | ✅ P1 第三片完成 |
| 自举 CLI 的 SDK 消费 | ✅ 自举 `build` 自动发现 `COCOA_SDK`/`COCOA_STDLIB`/`lib` 等 `.coa` 目录解析裸引用，SDK 集合源码按需注入；P1 第三片已完成 `.coa` 语义读取/符号与体注入桥接及跨库体链接 | ✅ P1 第三片完成 |
| `.coa` 跨库消费 | ✅ P1 第三片：`Cocoa.CoaFormat` 迁入 `Cocoa.Compiler\Format`（`CoaText`/`CoaReader`/`CoaWriter`/`CoaWriterBodies`/`CoaBranding`/`Sha256`），跨库 `.coa` 负载符号/体注入与体链接打通，`OutputType=Cocoa` 自产 `.coa`；P1 第五片修复 checksum（`string(x)` 装箱 + `Sha256` 显式 i64 位长），产出为正确 64 位小写 hex 并与 .NET SHA256 一致 | ✅ P1 第三片完成（checksum 第五片修复） |
| Native 自足 | `NativeEmitter`/`LirToAssembler`/`X64Assembler`/`PeImage` 已在全量语料中编译，但自举 CLI 未接入 native 输出；native 编译器大输入内存失控（1.22MB 语料峰值 1093MB，本机禁止直接试）；managed-fx/net `-b` 产物有已知加载问题；native `DateTime.UtcNow`、接口 `is/as` 等为已知边界 | P3 |
| 测试 | `src\Cocoa.Cs\Tests` 有 371 个 `.cs` 源文件（5 个 csproj：CodeAnalysis/CodeGen/Engine/Integration/SelfHosting）；`Cocoa.Co\Cocoa.Tests` 仅 17 个 `.co` 文件；SelfHosting 中大量探针与差分仍由 C# 驱动；完整 `[Test]` 框架受函数类型参数完整形态阻塞 | P2 |
| 工具脚本 | `tools\build-co.cmd` 仍用 C# 前端构建 native Co CLI（路线 B）；`tools\build-ide.cmd` 构建 C# Avalonia IDE | P1（构建脚本）/ P4（IDE） |
| 运行时宿主 / IDE | `src\Cocoa.Cs\Hosting\Cocoa.Engine`（C# 宿主 API）、`src\Cocoa.IDE` 97 个 `.cs` + 10 个 `.axaml`；R9.x 系列 IDE 功能均在此 | P4（档 B） |

### 2.4 文档基线口径纠正

- **最新基线（2026-12-23 P1 第六片后刷新）**：committed bootstrap = **613,376 B**（`build-selfhost` 128 个 `.co`/1,582,682 B，bootstrap=out、sha256_equal=True）；`RebuildB1Probe` 产 B1 = **540,160 B**（`FixpointProbe` B2==B1）；P1 第五片后为 598,016 B / 540,160 B，P1 第四片后为 597,504 B / 540,160 B，P1 第二片后为 556,032 B / 510,464 B，P1 首片后为 532,992 B / 509,440 B，COCOA 品牌轮后为 508,416 B / 505,856 B，P0 提交时为 505,344 B / 502,784 B。
- 旧基线（已过时）：committed bootstrap 曾为 **429,568 B**（2026-11-25 提交版本）；历史记录中的 `B1 = B2 = 501760 B` / `SelfHosting 304 项 = 295 通过 / 9 跳过` 是更早轮次的 C# 轨基线，不能与 committed bootstrap 混写成同一指标。
- 全量 `Cocoa.Tests.SelfHosting` 套件已于第五片后重跑：**305 项 = 294 通过 / 9 跳过 / 2 预存失败**（B0/B1 `BootstrapperInterpreterTests`，C# 前端 `Cocoa.Co.cosln` 无法绑定 SDK `Path`；58m12s），与第四片后基线一致；其余 C# 套件（CodeGen/Integration/CodeAnalysis）本轮未重跑。

---

## 3. 档 A 验收标准（Exit Criteria）

完成以下全部条件，才可宣称“编译器与工具链已脱离 C# 代码”：

- **A1（自举链）**：`tools\build-selfhost.cmd` 退出 0；新产物 == committed bootstrap（SHA256 相等）；用新产物再次编译全量源码得到字节一致 B2；bootstrap 过期自动检查生效。
- **A2（CLI 工程面）**：自举 CLI 具备 C# CLI 的日常项目命令（至少 `build`/`run`/`new`/`list`/`add reference`/`remove reference`/`clean`/`dump`/`inspect` 与直接编译）；能构建真实 `.coproj`/`.cosln` 项目。
- **A3（SDK）**：`tools\build-sdk.cmd` 不再构建/调用 `Cocoa.Cs` 的 CLI，改由自举 CLI 产出 `src\Cocoa.Cs\libs\*.coa`（或迁出 `libs` 路径）且 0 error / 0 warning。
- **A4（`.coa` 库）**：`.coa` 读取→符号/体注入桥接与跨库体链接可用；自举 CLI 消费官方 SDK 与用户库不再需要 C# 编译器参与（源码注入可作为兼容路径，但执行者必须是 `.co` 自举编译器）。
- **A5（测试与语言）**：完整函数类型参数（含 `(A,B)->R`、lambda/闭包回调）与完整 `[Test]` 框架打通；核心测试/差分/自举门禁由 `.co` 测试套件覆盖并全绿（C# 原件按用户要求保留作 oracle 直至档 B）。
- **A6（Native 自足）**：自举编译器在 native 路径端到端编译并运行真实程序；Windows x64 自举 native bootstrap（自编译）闭环；x86/ELF 对齐；native 大输入内存失控在隔离环境定位并修复；native 已知边界有明确结论/修复。
- **A7（文档）**：所有基线（bootstrap/B1/B2/测试计数/命令/限制）与脚本行为一致；`docs-dev/README.md`、根 `README.md`、`src\Cocoa.Co\README.md`、`工具链路线与已知限制.md` 不再含过时描述。

---

## 4. 分阶段路线

> 估算单位是“集中迭代轮次”（非日历承诺）；按 2026-12 的提交节奏参考。每个阶段独立可回退提交，并保留 C# oracle 直到 P2 完成。

### P0 — 先让自举门禁回到全绿 ✅（已完成，2026-12-17）

**任务**
1. 用可信 C# 轨（如 `RebuildB1Probe` / `tools\build-co.cmd` 的 C# 前端）重建 B1，确认当前源码的 B1 可加载运行。
2. 定位旧 bootstrap 编译当前源码后 `IlMetadataBuilder.EmitTables` 的 `InvalidProgramException` 根因：
   - 对比自举 `IlMetadataBuilder.co` 的局部签名/分支栈推理（历史 4 条 ilverify localSig 债务可能已扩大）；
   - 检查 `B3x`～`B9` 与 `.co` 源码新增写法（facade/泛型/嵌套/可见性）是否暴露自举 Binder/IlEmitter 缺陷；
   - 必要时用隔离最小源二分，不再直接运行可疑 native 大语料。
3. 修复后用自举编译器重新生成 `tools\cocoa-co\bootstrap\Cocoa.Cli.dll` 并提交；验证：
   - 旧 B1 构建新源码产新 bootstrap；
   - 新 bootstrap 再编译自身源码 → 与自身 SHA256 相等（B1 == B2）；
   - 用新 bootstrap 运行 `compile` 实跑一个小程序通过；
   - `tools\build-selfhost.cmd` 退出 0。
4. 补“bootstrap 过期”检查（源码时间戳/哈希或构建脚本对比提示），避免再次出现源码前进 30+ 提交但 bootstrap 未刷新。
5. 更新文档基线与限制描述（同步本计划 §2.2/§2.4、`工具链路线与已知限制.md`、`自举实施计划.md` 等）。

**验收**
- `tools\build-selfhost.cmd` 绿；`B1==B2` 字节一致；
- `SelfHostSelfTestProbe` 与基础 differential 门禁恢复全绿（具体计数如实登记）；
- 文档不再出现“bootstrap=501760”“排除 5 文件”“门禁全绿”等与当前事实不符的描述。

**风险**
- `InvalidProgramException` 可能根因在自举 emitter 的局部类型推断（历史技术债），若涉及面大，需要先做最小复现 + 差分再改，不可强行刷新 bootstrap 掩盖。

### P1 — 自举 CLI + SDK + `.coa`（约 3～5 轮）

**进展（2026-12-17 首片）**：自举编译器 BCL 已支持 File/Directory/Path 常用静态成员；自举 CLI 已补 `--help`、`new`（console/library/cocoa/solution）、`list templates|projects|references`、`clean`，并有 `SelfHostCliProbe` 回归与 BCL 实跑探针。

**进展（2026-12-17 第二片）**：自举 BCL 补 `Directory.GetDirectories`/`File.Copy`/`File.ReadAllBytes`/`Environment.GetEnvironmentVariable` 并修复 `.ToString()` Convert token；自举 CLI 新增 `build`（managed `.coproj`/`.cosln`、递归源码 glob、`Content CopyToOutput`、输出布局与 net5+ runtimeconfig、引用校验/`.dll` 复制/裸 `System.*` `.coa` 解析、SDK 集合源码按需加载、库工程无 Main 合成重试、cocoa/native 明确报错）；`SelfHostCliProbe` 扩展构建/模板/解决方案/SDK/错误分支与 BCL 回归；B1=510,464 B、bootstrap=556,032 B（ilverify 0），`build-selfhost` 122 文件/1,447,546 B、SHA256 相等。

**进展（2026-12-17 第三片）**：`Cocoa.CoaFormat` 整体迁入 `src\Cocoa.Co\Cocoa.Compiler\Format`（`CoaText`/`CoaReader`/`CoaWriter`/`CoaWriterBodies`/`CoaBranding`/`Sha256`），库统一由 `Cocoa.Compiler.coproj` 承载；`CoaReader.ExtractSource` 线性扫描定位顶层 `(source` + `CoaText.Unescape` 改 substring 取字符（当时本编译器 `string(char)` 是十进制码语义，该 bug 已由第五片修复；保留 substring 实现不变）；`OutputType=Cocoa` 自产 `.coa`（`(coa COCOA 1` 头 → `(symbols)`/`(bodies)`/`(manifest (requires any))`/`(branding ...)`/顶层 `(source <escaped>)` 负载 → `)` → `(checksum sha256:...)`）；`tools\build-sdk.cmd` 纯 ASCII 注释并委托新增 `tools\build-sdk.ps1`，全程自举 CLI（`Cocoa.Cli` 既不构建也不调用）；`Binder.co`/`IlDriver.co` 自举修复（ctor 链扩容、`IsFacadeClass` 统一、边界安全枚举访问器、`RegisterFacadeEnumRows` 局部缓存绕行数组长度 codegen 缺口）；跨库 `.coa` 负载符号/体注入与体链接打通。产物 `System.Core.coa` 284,736 B、`System.Collections.Immutable.coa` 3,211 B；`SelfHostCliProbe` 全绿（CLI 588,288 B、fixpoint cli==cli2）。

**进展（2026-12-17 第四片）**：自举 CLI 补 `add reference`/`remove reference`（行式 `.coproj` 编辑保留原排版，非 XML DOM；相对路径自实现 `CliRelativePath` 支持 `../` 与不同盘符回退、`CliPathSegments`/`CliSegAt` 分段，因自举 BCL 无 `Path.GetRelativePath`/`string.Replace`/`string.Split`）与 `inspect <file.coa>`（顶层节汇总 + 源码负载字节数 + `CoaReader.CanonicalDump` 符号签名视图）；行为差异清单（`.coa` 而非 native 元数据、错误走 stdout、行式编辑 vs DOM、ordinal vs 大小写不敏感）入 CHANGELOG；发现并绕行两个 codegen 缺口（字符串字面量上取 `.Length` 触发 `EmitExpression null`；自举产 `.coa` checksum 非 64 位 hex，`inspect` 如实暴露），均登记不掩盖。`SelfHostCliProbe` 全绿（CLI 597,504 B、fixpoint cli==cli2）。2026-12-23 刷新 bootstrap 至 **597,504 B**（`build-selfhost` 128 文件/1,545,617 B，sha256_equal=True）、B1=B2=**540,160 B**（`RebuildB1Probe`/`FixpointProbe`），`SelfHostCliProbe`/`SelfHostSelfTestProbe` 复跑通过；此前僵尸进程占锁通过重命名替换解除（旧文件移至 `.git` 内保留）。

**进展（2026-12-23 第五片）**：修复第四片登记的 `.coa` checksum 两处根因：`IlEmitter` 的 `string(x)` 改为 `ExprTypeOf` 推导实参类型并按可装箱类型发射（`char`/`bool`/`string`/`f64`/`i32`，`f32` 升 `f64`，用户 enum/struct 需装箱 token；`EmitExpressionAs` 保证转换与 `box` 栈类型一致），同步补 `ExprTypeOf` 的字符串下标 → `char`、`ToString`/`substring` 返回 `string`、`ToCharArray` → `char[]`；`Sha256.co` 显式 `let bitLen: i64 = i64(n) * 8`，规避自举 Binder 将二元整数表达式保守推断为 `i32` 导致 `>> 32` 被 IL 掩码成 `>> 0`。`SelfHostCliProbe` 增加 `string(char(...))`/`string('B')`/`string(s[0])`/`string(1 == 1)` 实跑断言与 `.coa` checksum 对 .NET SHA256 的精确比对（含 `inspect` 显示）。`SelfHostCliProbe`、`SelfHostSelfTestProbe`、`RebuildB1Probe`（B1 = 540,160 B）、`FixpointProbe`（B2==B1）通过；刷新 fixpoint bootstrap = **598,016 B**（SHA256 `BC9D8C2FCC673694…`）；`tools\build-selfhost.ps1`：128 个 `.co`/1,547,130 B，bootstrap=out=598,016 B、`sha256_equal=True`。语义说明：`string(char)` 现与 C# 一致返回字符本身（旧十进制码串行为即 bug）；`CoaText.Unescape` 保留 substring 实现不变。已知限制仍在：字符串字面量 `.Length`、`new i32[c.Get()]` 裸调用长度退化、BCL 缺 `Path.GetRelativePath`/`string.Replace`/`string.Split`、Binder 二元整数提升保守。

**进展（2026-12-23 第六片）**：落地时间戳增量缓存与剩余 CLI `run`/`dump` 面。增量语义对齐 C# `IncrementalCheck.IsUpToDate`（产物存在且无输入 `LastWriteTimeUtcTicks` 超过产物 → 最新；`--no-incremental` 跳过）；新增 Cocoa-only facade `File.GetLastWriteTimeUtcTicks(path): i64`（BCL 无此方法；C# 前端 `TryEmitCocoaOnlyFacadeMember` 名字特例、自举 `RequestBcl` 延迟解析 `File.GetLastWriteTimeUtc`+`DateTime.get_Ticks`）。`run` 保留脚本模式（`run <file.co>` 进程内自举解释器）并新增项目模式（`-p/--path`、`.coproj`/`.cosln`、默认目录单项目解析、build-then-launch 经 `ProcessSyscall.LaunchProcess`，实参以空格拼接——对 C# `ArgumentList` 的引号限制如实记载；自举产物为 managed-DLL 字节写 `.exe` 无 apphost，故 `run` 用 `dotnet "<exe>" <args>` 启动，与 C# `RunCommand` 直启 apphost 的差异文档化）。`dump` 为尽力而为的可读大纲（`CoaReader`/文本扫描 `(fn …)`/`(glb …)`/`(body …)`、`requires`/`namespaces`/`== bodies ==` 块计数；完整 `BoundNodePrinter` 函数体属后续片）。配套修复：`ProcessSyscall.LaunchProcess` C# 前端旧发射栈序错误（先压满三实参致 ctor 取到 workdir）+ 自举 `SetCallDelta` 对齐；`System.Diagnostics.Process`/`ProcessStartInfo` 需独立 `AssemblyRef`（非 CoreLib）否则运行期 `TypeLoadException`；LaunchProcess 发射不再 `Dispose`（`get_ExitCode` 后栈顶为退出码，`Dispose` 收到错误接收者 → 访问违例；`Process` 由 GC 终结，与 C# `using` 语义差异文档化）；自举脚本解释器 `EvalLiteral` 补字符串字面量分支（此前落 `ParseInt` 得 0）；`CoaReader.Tokenize` 的 token 数组由固定 1024 上限改为按需扩容 `PushToken`（此前 `dump`/`inspect` 处理 `System.Core.coa` 逾万 token 抛 `IndexOutOfRangeException`）。`SelfHostCliProbe` 扩展：增量 no-op/rebuild/`--no-incremental`/touch/delete/missing-input、`run` 项目模式参数与退出码透传、默认目录解析、脚本模式、错误分支（未知选项/缺失项目/非 `.coproj`|`.cosln`/缺失文件）、`dump` happy/错误路径；`SelfHostCliProbe`、`SelfHostSelfTestProbe`、`RebuildB1Probe`（B1 = 540,160 B）、`FixpointProbe` 通过；刷新 fixpoint bootstrap = **613,376 B**；`tools\build-selfhost.ps1`：128 个 `.co`/1,582,682 B，bootstrap=out=613,376 B、`sha256_equal=True`。

**进展（2026-12-24 第七片）**：修复 P2 语言缺口"方法体内裸读/裸写实例属性"（C# 隐式 `this.Prop`），并顺带定位与修复阻塞所有类样例的**三个预先存在缺陷**（此前误判为属性元数据损坏，实为 `Console.WriteLine` 重载/属性类型推断/静态字段访问）。① 裸属性缺口：`Binder` 新增 `ClassPropertyOwner`/`ClassPropertyTypeOf`（沿基类链镜像 `ClassFieldOwner`），`IsKnownName`/`InferTypeOfExpression` 认属性；`IlEmitter` 新增 `CurClassPropertyType`、`ExprTypeOf` 认属性、`VariableExpression` 发 `ldarg.0 + callvirt/call get_X`、`AssignmentExpression` 发 `set_X`（void 不留值）、`ProducesValue` 对裸属性写返回 false（避免 void setter 后 `Pop` 下溢）。② `Console.WriteLine`/`Write` 非字面量实参：static `FirstArgType` 无 binder、保守回退 `string` → MemberRef sig `void WriteLine(string)` 与压栈 i32 失配 → `InvalidProgramException`；修复为收集期注册 `i32`/`string` 双重载、发射期 `FirstArgTypeForBcl` 按 binder `ExprTypeOf` 选 sig。③ 跨类属性访问 `p.Age` 类型推断：`ExprTypeOf` 成员访问分支补 `ClassMethodType(owner+".get_"+name)`。④ 跨类静态字段访问 `Person.Count`：`IlDriver` 构建 `fieldStaticsX`（沿基类链），`SetClassFields` 增 `isStatic` 表，`IlEmitter` 对 static 字段发 `Ldsfld`/`Stsfld`（不发射接收者）。端到端：真实样例 `samples\Classes\CSharpClass\main.co` 经自举 CLI `compile` 产出 DLL、独立运行输出 `Bob`/`18`/`19`/`Hello, Alice`/`1`/`1`。**已知限制（登记不掩盖）**：static 字段初始化器仍在 `.ctor` 内以 `stsfld` 发射（未合成 `.cctor`），每次构造把 `Count` 重置为 0（正确应 `1`/`2`，待 `.cctor` 支持）；括号成员访问 `(expr).ToString()` 仍不支持。`SelfHostCliProbe` 扩展裸属性/WriteLine 非字面量/跨类属性/静态字段回归用例；`SelfHostCliProbe`、`SelfHostSelfTestProbe`、`RebuildB1Probe`（B1 = 540,160 B）、`FixpointProbe` 通过；刷新 fixpoint bootstrap = **615,936 B**；`tools\build-selfhost.ps1`：128 个 `.co`/1,587,997 B，bootstrap=out=615,936 B、`sha256_equal=True`。

**进展（2026-12-24 第八片）**：关闭第七片待办"静态字段初始化器未合成 `.cctor`"。`Binder` 字段初始化表加 `_fieldInitIsStatic`/`AddFieldInit(..., isStatic)`（含 static 自动属性后备字段），`SynthesizeStaticConstructor` 为含 static 初始化器的类在方法表末尾合成 `static .cctor`（按声明序只收 static 项），实例初始化仍并入源 `.ctor`，`MakeFieldInitStatement` 对 static 项改发裸 `NameExpression` 赋值；`IlDriver` 以既有布局公式为 `.cctor` 分配独立 MethodDef 行，新增 `IsSpecialMethodName`/`ClassHiddenMethodCount` 从方法查找表、继承/接口别名、当前类方法表排除 `.ctor`/`.cctor`，`.cctor` 用 flags `0x1891`（private static hidebysig specialname rtspecialname）与无 `this` 的 `void()` 签名发射。回归：`SelfHostCliProbe` 的 `Person.Count` 初值改为 `10`（防默认 0 掩盖 `.cctor` 未执行），断言 `Count1=11`/`Count2=12`；真实样例 `samples\Classes\CSharpClass` 经自举 CLI `build`（临时副本 net9.0）产 exe，运行输出 `Bob`/`18`/`19`/`Hello, Alice`/`1`/`2`、exit=0；临时探针验证 static 字段 `Counter.Value: i32 = 5` 无构造直接读取为 5、`Count = 5 + 5` 两次构造后 11/12。`tools\build-selfhost.ps1` 刷新 fixpoint bootstrap = **616,960 B**（128 `.co`/1,596,528 B，`sha256_equal=True`）；`SelfHostCliProbe`、`SelfHostSelfTestProbe`、`RebuildB1Probe`（B1 = 540,160 B）、`FixpointProbe` 通过；全量 SelfHosting（`COCOA_FAST=1`）294 通过/9 跳过/2 预存失败（B0 native 的 `BootstrapperInterpreterTests.B0_Run_Matches_CShaEvaluator`、`BootstrapperSmokeTests.B0_BuildsAndPrintsTokensAndTree`，均报 `'Path' is not a variable`）；本轮未改 C# 参考编译器，CodeAnalysis 未重跑（沿用上轮基线 2140 通过/1 预存失败）。**已知限制更新**：`.cctor` 限制解除；括号成员访问 `(expr).ToString()` 仍在；另发现预存静态属性跨类访问（`Counter.Value`，即使无初始化器）触发 `InvalidProgramException`，本片明确登记但不扩展修复。

**进展（2026-12-26 第十八片）**：关闭「lambda 内裸外层方法调用」缺口（`p_barecall` 报 `Unresolved method: GetV cc=0`）。根因：`PrepareLambdas` 把 lambda 体移入合成 `__lambda_N`/`__Env_N` 后，绑定阶段当前类变为合成类，裸 `CallExpression(IdentifierToken)` 不再按外层类方法解析；且 lambda 体本身就是裸调用时 `RewriteBareCalls` 只遍历子节点，根节点不改写。修复：`Binder.co` `PrepareLambdas` 新增 `ClassMethodFromAst`（遍历 `_root` 直读类方法，`_classMethod*` 表该阶段未填充）与 `MakeMemberCallFromBare`（裸调用首子 IdentifierToken 且命中外层类方法 → 构造 `MemberCallExpression`：实例 `this.GetV()`、静态 `ClassName.GetV()`，静态方法内裸调实例方法留给绑定诊断）；`RewriteBareCalls` 先判子节点再递归，记录 `bodyIdx` 供根裸调用在父节点内替换。验证：`p_barecall`=`bc=42` 且 ilverify Verified；边界 `p_barecall2`=`bs=43`/`bss=2`/`btop=42`（实例方法内裸静态+实例、静态方法内裸静态、顶层函数裸调用）；`p_barecall_s`=`bss=2`（根裸调用）；既有 33 探针复跑与基线一致；fixpoint bootstrap=out=**641,536 B**、`sha256_equal=True`；`ComputedPropertyProbe` 5 passed、`SelfHostCliProbe` 1 passed（新增 `bare=43` 断言）；全量 SelfHosting（`COCOA_FAST=1`）运行 50m25s：**294 通过/9 跳过/2 失败**，2 个失败均为预存 native B0 `'Path' is not a variable` 失败（与基线一致，`FixpointProbe` 本轮通过）。未触碰运行时/IDE/`Z:\Cocoa.Demos`、未改 C# 参考编译器。**已知限制更新**：lambda 内裸外层方法调用关闭（实例/静态/根裸调用）；仍登记：① 无类型 lambda 作为调用实参无目标注入；② 立即调用形嵌套 lambda（`p_thisnested`，根因是解析器把 `(lambda)(args)` 拆成括号 lambda + 独立语句，且 `(f)(1)` 被 `IsCastStart` 误判为 cast——解析器级 cast/调用歧义）；③ `fn:` 转换规则（`TypeRules.co`）；④ 嵌套 `fn:` 形参类型扁平拆分。

**进展（2026-12-27 第二十片）**：补齐 IL 栈操作/前缀 opcode 表与汇编器栈模型 + `sizeof(用户 struct)` 真实发射。两表（C# `IlOpCodeTable.cs` + `.co` `IlOpCodeTable.co`）同步新增 `Ldobj` 0x71/`Stobj` 0x81/`Cpobj` 0x70/`Ldtoken` 0xD0/`Sizeof` 0xFE1C/`Initblk` 0xFE18/`Cpblk` 0xFE17/`Localloc` 0xFE0F/`Ckfinite` 0xC3/`Volatile` 0xFE13/`Unaligned` 0xFE12/`Tailcall` 与 `Tail` 均 0xFE14（别名 `tail.`）/`Readonly` 0xFE1E；操作数类型：`Initblk/Cpblk/Localloc/Ckfinite/Volatile/Tailcall/Tail/Readonly`→InlineNone、`Unaligned`→ShortInlineI、`Ldobj/Stobj/Cpobj/Ldtoken/Sizeof`→InlineType。栈模型：C# `StackDelta` 补 `Stobj`/`Cpobj`=-2、`Initblk`/`Cpblk`=-3、`Unaligned`(0xFE12) 特判 0；`.co` `StackDelta` 补 `Ldtoken`/`Sizeof`=+1、`Stobj`/`Cpobj`=-2、`Initblk`/`Cpblk`=-3。`sizeof(struct)` 真实发射：`Binder.co` sizeof 分支先查 `FindTypeRow`+`IsValueTypeClass` 返回 `BoundTypeOperatorExpression`，否则回退 `SizeOfPrimitive` 折叠；`BoundTypeOperatorExpression.co` 增 `_typeName`/`TypeName`，`Type` 按 `IsTypeOf` 返回 `"string"`/`"i32"`；`IlEmitter.co` `TypeOperatorExpression` 分支发 `EmitOperand("Sizeof", 8, UserTypeDefToken(tname), -1)`；局部变量 `to`→`top`（`to` 为 `.co` 关键字 `ToKeyword`）。验证：`p_sizeof.co`（`struct Point`+`sizeof(Point)==8`）编译 ok/运行 `EXIT=42`/ilverify `Verified`；lambda 探针回归通过（`imm_b` InvalidProgram、`imm_h`/`imm_h2` 为已知形态②限制）；refresher bootstrap 第二轮 `sha256_equal=True`、bootstrap=**645,120 B**；全量 SelfHosting（`COCOA_FAST=1`）运行 1h39m：**295 通过/9 跳过/2 失败**（2 个均为预存 native B0 `'Path' is not a variable`，与基线一致；`FixpointProbe`/`IlAssemblerDifferentialTests`/`IlOpCodeTableDifferentialTests`/`SizeofProbe` 通过）；C# `IlOpCodeTableTests`（`BlockAndPrefixOpcodes_MatchClrEncodings`、`TypeTokenOpcodes` 增 `Ldobj/Stobj/Cpobj`）定向通过。**已知限制**：`typeof` 仍编译期折叠为类型名字符串（未做真实 `Type` 发射）；`Stind_I` 两表 0x5A（与 CLR 0xDF 不符）保持既有约定；`.co` `Starg`/`Starg_S`/`Stloc_S` 栈增量 0、`Starg_S` 未入 C# 表/差分清单；`volatile` 字段修饰/`stackalloc`/`Ldobj/Stobj/Cpobj/Initblk/Cpblk` 语言级语法未做（本片仅 opcode 表/栈模型）。

**进展（2026-12-26 第十九片）**：关闭「立即调用形嵌套 lambda `((x)=>expr)(args)`」的**顶层形态**缺口（`p_thisnested` 报 `Variable 'k' doesn't exist.`、`p_barecall_n` 报 `Variable 'x' doesn't exist.`）。根因：`Parser.co` `ParsePostfixChain` 只处理 `.`/`[`/`++`/`--`，不处理 `(`，故 `(lambda)(args)` 被拆成「括号包裹 lambda」+「独立语句 `(args)`」，`(args)` 落到外层函数体作用域（`Nest` 只有参数 `k`，`x` 未知）；`(f)(1)`（f 为函数值变量）被 `IsCastStart`（`Look=Identifier、Look2=)`、Look3=表达式起始）误判为 cast `(CastExpression (f) (1))`，实测 `pf=1` 而非 42——C# 参考 `Parser.cs` `IsCastStart`/`ParseCastExpression` 同样有该歧义，属预存共享行为。修复：`Parser.co` `ParsePostfixChain` 在 `.`/`[` 分支后新增 `OpenParenthesisToken` 分支：接收者为复合节点（括号/this/new/字面量等，标识符/成员调用已由 `ParseIdentifierPostfix`/DotToken 分支消费）时构造 `CallExpression`（child0=接收者 + `(`/实参/`)`），`result=call` 继续后缀链。`Binder.co` `CallExpression` 绑定分支开头新增复合接收者提前路径（child0 非 token 时 `CheckNode` 接收者+实参后 `return`，避免空名报 `Function '' doesn't exist.`）。`PrepareLambdas` 新增 `LowerImmediateLambdaCall`（**仅形态①**：lambda 体顶层即 `((lambda)(args))` 时，内层 lambda 提为临时局部 `let __tmpN: fn:Ret:P1... = <lambda>`，调用改 `__tmpN(args)`，体改块体 `{ let ...; return __tmpN(args) }`；内层形参须已标注类型，无类型形参返回 null 交由诊断；`retTy` 由 `InferAstExprType` 推断、失败回落 i32；新增 `_lambdaTempCounter` 字段并在 `Binder.Create` 初始化）。调用点在目标 `fn:` 回填之后、捕获检测之前。验证：`p_thisnested`=`tn=42`、`p_barecall_n`=`bn=2`（均 ilverify Verified，此前 `Variable 'k'/'x' doesn't exist.`）；边界探针 `imm_f`=`immf=42`（多参立即调用）、`imm_g`=`immg=42`（void 立即调用）；既有全部探针复跑与基线一致（含 `p_barecall*`、`p_thisnested2`、`p_ov*`、`p_fncap*` 等）；`p_fncap6`（`Cannot assign 'fn:i32:i32' to 'i32'.`）、`p_carg1`（ilverify 4 错但运行 `calltyped=42/calluntyped=42/calluntyped2=42/compose=41`）、`imm_b`（无类型块体 lambda InvalidProgram）在 HEAD bootstrap 复现相同结果，均为**既有**失败。fixpoint bootstrap=out=**643,584 B**、`sha256_equal=True`；`ComputedPropertyProbe` 5 passed、`SelfHostCliProbe` 1 passed（修正 `let fdesc` 重赋值 → `var fdesc`，C# 前端把 `let` 赋值视为只读）。未触碰运行时/IDE/`Z:\Cocoa.Demos`、未改 C# 参考编译器。**已知限制更新**：立即调用形嵌套 lambda 顶层形态关闭；仍登记：① 块体/嵌套表达式中的立即调用（形态②，`imm_h`/`imm_h2`/`p_imm1` 报 `Unresolved method: cc=0`）——发射器 `CallExpression` 仍假定 child0 为标识符，不认复合接收者；且无类型块体 lambda 有既有 invalid-IL 缺陷（`imm_b`，HEAD 同样 InvalidProgram）；② `(f)(1)`（f 为函数值变量）仍被 `IsCastStart` 误判为 cast（`p_parencall`=`pf=1`），C# 参考 `Parser.cs` `IsCastStart` 同样有该歧义；③ `fn:` 转换规则（`TypeRules.co`）未补；④ 嵌套 `fn:` 形参类型在 `FnParamTypesOf`/`FnParamTypeAt` 按 `:` 扁平拆分暂不适用；⑤ 方法组推断绑定侧 `FindClassMethodFnIndex` 仍取首个同名（仅无显式目标类型的歧义场景）。另：无类型 lambda 作为调用实参（`Apply((x)=>x+1, 41)`）经 `p_carg1` 证实已通（`calluntyped=42`），从限制清单移除（实为第十七片形参回填关闭）。

**进展（2026-12-26 第十七片）**：关闭「无类型 lambda 形参 `(x) => ...` 按目标 `fn:` 类型回填」缺口（`p_untypedparam` 报 `L4:C31 unexpected token FatArrowToken`）。根因：`Parser.co` `ParseParenthesizedOrLambda` 门禁只识别 `()`/`标识符 :`，未识别 `(x) =>`，括号按 `ParenthesizedExpression` 解析后 `=>` 落成独立语句；`PrepareLambdas` 对无类型形参 `ParameterType="?"`，合成 lambda 方法签名缺形参类型。C# 参考解析器同样报「lambda 参数须显式标注类型」诊断（绑定层已支持 `expectedType` 推导）。修复：`Parser.co` 泛型括号路径收集 `parts`/`seps`，`Match(")")` 后 `_cur` 为 `FatArrowToken` 且括号内全为标识符时重释为 `LambdaExpression`（形参无类型子句；用 `KindName()` 判定因 `Match` 已推进）；非 lambda 保留 `ParenthesizedExpression`/`TupleExpression` 原形。`Binder.co` `PrepareLambdas` 在 `targetFnDesc` 存在时按 `FnParamTypeAt` 回填无类型形参并给 `Parameter` 追加 `MakeTypeClauseFromDesc`。C# 参考同步：`Parser.cs` 移除隐式形参诊断（`sawImplicit` 与缺省类型保留），更新 `LambdaSyntaxTests.Co_Lambda_ImplicitParameter_Parses` 与 `LambdaBindingTests.Binder_Lambda_MixedImplicitExplicit_Diagnosed`。验证：`p_untypedparam`=`up=42` 且 ilverify Verified；边界 `p_untyped2`=`up2`/`upv`/`upcap`/`upblk`/`upfld`/`upthis=42`；既有 31 探针复跑与基线一致；fixpoint bootstrap=out=**640,000 B**、`sha256_equal=True`；`ComputedPropertyProbe` 5 passed、`SelfHostCliProbe` 1 passed（新增 `untyped`/`untyped2`/`untypedv` 断言）；C# `Cocoa.Tests.CodeAnalysis` Lambda 定向 80 passed，全量 CodeAnalysis 2140 通过/1 预存失败（`UiCoreTests.RenderBackend_Contract_Evaluator`）；全量 SelfHosting（`COCOA_FAST=1`）运行 59m48s：**293 通过/9 跳过/3 失败**，其中 2 个为预存 native B0 `'Path' is not a variable` 失败（与基线一致），1 个为 `FixpointProbe.Run` 的 `B1.final.dll` 顺序门禁失败（末尾 `RebuildB1Probe` 已刷新 `B1.final.dll`，单独复跑 `FixpointProbe` 1 passed，有效基线 294/9/2）。未触碰运行时/IDE/`Z:\Cocoa.Demos`。**已知限制更新**：无类型 lambda 形参在目标 `fn:` 上下文（声明/字段赋值）回填关闭；仍登记：① 无类型 lambda 作为调用实参无目标注入；② 立即调用形嵌套 lambda（`p_thisnested`）；③ 裸外层方法调用（`p_barecall`）；④ `fn:` 转换规则（`TypeRules.co`）；⑤ 嵌套 `fn:` 形参类型扁平拆分。

**进展（2026-12-26 第十六片）**：关闭「重载方法组按目标 `fn:` 类型决议」缺口（`p_overload` 输出 `ov=2,23` + `ilverify DelegateCtor` 错误）。根因：`IlEmitter.co` 的实例/静态方法组分支只用裸键 `owner.name`（线性命中首个同名方法），未用目标 `_currentFuncValueDesc` 参数签名匹配已有签名键 `owner.name(t1,t2)`；类内裸方法组与顶层函数方法组同样取首个同名声明。修复：新增 `FnParamTypesOf`（复用 `SplitFnParams` 拆 `fn:Ret:P1...`）与 `MethodGroupSigKey`（按目标描述符构造签名键）；实例方法组在 `ClassMethodToken(签名键) >= 0` 时用签名键并以其推导 fallback 描述符；静态方法组对称用 `ClassStaticToken`/`ClassStaticMethodType`；同类裸方法组优先 `CurClassMethodIndexBySignature`，顶层优先 `MethodIndexBySignature`，失败回退原索引；`EmitExpressionAs` 对 `fn:` 目标类型统一保存/注入/恢复 `_currentFuncValueDesc`（覆盖变量声明/返回/字段属性赋值，关闭 `b.g = m.F`）。验证：`p_overload`=`ov=2,42` 且 ilverify Verified；边界探针 `p_ov2`=`ov2=2,42`、`p_ov3`=`ov3=44`/`ov4=2,42`/`ov5=42`、`p_ov4`=`ov6=42` 全部 ilverify Verified；既有 18 探针复跑与基线一致；fixpoint bootstrap=out=**638,976 B**、`sha256_equal=True`；`ComputedPropertyProbe` 5 passed、`SelfHostCliProbe` 1 passed（新增 `ov`/`ovs`/`ovbare`/`ontop`/`ovarg`/`ovfld` 断言，`Ov`/`OvS` 类与顶层重载 `On`）；全量 SelfHosting（`COCOA_FAST=1`）运行 49m10s：**294 通过/9 跳过/2 失败**，2 个失败均为预存 native B0 `'Path' is not a variable` 失败（与基线一致，`FixpointProbe` 本轮通过）。未触碰运行时/IDE/`Z:\Cocoa.Demos`、未改 C# 参考编译器。**已知限制更新**：重载方法组关闭；仍登记：① 无类型 lambda 形参 `(x)=>...`；② 立即调用形嵌套 lambda（`p_thisnested`）；③ 裸外层方法调用（`p_barecall`）；④ `fn:` 转换规则（`TypeRules.co`）未补；⑤ 嵌套 `fn:` 形参类型（高阶函数类型）在 `FnParamTypesOf` 扁平拆分暂不适用。

**进展（2026-12-26 第十五片）**：关闭「成员式函数值字段调用」缺口（`this.g(k)` 报 `Unresolved bcl member: Box.g tk=ThisExpression`、`b.g(1)` 报 `Unresolved bcl member: b.g tk=VariableExpression`，仅裸名 `g(k)` 已通）。根因：IlEmitter `MemberCallExpression` 只查实例方法/BCL，不认 receiver 的 `fn:` 类型字段；`ExprTypeOf` 的 `MemberCallExpression` 返回类型推断同样缺 `fn:` 字段路径（`b.g(1).ToString()` 因此不 box → ilverify `StackUnexpected`）。修复：`IlEmitter.co` `MemberCallExpression` 兜底前新增「函数值字段调用」路径（`GlobalFieldTypeOf(owner+"."+member)` 回退 `CurFieldTypeOf` 为 `fn:` 时发 receiver + `ldfld`/`ldsfld` + `callvirt Invoke`）；`ExprTypeOf` 的 `MemberCallExpression` 分支同样先查 `fn:` 字段返回 `FnReturnTypeOf`。另修复「字段赋值处 lambda 目标 fn: 类型注入」：`Binder.co` 新增 `ClassFieldTypeFromAst`（PrepareLambdas 阶段 `_classField*` 表未填充，遍历 `_root` 直读类字段子句）与 `PrepareLambdas` 的 `AssignmentExpression` 分支，左侧 `MemberAccessExpression` 字段类型为 `fn:` 时作为右侧 lambda 目标描述符（关闭 `b.g = (x)=>Console.WriteLine(...)` void 字段赋 `Action\`1`，此前错配 `Func\`2` 致 ilverify `ReturnMissing`）。`fvFieldDesc` 用 `var`（C# 前端把 `let` 赋值视为只读）。验证：探针 `p_fldcall2`=`box=42`（类内 `this.g(k)`）、`p_fldcall3`=`box=42`（跨对象 `b.g(1)`+`.ToString()`）、`p_fldcall5`=`bc=42`（跨对象类内 receiver 为形参）、`p_fldcall4`=`gv=42`（void 字段赋值 + `this.hv(k)`），`ilverify` 零错误；既有 23 探针全部复跑与基线一致；fixpoint bootstrap=out=**637,952 B**、`sha256_equal=True`（`let`→`var` 语义等价产物不变）；`ComputedPropertyProbe` 5 passed、`SelfHostCliProbe` 1 passed（新增 `membox`/`membox2`/`membox3`/`memboxv=42` 断言，`FnBox` 类）；全量 SelfHosting（`COCOA_FAST=1`）运行 56m43s：**293 通过/9 跳过/3 失败**，其中 2 个为预存 native B0 `'Path' is not a variable` 失败（与基线一致），1 个为 `FixpointProbe.Run` 的 `B1.final.dll` 顺序门禁失败（本轮 `RebuildB1Probe` 晚于其运行；末尾已刷新 `B1.final.dll`，单独复跑 `FixpointProbe` 1 passed，有效基线 294/9/2）。未触碰运行时/IDE/`Z:\Cocoa.Demos`、未改 C# 参考编译器。**已知限制更新**：成员式函数值字段调用与字段赋值处 void lambda 目标类型注入关闭；仍登记：① 无类型 lambda 形参 `(x)=>...`（`p_untypedparam`）；② 重载方法组未按目标 `fn:` 决议（`p_overload` 仍 `ov=2,23`）；③ 立即调用形嵌套 lambda（`p_thisnested`）；④ 裸外层方法调用（`p_barecall`）；⑤ `fn:` 转换规则（`TypeRules.co`）未补。

**进展（2026-12-25 第十四片）**：关闭「lambda 内 `this` 与外层实例成员捕获」缺口（`p_thisfield` 报 `Unknown member owner`、`p_barefield` 报 `Variable 'v' doesn't exist.`）。根因：`PrepareLambdas` 未跟踪 lambda 所在类名与实例方法上下文，lambda 移入合成环境类后 `this` 指向 env 实例（env 类无外层类字段），裸外层字段名也不在 lambda 作用域内。修复：`Binder.co` 新增 `_lambdaClass`/`_lambdaClassNode`/`_lambdaInStatic` 成员（`Binder.Create` 工厂初始化）；`PrepareLambdas` 新增 `ClassDeclaration` 分支（进入类记录类名/类声明节点，退出恢复），`FunctionDeclaration` 分支设置/恢复 `_lambdaInStatic = MethodIsStatic(node)`，并把当前类实例字段名/类型经新增 `ScanClassInstanceFields`（直读 ClassDeclaration AST，`_classField*` 表在 `WalkTopMembers` 之后才填充）注入 lambda 作用域（值快照捕获，关闭裸字段）；lambda 分支在类实例方法内且体含 `ThisExpression`（新增 `SubtreeUsesThis`）时捕获 `__this`（类型=外层类名）并用新增 `RewriteThisToVar` 把体内 `this` 改写为 `__this`，嵌套 lambda 作用域注入 `__this` 供传播。`IlEmitter.co` `ClosureExpression` 捕获发射对 `__this` 特判：当前作用域已有 `__this` 局部/字段（外层已捕获的嵌套场景）→ 按普通 `VariableExpression` 发射；否则发射 `ldarg.0`（lambda 直接在外层类实例方法内创建，this 指针）。验证：探针 `p_thisfield`=`thisf=42`、`p_barefield`=`baref=42`、`p_thiscall`=`tc=42`（`this.GetV()` 方法调用）、`p_thisnested2`=`tn2=42`（块体嵌套 lambda 传播 `__this`），`ilverify` 零错误；既有 16 探针全部复跑与基线一致（`p_overload` 仍 `ov=2,23` 属已知未修复）；fixpoint bootstrap=out=**635,904 B**、`sha256_equal=True`；`SelfHostCliProbe`+`ComputedPropertyProbe` 6 passed（新增 `thisf=42`/`baref=42`/`thiscall=42`/`thisnest=42` 断言，`ThisCap` 类）；`RunDotnet` 子进程等待超时由 60s 放宽到 120s（dump 大 `System.Core.coa` 输出 ~303K 字符实测 ~52-57s，60s 余量不足曾致 Kill 后 `ExitCode=-1` 假失败）。未触碰运行时/IDE/`Z:\Cocoa.Demos`、未改 C# 参考编译器。**已知限制更新**：lambda 内 `this`/外层实例成员捕获（`this.字段`/`this.方法`/裸外层字段）关闭；仍登记：① 无类型 lambda 形参 `(x)=>...`（需目标 `fn:` 类型回填，`p_untypedparam` 报 `unexpected token FatArrowToken`）；② 重载方法组未按目标 `fn:` 类型决议（`p_overload` 仍 `ov=2,23` 而非 `2,42`）；③ 成员式函数值字段调用 `this.g(k)`/`b.g(k)`（`p_fldcall2`/`p_fldcall3` 报 `Unresolved bcl member`，仅裸名 `g(k)` 关闭）；④ 立即调用形嵌套 lambda `((x)=>...)(k)` 的 `this` 捕获（`p_thisnested` 报 `Variable 'k' doesn't exist.`，块体/赋值形嵌套 lambda 已通）；⑤ 裸外层方法调用（lambda 内 `Foo(x)` 非 `this.` 限定）暂未支持；⑥ `fn:` 转换规则（`TypeRules.co`）未补。

**进展（2026-12-25 第十三片）**：关闭 lambda 闭包捕获与函数值字段调用的四组缺口。① 对象/数组捕获：`InferAstExprType` 未处理 `ObjectCreationExpression`/`ArrayCreationExpression`/`LambdaExpression`，默认返回 `i32`，导致环境类捕获字段与 ctor 形参类型错误（`new Holder()` 捕获报 `cannot pass 'i32' to 'Holder'`，数组捕获运行期 `InvalidProgramException`）。修复：`Binder.co` 的 `InferAstExprType` 新增对象创建（类名/泛型 mangled 名）、数组创建（`T[]`）、lambda 字面量（`ParameterType` + 体推理拼 `fn:Ret:P1...`，缺类型返回 `?`）；lambda 返回类型子句改用 `MakeTypeClauseFromDesc` 支持 `fn:`/数组/类名。② 捕获函数值字段调用：`SubtreeUsesName` 不识别 `CallExpression` 首子裸 `IdentifierToken` 被调名 → 捕获列表为空；修复为识别 `CallExpression` 首 token。`IlEmitter.co` 的 `CallExpression` 取 `callHeadType = VarTypeOf(name)`，为空回退 `CurFieldTypeOf(name)`；间接调用 receiver 在 local/param 未命中时查当前类字段（实例 `Ldarg 0 + Ldfld`、静态 `Ldsfld`），`callvirt Invoke` 复用 `callHeadType`，关闭 `g(k)`（含环境字段）与类内裸字段函数值调用。③ 嵌套 lambda：`PrepareLambdas` 递归 lambda 体仍传外层 `outerLocals`，`CollectLocalNames` 跨越 `LambdaExpression` 把内层局部误收进外层作用域；修复：`CollectLocalNames` 在 `LambdaExpression` 处停止，lambda 分支完成后构建“外层作用域 + 本 lambda 形参（覆盖同名类型）+ 本 lambda 体局部（跳过嵌套 lambda）”作用域再递归，已生成 lambda（含 `name` token）加幂等守卫避免追加回 `_root` 的环境类/顶层函数被二次展开。④ 外层形参捕获：`FunctionDeclaration` 分支先登记显式 `Parameter`（名/类型）再收局部，关闭返回闭包捕获函数形参与类方法内 lambda 捕获方法形参。验证：探针 `capture3`/`capture3b`=`objcap=8`、`capture5`=`arrcap=7`、`p_fncapture`=`fncap=41`、`p_fncap2/4/5`=`fncap=42`、`p_fnparamcap`=`paramcap=56`、`p_nested`=`nest=42`、`p_nested2`=`nest2=42`、`p_retcap`=`retcap=42`、`p_methparam`=`methparam=42`、`p_fldcall`=`box=42`，`ilverify` 零错误；既有 24 探针复跑全过，`p_inherit`=`inh=42` 复跑通过；fixpoint bootstrap=out=**633,344 B**、`sha256_equal=True`；`SelfHostCliProbe`+`ComputedPropertyProbe` 6 passed（新增 `objcap=8`/`arrcap=7`/`fncap=41`/`nest=42`/`mk=42`/`mparam=42` 断言）；全量 SelfHosting 293 通过/9 跳过/3 失败（49m42s），其中 2 个为预存 native B0 `'Path' is not a variable` 失败，1 个为 `FixpointProbe.Run` 的 `B1.final.dll` 顺序门禁失败（本轮 `RebuildB1Probe` 晚于其运行；末尾已刷新 `B1.final.dll`=565,248 B，单独复跑 `FixpointProbe` 1 passed，有效基线 294/9/2）。未触碰运行时/IDE/`Z:\Cocoa.Demos`、未改 C# 参考编译器。**已知限制更新**：对象/数组/嵌套/形参捕获与裸名函数值字段调用关闭；仍登记：lambda 内 `this`/外层实例成员捕获（`p_thisfield` `Unknown member owner`、`p_barefield` `Variable 'v' doesn't exist`）、无类型 lambda 形参 `(x)=>` 解析（`p_untypedparam` 报 `unexpected token FatArrowToken`）、重载方法组按目标 `fn:` 决议（`p_overload` 仍 `2,23`）、成员式函数值字段调用 `this.g(k)`/`b.g(k)`（`p_fldcall2`/`3` `Unresolved bcl member`）、`fn:` 转换规则（`TypeRules.co`）；另更正第十二片继承方法组表述：简单 `Derived extends Base` + `d.Twice` 已通过（`inh=42`），复杂继承/重写待回归。

**进展（2026-12-25 第十二片）**：关闭第十一片登记的「实例方法组（`c.Square` 绑定为字段访问）」，并同时支持跨类静态方法组（`MathX.Square`）。根因：Binder 成员访问只识别字段/属性，不识别方法组（`InferTypeOfExpression` 对 `c.Square` 返回 `?`，`_hasFunctionValue` 未置位）；IlEmitter `MemberAccessExpression` 找不到字段即报 `Unresolved field`。修复：`Binder.co` 新增 `FnDescOfFunction(index)`（跳过 `this` 构造 `fn:Ret:P1...`），`InferTypeOfExpression` 的 `MemberAccessExpression` 分支（`MemberOwnerTypeOf`）与 `ThisExpression` 分支在字段/属性之后经 `FindClassMethodFnIndex` 识别方法组，返回描述符、置 `_hasFunctionValue = true` 并 `NoteFunctionType`；`IlEmitter.co` 在字段/getter 未命中后：`ClassMethodToken(owner+"."+name)` 命中实例方法 → 引用类接收者 `EmitExpression(Child(0))` + `ldftn` + `newobj FuncCtorForDesc(fdesc)`（target = 接收者）；`ClassStaticToken(owner+"."+name)` 命中跨类静态方法 → `ldnull` + `ldftn` + `newobj`；`fdesc` 优先 `_currentFuncValueDesc`，否则由 `ClassMethodType`/`ClassStaticMethodType` + `CallParamTypeAt`/`CallParamCountAt` 推导。验证：探针 `instmg1`=`instmg=36`、`instmg2`=`ung=36 arg=25 two=42 show=42 self=49 new=16`、`staticmg1`=`smg=36 smg2=42 say=42`，ilverify 零错误；既有 17 探针全部复跑通过（共 20）。fixpoint bootstrap=out=**630,784 B**、`sha256_equal=True`；`SelfHostCliProbe` 新增 `img=36`/`img2=49`/`imarg=25`/`img3=42`/`show=42`/`smg=27` 断言，+`ComputedPropertyProbe` 通过（6 passed）；全量 SelfHosting（`COCOA_FAST=1`）**294 通过/9 跳过/2 预存失败**（`BootstrapperSmokeTests.B0_BuildsAndPrintsTokensAndTree` 与 `BootstrapperInterpreterTests.B0_Run_Matches_CShaEvaluator` 的 native 版，均报 `src\Cocoa.Co\Cli\Main.co` 中 `'Path' is not a variable`，与既有基线一致，非本片引入；52m59s）。未触碰运行时/IDE/`Z:\Cocoa.Demos`、未改 C# 参考编译器。**已知限制更新**：实例方法组（引用类接收者）与跨类静态方法组关闭；仍登记：`fn:` 转换规则（`TypeRules.co`）未补、值类型（struct）接收者实例方法组（需装箱）、重载方法组取首个同名方法、基类继承实例方法组经派生类接收者未支持。

**进展（2026-12-25 第十一片补充）**：预扫描顶层函数返回类型，关闭第十一片登记的「无类型声明 / 调用实参」两形 void lambda。`InferAstExprType` 对方法调用保守返回 `i32`（函数符号在 `WalkTopMembers` 后注册），故 `let a = (x:i32)=>Log(x)` 与 `Invoke((k:i32)=>Log(k), 7)` 的 lambda 仍推断为 `i32`。`Binder.co` 新增 `_preFnNames`/`_preFnRets`/`_preFnCount` 与 `PrescanTopFunctions`/`RecordPreFn`/`PreFnReturnOf`（`BindCompilationUnit` 在 `PrepareLambdas` 前扫描顶层 `FunctionDeclaration` 的 name→返回类型，跳过类内方法防跨类同名歧义；字段经 `Binder.Create` 工厂初始化——自举不支持字段初始化器），`InferAstExprType` 的 `CallExpression` 分支按名查表返回真实类型（`void` 调用得 `void`）。验证：探针 `untypedvoid1`=`ut=42`、`voidarg1`=`ca=7`，既有 17 探针全部复跑通过；fixpoint bootstrap=out=**629,760 B**、`sha256_equal=True`；`SelfHostCliProbe` 新增 `uvl=42`/`cal=42` 断言（+`vlam=42`/`vcap=42`），+`ComputedPropertyProbe` 通过（6 passed）。未触碰运行时/IDE/`Z:\Cocoa.Demos`、未改 C# 参考编译器。**已知限制更新**：void 返回 lambda（声明目标上下文、无类型声明、调用实参三形）全部关闭；仍登记：实例方法组（`c.Square` 绑定为字段访问）、`fn:` 转换规则（`TypeRules.co`）未补。

**进展（2026-12-24 第十一片）**：修复 void 返回 lambda（`Action` 委托 lambda 写法）报 `Cannot return 'void' from function '__lambda_0' returning 'i32'`。根因：`PrepareLambdas` 在 `WalkTopMembers` 前运行，`InferAstExprType` 对方法调用保守返回 `i32`，无法从 AST 推得 void 返回，合成的 `__lambda_N` 返回类型被固定为 `i32`。修复：`PrepareLambdas` 新增 `targetFnDesc` 参数，`VariableDeclaration` 分支从声明处 `fn:` 类型子句（`let a: (i32)->void`）提取目标描述符，lambda 分支据此覆盖 `retTy`（`FnReturnTypeOf(targetFnDesc)`）与 `fdesc`（= targetFnDesc，→ `Action\`N`），合成的 `__lambda_N` 返回 `void`；`retTy != "void"` 的返回校验对 void 函数自动跳过，`return <voidCall>` 合法。验证：探针 `voidlambda1`=`log=42`（非捕获）、`voidcap1`=`hi world`（捕获+void）、`voidmulti1`=`p=42`（两参 void lambda）、`voidblk1`=`blk=42`/`typed=42`（块体 void + 目标上下文非 void lambda），既有 12 探针全部复跑通过；`tools\build-selfhost.ps1` 刷新 fixpoint bootstrap=out=**628,224 B**、`sha256_equal=True`；`SelfHostCliProbe`+`ComputedPropertyProbe` 通过（6 passed），`SelfHostCliProbe` 新增 `vlam=42`/`vcap=42` 断言；全量 SelfHosting（`COCOA_FAST=1`）294 通过/9 跳过/2 预存失败（`BootstrapperSmokeTests.B0_BuildsAndPrintsTokensAndTree` 与 `BootstrapperInterpreterTests.B0_Run_Matches_CShaEvaluator` 的 native 版，均报 `src\Cocoa.Co\Cli\Main.co` 中 `'Path' is not a variable`，与第八/十片基线一致，非本片引入）。未触碰运行时/IDE/`Z:\Cocoa.Demos`、未改 C# 参考编译器（CodeAnalysis 未重跑，沿用基线 2140 通过/1 预存失败）。**已知限制更新**：void 返回 lambda（声明目标上下文形）关闭；仍登记：调用实参处的 void lambda（需调用方形参签名，`PrepareLambdas` 阶段函数未绑定）、无类型声明的 void lambda（`let a=(x)=>Log(x)`，需体推断识别 void 调用）、实例方法组（`c.Square` 绑定为字段访问）、`fn:` 转换规则（`TypeRules.co`）未补。

**进展（2026-12-24 第十片）**：关闭第九片登记的"完整函数类型参数（`(A,B)->R`、lambda/闭包回调）"，并修复多 delegate 形状元数据错位与闭包捕获字段类型 i32 硬编码。① 函数类型语法与绑定：`Parser.co` 新增 `ParseFunctionTypeClause`/`ParseFunctionTypeParam`/`ParseTypeReference`（`(` 参数逗号分隔、可嵌套、`[]`/泛型后缀）；`Binder.co` `TypeOfClause` 的 `FunctionType` 分支输出 `fn:<ret>:<p1>:<p2>...` 描述符并登记 `NoteFunctionType`；`CheckNode`/`CheckTypeClause` 递归校验函数类型；`ExprTypeOf`/`InferTypeOfExpression`/`LocalTypeForSig` 识别 `fn:`，使 `(i32)->i32` 等作参数/局部/字段/返回类型可绑定检查。② 委托元数据泛化：此前仅 `Func`2<i32,i32>` 一种形状，多参/void 形状把 Func`N 定义 TypeRef 行解析错位（ilverify 报 `Int32<Int32,Int32>..ctor`/`Int32<Int32,Int32,Int32>.Invoke` MissingMethod）；`IlDriver.co` 新增 `_funcDefRowKeys/Vals/Count`/`FuncDefRowForSig`/`FuncDefKeyOf`/`FnTypeToSigDesc`，按「每 fn: 描述符一对 `.ctor`/`Invoke` MemberRef + 一个 TypeSpec（GENERICINST CLASS <Action`N/Func`N>）」，每 `(kind,arity)` 一个定义 TypeRef；`IlEmitter.co` 新增 `_funcDescs`/`_funcCtorTokens`/`_funcInvokeTokens`/`_funcTypeDefRows`/`FuncCtorForDesc`/`FuncInvokeForDesc`/`FuncTypeDefRowForDesc`，闭包/method-group/callvirt 按描述符选 token，变量声明与调用实参上下文注入目标类型。③ off-by-one：`funcTypeRow` 须为 1-based 元数据行号（`typeRefCount - funcDefCount + 1`），原先 0-based 致定义行指向 `System.Int32`。④ 闭包捕获字段类型：`CollectLocalNames` 增并行 `types` 数组、新增 `LocalDeclTypeOf`/`MakeTypeClauseFromDesc`/`MakeFunctionTypeNode`（标识符/`T[]`/`fn:` 回构），`AddEnvClass` 捕获字段与 ctor 形参按捕获项真实类型（i32/string/bool 验证，泛型 mangled 名回退 i32）。⑤ 跨前端兼容：`.co` 不得用 C# 词法器关键字作标识符（`init`→`InitKeyword`、`let pi` 强制只读），改名后 `ComputedPropertyProbe`（C# 前端解析全语料）通过；`dkey.substring(1)` 单参在 C# 前端被拒 → `substring(1, len-1)`。回归：`SelfHostCliProbe` 新增函数类型用例（Func`2/Func`3/Action`1 + 捕获闭包 + 函数类型参数 lambda 实参：`lambda=42`/`mg=40`/`log=11`/`mg2=42`/`cap=42`/`fn1=42`/`fn2=42`）；独立探针（bootstrap CLI 编译运行 + ilverify 零错误）`lambda1`=42/`fntype1`=42/`methodgroup1`=16/`multi1`=42/`action1`=42/`methodgroup2`=42/`capture1`=42/`voidmulti`=42/`mixed1`=42/42/21/99/`capture2`（string 捕获）=5/15/`capture4`（bool 捕获）=42。`tools\build-selfhost.ps1` 刷新 fixpoint：128 个 `.co`/1,627,561 B，bootstrap=out=**627,712 B**、`sha256_equal=True`；`SelfHostCliProbe`+`ComputedPropertyProbe` 通过（6 passed，1m53s）；全量 SelfHosting（`COCOA_FAST=1`）294 通过/9 跳过/2 预存失败（`BootstrapperSmokeTests.B0_BuildsAndPrintsTokensAndTree` 与 `BootstrapperInterpreterTests.B0_Run_Matches_CShaEvaluator` 的 native 版，均报 `src\Cocoa.Co\Cli\Main.co` 中 `'Path' is not a variable`，与第八片基线一致，非本片引入）。本轮未改 C# 参考编译器（CodeAnalysis 未重跑，沿用基线 2140 通过/1 预存失败）；未触碰运行时/IDE/`Z:\Cocoa.Demos`。**已知限制更新**：`(A,B)->R` 完整函数类型参数、lambda/闭包回调、多 delegate 形状元数据、闭包捕获字段类型四项关闭；仍登记：类类型（对象）局部被 lambda 捕获时在 lambda 体内推断为 `i32`（预存，需对象捕获类型贯通）、实例方法组（`c.Square` 绑定为字段访问报 `Unresolved field: Calc.Square`，仅静态方法组已通）、void/bool 返回 lambda 返回类型推断默认 `i32`、`fn:` 转换规则（`TypeRules.co`）未补、`[Test]` 框架 `.co` 化、BCL 缺 `Path.GetRelativePath`/`string.Replace`/`string.Split`、Binder 二元整数提升保守、namespace 类内 `static Main` 入口 `no functions`。

**进展（2026-12-24 第九片）**：关闭第八片登记的两个限制，并一并修复此前登记的两个 codegen 缺口。① 静态类型表门控：`IlDriver.co` 将 `SetClassStaticMethodTypes(staticKeys, staticTypeVals, sc)` 从 `if cmx > 0`（实例方法数）移入 `if sc > 0` 块，与 `SetClassStaticMethods` 一起登记；纯静态成员类（`cmx == 0`，如 `Counter.Value`/`Counter.Bump()`）不再丢静态属性/静态方法返回类型，消除 `WriteLine` 选错重载的 `InvalidProgramException`。② 括号/字面量后缀链：自举 `Parser.co` `ParsePrimary` 的整数、`true/false/null` 字面量、集合表达式、`ParseParenthesizedOrLambda()` 四处返回改为 `ParsePostfixChain(...)`，与 C# `ParsePostfixExpressions` 对齐，`(expr).ToString()` 不再报 `expected CloseParenthesisToken, found DotToken "."`，`"abc".Length` 与集合表达式后缀链同步打通。③ 显式数组长度表达式：`Binder.co` `ArrayCreationExpression` 对 `BuildBound(...) as BoundExpression` 为 null 的 legacy `Node`（`MemberCallExpression` 等）回退 `BoundNodeFactory.Build(...)` 包装为 typed 节点，修复 `new i32[src.Get()]` 长度退化为 0。回归：`SelfHostCliProbe` 新增 `(p.Age).ToString()`/`(p.Age + 5).ToString()`/`(src.Get()).ToString()`/`new i32[src.Get()]`/`"abc".Length` 断言，独立 `staticprop`（`cmx == 0`）新增 `(Counter.Value).ToString()`；`SelfHostCliProbe` 通过（1 passed，1m11s）、`SelfHostSelfTestProbe`/`RebuildB1Probe`/`FixpointProbe` 通过（3 passed，23s，B1=B2=**548,352 B**）；`tools\build-selfhost.ps1`：128 个 `.co`/1,597,579 B，bootstrap=out=**616,960 B**（SHA256 `72A66E31C5F03714…`）、`sha256_equal=True`。本轮未改 C# 参考编译器（CodeAnalysis 未重跑，沿用基线 2140 通过/1 预存失败），全量 SelfHosting 未重跑（沿用第八片 294 通过/9 跳过/2 预存失败）。**已知限制更新**：静态成员类型表 `cmx==0` 门控、括号成员访问、字符串字面量 `.Length`、`new i32[c.Get()]` 裸调用长度退化四项关闭；仍登记完整函数类型参数（`(A,B)->R`、lambda/闭包回调）、`[Test]` 框架 `.co` 化、BCL 缺 `Path.GetRelativePath`/`string.Replace`/`string.Split`、Binder 二元整数提升保守、namespace 类内 `static Main` 入口 `no functions`。

**任务**
- 自举 CLI 命令面补齐：`build`（`.coproj`/`.cosln`）、`run`、`new`、`list`、`add/remove reference`、`clean`、`dump`、`inspect`、直接编译；REPL 可后置但需在文档明确范围。
- 自举侧项目系统：读取 `.coproj`/`.cosln`、SDK 自动发现、引用解析、缓存/增量、入口选择。
- `tools\build-sdk.cmd` 改为调用自举编译器/CLI；`tools\build-co.cmd` 或 successor 不再依赖 `dotnet build Cocoa.Cli` 才能产出可信 CLI。
- `.coa` 消费：`CoaFormat` 读取→符号注入桥接、跨库方法体链接；把当前源码注入路径收敛为兼容实现，并补齐所需泛型单态化。
- 用自举 CLI 编译并运行 `Z:\Cocoa.Demos` 或仓库真实样例作为端到端验收。

**验收**
- 在不执行 `dotnet build src\Cocoa.Cs\Tools\Cli\...` 的前提下，构建 SDK 与真实项目并运行成功；
- 自举 CLI 能独立完成 C# CLI 的常用命令，输出与行为差异有清单。

### P2 — 自举测试套件 + 语言缺口（约 3～5 轮）

**任务**
- 完整函数类型参数：`(A,B)->R` 语法、void→Action、多参数、实例方法组、lambda 闭包、函数引用回调形参。
- 完整 `[Test]` 框架与测试注册/发现/覆盖校验；把 `Cocoa.Tests.SelfHosting` 剩余探针/差分逐项迁成 `.co`（保留 C# 原件为 oracle，按用户 2026-11-17 定调不删原件）。
- 语言/发射缺口：try/catch handler 内 return/DFA、`Leave` 限制、局部签名类型推断（历史 4 条 ilverify 债务清零）。
- 全量 `.co` 测试套件在 Evaluator / IL / native 轨（按能力范围）全绿；C# 测试套件降为参考回归而非发布门禁。

**验收**
- `.co` 测试套件可独立构建并运行（exit 0，失败数为 0）；
- 发布门禁不再依赖 C# 测试运行器；差分测试继续保留作 oracle。

### P3 — Native 自足（约 3～6 轮，风险最高）

**任务**
- 将 `NativeEmitter` / `LirToAssembler` / `X64Assembler` / `PeImage` 接入自举 CLI 的 native 输出路径，打通 `.co` 编译器 → native 可执行文件端到端。
- 自举编译器 native 自编译（先 Windows x64；再 x86 / Linux ELF 对齐）。
- 在隔离环境（VM + 内存硬上限 / Windows Job Object）定位并修复 native 编译大输入内存失控；修复前禁止在本机直接喂多文件大语料。
- 清理 native 硬边界：`DateTime.UtcNow` 时钟原语、接口 `is/as` 策略、BuiltinKind 覆盖、跨模块 vtable 等与自举验收相关的项。
- 如要求脱离 .NET 运行时：把 native bootstrap 作为正式发布入口（自举脚本/CI 切换）。

**验收**
- 自举编译器产出可运行 native 程序（x64 先绿；x86/ELF 有明确结果）；
- 自举 native bootstrap 可编译自身并保持行为/产出稳定；
- native 大输入编译在受限环境中不再失控，有回归护栏。

### P4 — 档 B：仓库零 C#（10+ 轮或独立项目）

- `Cocoa.IDE`：97 个 `.cs` + 10 个 `.axaml` 的 Avalonia 宿主重写到 Cocoa UI/Skia，或正式停止使用；R9.x IDE 功能是否迁移需单独立项评估。
- `Cocoa.Engine` / `Cocoa.Build` / 其余 C# 工具迁移或删除；C# 测试原件在 `.co` 等价覆盖稳定后删除。
- 最后删除 `src\Cocoa.Cs` 并更新所有构建脚本/文档/CI。

---

## 5. 验证门禁（P0～P2 期间建议）

```powershell
# P0 首要门禁：自举构建与 fixpoint（不依赖 Cs / dotnet build）
powershell -NoProfile -ExecutionPolicy Bypass -File tools\build-selfhost.ps1
# 期望：BOOTSTRAP FIXPOINT ... sha256_equal=True；退出 0

# 自举测试 / 探针（需先有可信 B1；命令按现有 csproj 路径）
dotnet test src\Cocoa.Cs\Tests\Cocoa.Tests.SelfHosting\Cocoa.Tests.SelfHosting.csproj --filter "FullyQualifiedName~SelfHostSelfTestProbe"
dotnet test src\Cocoa.Cs\Tests\Cocoa.Tests.SelfHosting\Cocoa.Tests.SelfHosting.csproj --filter "FullyQualifiedName~SelfHostCliProbe"
dotnet test src\Cocoa.Cs\Tests\Cocoa.Tests.SelfHosting\Cocoa.Tests.SelfHosting.csproj --filter "FullyQualifiedName~DifferentialTests"

# SDK 重建门禁（P1 前仍走 C# CLI；P1 后必须改由自举 CLI）
tools\build-sdk.cmd
```

纪律提醒：

- 一次只跑一个重任务，不并行叠加；子进程探针先 `ReadToEndAsync` 再 `WaitForExit` 并带硬超时/杀进程树（见 `AGENT.md` §执行纪律）。
- native 编译器大输入内存失控只能在隔离环境验证，本机只允许 `build-co.cmd` 的小样例（<1KB 单文件）冒烟。
- 每个阶段完成后同步更新本计划、`自举实施计划.md`、`工具链路线与已知限制.md`、`未完成盘点.md` 与相关 README，不保留与实测冲突的旧“全绿”描述。

---

## 6. 与其他路线的关系

- **阶段 8 自举验证**（`自举实施计划.md`）：B1≡B2 fixpoint 历史已达成，但阶段 8 验收中的“native 自足 / B2 编译真实项目”尚未完成；本计划是阶段 8 收官的当前执行计划。
- **编译器功能迁移**（`编译器功能迁移实施计划.md`）：按特性逐个迁移（接口/异常/属性/facade/泛型等）是 P1～P3 的功能底座；其“当前焦点”快照停留在 2026-11-17，后续以本计划与 `AGENT.md` 增量为准。
- **R9.x 产品/IDE 轮次**：R9.23～R9.32 集中于 Avalonia IDE 与语言后置件（`params`/`out var` 等 C# 轨为主）；若目标是 C# 独立，应优先 P0～P3，IDE 功能开发属档 B 前置/并行线，不与 P0 抢发布门禁。

---

## 7. 变更记录

- 2026-12-17：重读全仓源码/脚本/文档并实测 HEAD 自举门禁后建立本计划；记录 bootstrap 429568 B（2026-11-25）过期、`build-selfhost` 产出 507904 B 不一致与 B1 `InvalidProgramException@IlMetadataBuilder.EmitTables`；纠正“bootstrap=501760”“bootstrap 排除 5 文件”等历史文档偏差；定义档 A / 档 B 与 P0～P4 路线。
- 2026-12-17 P0 完成：修复 `.co` Binder `ReadAllText`/`ReadAllBytes` 返回类型推断 + 重建 B1/CLI/bootstrap（505,344 B）；`build-selfhost`、`FixpointProbe`、`SelfHostCliProbe`、`SelfHostSelfTestProbe`、`SdkInjectionProbe` 全绿；B1 与 CLI ilverify 0 errors。
- 2026-12-17 COCOA 品牌轮：Logo 嵌入产物/模板/CLI/IDE 后刷新 B1 = 505,856 B、bootstrap = 508,416 B（ilverify 0），`build-selfhost`/`FixpointProbe`/`SelfHostCliProbe`/`SelfHostSelfTestProbe`/`SdkInjectionProbe` 全绿。
- 2026-12-17 P1 首片：自举 BCL File/Directory/Path + 自举 CLI `--help/new/list/clean`；刷新 B1 = 509,440 B、bootstrap = 532,992 B（ilverify 0），`build-selfhost`（122 文件/1,408,233 B，sha256_equal=True）与全套自举门禁通过；`SelfHostCliProbe` 扩展命令与 BCL 回归。
- 2026-12-17 P1 第二片：自举 CLI `build`（`.coproj`/`.cosln`/递归 glob/Content/引用校验/SDK 集合按需加载/库工程重试）+ BCL `GetDirectories/File.Copy/ReadAllBytes/GetEnvironmentVariable` + `.ToString()` Convert token 修复；刷新 B1 = 510,464 B、bootstrap = 556,032 B（ilverify 0），`build-selfhost`（122 文件/1,447,546 B，sha256_equal=True）与自举门禁全绿；`SelfHostCliProbe` 扩展构建与 BCL 回归。
- 2026-12-23 P1 第三/四片后刷新：自举 CLI 完成 `.coa` 语义加载、`OutputType=Cocoa` 发射、`build-sdk` 切自举 CLI，以及 `add/remove reference` + `inspect`；通过重命名替换解除僵尸 dotnet 占锁并写入 fixpoint bootstrap = **597,504 B**（`build-selfhost` 128 个 `.co`/1,545,617 B，sha256_equal=True）、B1 = B2 = **540,160 B**（`RebuildB1Probe`/`FixpointProbe`）；`SelfHostCliProbe`、`SelfHostSelfTestProbe` 复跑 2/2 通过；全量 Coa/probe 批（第四片后）294 passed / 9 skipped / 2 预存失败（B0/B1 `BootstrapperInterpreterTests`）。
- 2026-12-23 P1 第五片：修复自举 `.coa` checksum（`IlEmitter` `string(x)` 装箱类型推导 + `Sha256` 显式 i64 位长），`SelfHostCliProbe` 新增字符/布尔转串与 checksum 精确回归；刷新 fixpoint bootstrap = **598,016 B**（`build-selfhost` 128 个 `.co`/1,547,130 B，sha256_equal=True）、B1 = B2 = **540,160 B**；`SelfHostCliProbe`、`SelfHostSelfTestProbe`、`RebuildB1Probe`、`FixpointProbe` 通过。
- 2026-12-23 P1 第六片：落地时间戳增量缓存（`--no-incremental`、Cocoa-only facade `File.GetLastWriteTimeUtcTicks`）与剩余 CLI `run`/`dump` 面（`run` 项目模式 build-then-launch + 脚本解释器、`dump` `.coa` 尽力而为可读大纲）；配套修复 `ProcessSyscall.LaunchProcess` 发射栈序、`System.Diagnostics.Process` 独立 AssemblyRef、LaunchProcess 不 `Dispose`、自举脚本解释器字符串字面量、`CoaReader.Tokenize` token 数组按需扩容（`dump`/`inspect` 处理大 `.coa` 不再越界）；刷新 fixpoint bootstrap = **613,376 B**（`build-selfhost` 128 个 `.co`/1,582,682 B，sha256_equal=True）、B1 = B2 = **540,160 B**；`SelfHostCliProbe`、`SelfHostSelfTestProbe`、`RebuildB1Probe`、`FixpointProbe` 通过。
