# Cocoa 编译器

Cocoa 是对齐 C# 语义的 C 系方言编译器，具备 **Native 代码生成**（x86 / x64，零依赖、纯自研 PE/ELF 输出）与 **IL 代码生成**（ECMA-335）两条后端路径。当前处于双轨过渡期：C# 参考实现（`src\Cocoa.Cs`）仍承载开发期测试与 Avalonia IDE；Cocoa 语言自举实现（`src\Cocoa.Co`）是脱离 C# 的发布目标。

> **当前目标（2026-12-23 更新）**：阶段 8 收尾 + **C# 独立**（档 A：编译器/CLI/SDK/测试/native 脱离 `Cocoa.Cs`；档 B：仓库零 C# 远期）。✅ **最新基线（P1 第五片后）**：committed bootstrap = **598,016 B**（P1 第四片后为 597,504 B，P1 第二片后为 556,032 B，P1 首片后为 532,992 B，COCOA 品牌轮后为 508,416 B，P0 提交时为 505,344 B；`build-selfhost` 128 个 `.co`/1,547,130 B，bootstrap=out，SHA256 相等），B1=B2=**540,160 B**（P1 第二片后为 510,464 B，P1 首片后为 509,440 B，COCOA 品牌轮后为 505,856 B，P0 提交时为 502,784 B；`RebuildB1Probe`/`FixpointProbe`）；P1 已落地自举 BCL File/Directory/Path 等、CLI `--help/new/list/clean/build/add reference/remove reference/inspect`、`.coa` 语义加载/`OutputType=Cocoa` 发射与 `build-sdk` 切自举 CLI、自举 `.coa` checksum 修复（`string(x)` 装箱 + `Sha256` 位长）；下一步继续 P1 增量缓存与端到端验收。完整现状/验收/路线见 [`docs-dev/plan/CSharp独立实施计划.md`](docs-dev/plan/CSharp独立实施计划.md)。
> 历史进度：阶段 7（用 Cocoa 重写编译器）已收官——增量一~五全部完成——Lexer/Parser/Binder/Lowering 逐单元差分对齐，自举 Emit 全链（Interpreter + IL 自研 ManagedPEWriter + Native LIR）落地（见 [`docs-dev/plan/自举实施计划.md`](docs-dev/plan/自举实施计划.md)）；B1 自举闭环/B1→B2/B2 == B1 fixpoint 曾达成（2026-09-30，2026-11-17 复验）。**并行跨平台线：Linux native 后端（T0-T3 + N3/N4，2026-10-16）**——TargetTriple/ABI 去平台化、最小可执行 ELF、裸 syscall 运行时、`cocoa build --os linux` + ELF 内嵌元数据节、glibc `.so` 动态链接（DT_NEEDED + GLOB_DAT）、extern UTF-8 字符串 + f64 xmm ABI（见 [`docs-dev/plan/N4-linux-extern互操作面.md`](docs-dev/plan/N4-linux-extern互操作面.md)）。近期流水见 [CHANGELOG.md](CHANGELOG.md)。

## 路线图（摘要）

| 阶段 | 内容 | 状态 |
|------|------|------|
| 0 | 修复 x86 Native 崩溃（黑盒对照 TinyCC/gcc） | ✅ |
| 1-3 | IR 层：三地址码 + 虚拟寄存器，双后端共用 | ✅ |
| 4 | 运行时 IR 化（x86/x64 合并） | ✅ |
| 5 | IL 路径自研（移除 Mono.Cecil），零第三方依赖 | ✅ |
| 6 | 语言扩展 + 互操作（native DLL/.NET DLL/.coa）+ 输出格式（exe/dll/coa）+ 项目系统 | ✅ |
| 7 | 编译器用 Cocoa 语言重写（自举） | ✅ |
| 8 | 自举验证（B1 ≡ B2）+ 脱离 C# 工具链 | 🔄 2026-12-23 P1 第五片后：bootstrap=out=598,016 B、B1=B2=540,160 B（自举 CLI 支持 `--help/new/list/clean/build/add reference/remove reference/inspect`、`.coa` 语义加载/`OutputType=Cocoa` 与 SDK 集合按需加载、自举 `.coa` checksum 修复为正确 hex）；当前主线 P1～P3 见 [CSharp独立实施计划](docs-dev/plan/CSharp独立实施计划.md) |
| 9 | （可选）Native 路径的 .NET CLR Hosting 互操作 | 🧭 |

**当前阶段拆分（2026-12-17）**：档 A（近期硬目标）= P0 自举门禁修复 → P1 自举 CLI/SDK/`.coa` → P2 自举测试/语言缺口 → P3 Native 自足；档 B（远期）= 仓库零 C#（IDE/Engine/全部 C# 测试迁移或删除）。详见 [`docs-dev/plan/CSharp独立实施计划.md`](docs-dev/plan/CSharp独立实施计划.md)。

## 快速开始

> 当前自举/去 C# 门禁与路线见上文 `CSharp独立实施计划`（2026-12-17 P0 已完成，自举门禁绿；下一步 P1）；下方为当前 C# 轨开发流程。

```bash
# 构建（编译器 + 标准库：cod 产物收集至 src\Cocoa.Cs\libs\，构建时自动分发到各 bin）
dotnet build src\Cocoa.Cs\Cocoa.CodeAnalysis
tools\build-sdk.cmd

# 创建新项目（模板 + 名称，仿 dotnet new）：console / library / cocoa / solution
cocoa new console MyApp

# 编译单文件（默认 exe）
cocoa hello.co

# 交互式 REPL
cocoa -i

# 构建仓库自带样例（21 项目聚合解决方案；分组结构与逐示例说明见 samples/README.md）
cocoa build -p samples/samples.cosln
./samples/Tutorial/Basics/HelloWorld/out/HelloWorld.exe

# 库互操作三形态（.NET dll 库 / .coa 程序集 / native DLL import），命令见 samples/README.md
cocoa build -p samples/Libraries/CoaLibrary/app/App.coproj -b native
./samples/Libraries/CoaLibrary/app/out/App.exe

# 指定输出格式与 .NET 目标框架
cocoa build -p foo.coproj -f library
cocoa build -p foo.coproj --dotnet-runtime net9.0
# netcore 产物 = 托管 x.dll + 原生 apphost x.exe（SDK 标准布局）：x.exe 直接/双击运行，dotnet x.dll 亦可

# netfx（-b managed-fx）：产出 .NET Framework 4.x 镜像，直接运行（无需 dotnet 前缀）
cocoa build -p foo.coproj -b managed-fx
./foo.exe
```

## 文档

- 正式参考（语言/命令/API/架构）：[`docs/README.md`](docs/README.md) 入口总表 —— 语法手册、语法对照、编译手册、互操作、项目格式、标准库 API、ARCHITECTURE
- 开发文档（路线图/规划/归档）：[`docs-dev/README.md`](docs-dev/README.md) 分类索引 —— [开发计划](docs-dev/开发计划.md)、[C# 独立实施计划](docs-dev/plan/CSharp独立实施计划.md)、[自举实施计划](docs-dev/plan/自举实施计划.md)、[语义债务清单](docs-dev/plan/语义债务清单.md)、[ADR 决策索引](docs-dev/README.md#4-adr--架构决策记录索引)
- 新手：[快速上手](docs/快速上手.md) → [示例集](samples/README.md)
- 变更流水：[CHANGELOG.md](CHANGELOG.md)

## 参考实现

- [minsk](https://github.com/terrajobst/minsk) — Immo Landwerth 的教学编译器
- [YouTube 系列](https://www.youtube.com/playlist?list=PLRAdsfhKI4OWNOSfS7EUu5GRAVmze1t2y)
- TinyCC / MinGW-w64 — 阶段 0 黑盒对照参照（`objdump` 反汇编对比）
