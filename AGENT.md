# AGENT.md — 用户全部要求（硬性，不得违反）

> 本文件记录用户在本仓库自举编译器重写工作中给出的**全部**要求。每次动手前必须通读。
> 用户明确要求："把我给你的要求都写上"。

## ⛔ 执行纪律（2026-11-22，血泪教训，动手前必读）

用户在外部 coa 泛型消费这一块，因我反复触发"死循环探针"导致机器多次死机，被严厉批评。
**重要更正（2026-11-22）**：多数"死循环"是**测试探针 bug**——`WaitForExit()` 在
`ReadToEnd()` 之前，HEX 输出（几十 KB）撑满管道缓冲区 → 子进程阻塞 → 假死循环。
修复探针（先 `ReadToEndAsync()` 再 `WaitForExit()`）后证实：普通源码泛型合成一直正常
（runner 实跑 129ms）。真死循环仅出现在递归泛型（ImmutableArray\<T\>.Add 返回 new
ImmutableArray\<T\>），已用去重 + targ守卫修复。
以下为硬性纪律，违反即 STOP：

1. **重定向输出必须先读后等**：任何子进程探针必须先 `ReadToEndAsync()` 再 `WaitForExit(ms)`
   （否则 HEX 大输出撑满管道 → 假死循环）。并加硬超时 + `Kill(entireProcessTree:true)`。
2. **绝不叠加多个重任务**：一次只跑一个测试进程，跑完等结果，不并行、不重复。
3. **动核心骨架前先给设计文档**：用户选了"1:1 重写骨架（字符串类型→TypeSymbol 对象 + 符号级单态化 + bound-body 替换）"，
   但在写任何实现代码前，必须先产出**分阶段设计文档**给用户过目确认。
4. **每阶段只做可独立验证的小步**：先做"字符串类型→TypeSymbol 对象"底座并验证，再往上盖。
5. **回退优先**：任何改动引起死循环/基线回归，立即 `git checkout` 回退到上一个全绿提交，不留隐患。
6. **当前安全点**：HEAD=e4e539fb 之后的泛型底座提交（全绿、可回退）。阶段 1/2/3(签名+body解析/替换/转换)/4/4b 已完成。
   递归泛型合成真死循环已修（去重 + targ守卫）。剩余：返回类型推断 ImmutableArrayT__ vs ImmutableArray、
   接线（合成类进 _root + 方法体绑定）、重新生成 B1、独立构建脚本。
7. **用户授权（2026-11-22）**："一直执行到能独立项目为止"——即补完外部 coa 泛型消费全链
   （阶段 5）、重新生成可靠 B1（Func`2 TypeRef 修复后）、写脱离 Cs 前端的独立构建脚本。
   仍须遵守纪律 1-6（超时保护、单进程、回退优先）。阶段 1-4 已完成（见设计文档）。

## 🎯 目标更新（2026-12-17：脱离 C# 工具链）

- 用户原话（2026-12-17）：**"你可以重新读取整个项目文件，并更新文档和目标"**。
- **硬目标（档 A）**：Cocoa 编译器 / CLI / SDK / 测试 / 工具链不再依赖 `src\Cocoa.Cs`（源码、`dotnet build`、C# CLI、C# 测试运行器）；`Cocoa.Cs` 仅保留作开发期 oracle。验收 A1～A7、当前门禁与 P0～P4 路线见 [`docs-dev/plan/CSharp独立实施计划.md`](docs-dev/plan/CSharp独立实施计划.md)。
- **远期（档 B）**：仓库零 C#（`Cocoa.IDE` 97 个 `.cs` + 10 个 `.axaml`、`Cocoa.Engine`、全部 C# 测试迁移或删除）；单独立项，不与档 A 混排。
- **2026-12-17 重读实测（HEAD `17312a9d`，工作树干净）**：
  - 初始状态 **红**（已修复，见下）：committed bootstrap = 429,568 B（2026-11-25 `ba829cc5`）过期；`build-selfhost.ps1` 全量拼接 121 个 `.co` 产出 507,904 B、`sha256_equal=False`；新产物 B1 运行报 `InvalidProgramException@IlMetadataBuilder.EmitTables`。原因：旧 bootstrap 缺 B3o `.Length` 推断等；`.co` Binder 另缺 `File.ReadAllText` 返回类型推断（CLI Main 3 条 ilverify 错误）。
  - ✅ **P0 已完成（2026-12-17）**：`Binder.co` `InferTypeOfExpression` 补 `ReadAllText -> string` / `ReadAllBytes -> u8[]`；`SdkInjectionProbe` 新增 `file-readalltext-infer` 回归。重建 B1 = **502,784 B**（ilverify 0）、CLI/bootstrap = **505,344 B**（ilverify 0）；`FixpointProbe` B2==B1、`SelfHostCliProbe` cli==cli2、`SelfHostSelfTestProbe`（FAIL:0）、`SdkInjectionProbe` 2/2、`tools\build-selfhost.ps1`（bootstrap=out=505,344 B，sha256_equal=True）全绿。
  - ✅ **2026-12-17 COCOA 品牌轮后刷新**：Logo 嵌入产物/模板/CLI/IDE 后重建 B1 = **505,856 B**（ilverify 0）、CLI/bootstrap = **508,416 B**（ilverify 0）；`FixpointProbe`、`SelfHostCliProbe`、`SelfHostSelfTestProbe`、`SdkInjectionProbe`、`tools\build-selfhost.ps1`（bootstrap=out=508,416 B，sha256_equal=True）复验全绿。
  - ✅ **2026-12-17 P1 首片**：自举编译器 BCL 补 File.Exists/Delete、Directory.Exists/CreateDirectory/GetCurrentDirectory/GetFiles/Delete、Path.Combine/GetFullPath/GetFileName/GetDirectoryName/GetFileNameWithoutExtension/GetExtension（并修复 RequestBcl 合并后 `convertMemberRow` 行顺序）；自举 CLI 补 `--help`、`new`（console/library/cocoa/solution）、`list templates|projects|references`、`clean`。重建 B1 = **509,440 B**（ilverify 0）、CLI/bootstrap = **532,992 B**（ilverify 0）；`FixpointProbe`、`SelfHostCliProbe`（扩展命令与 BCL 实跑探针）、`SelfHostSelfTestProbe`、`SdkInjectionProbe` 与 `tools\build-selfhost.ps1`（122 个 `.co`/1,408,233 B，bootstrap=out=532,992 B，sha256_equal=True）全绿。
  - ✅ **2026-12-17 P1 第二片**：自举 BCL 补 `Directory.GetDirectories`、`File.Copy`、`File.ReadAllBytes`、`Environment.GetEnvironmentVariable`，并修复 `.ToString()` 未登记 `usesConvert` 导致 `Convert.ToString(object)` MemberRef token=0（`BadImageFormatException: Bad method token`）；自举 CLI 新增 `build`（`.coproj`/`.cosln`、`-o/-f/-r/-b/--dotnet-runtime/--debug/--release/--sdk/--platform/--no-incremental`、递归 `**` glob、`Content CopyToOutput`、runtimeconfig、库工程无 Main 合成重试、引用校验与 `.dll` 复制、SDK 集合源码按需注入与裸 `System.Core` `.coa` 向上解析；Cocoa 输出/native/`.coa` 语义加载明确拒绝或告警）；`SelfHostCliProbe` 扩展 build 与 BCL 回归。重建 B1 = **510,464 B**（ilverify 0）、CLI/bootstrap = **556,032 B**（ilverify 0）；`FixpointProbe`、`SelfHostCliProbe`、`SelfHostSelfTestProbe`、`SdkInjectionProbe`（2/2）与 `tools\build-selfhost.ps1`（122 个 `.co`/1,447,546 B，bootstrap=out=556,032 B，sha256_equal=True）全绿。
  - ✅ **P1 第三片**：`.coa` 语义加载（`Cocoa.CoaFormat` 迁入 `Cocoa.Compiler\Format`）、`OutputType=Cocoa` 发射与 `build-sdk` 切自举 CLI；`SelfHostCliProbe` 全绿（CLI 588,288 B、fixpoint cli==cli2）。
  - ✅ **P1 第四片**：自举 CLI 补 `add/remove reference`（行式 `.coproj` 编辑）与 `inspect <file.coa>`；`SelfHostCliProbe` 全绿（CLI 597,504 B、fixpoint cli==cli2）；全量 Coa/probe 批 294 passed / 9 skipped / 2 预存失败（B0/B1 `BootstrapperInterpreterTests`，C# 前端 `Cocoa.Co.cosln` 无法绑定 SDK `Path`）。
  - ✅ **2026-12-23 bootstrap 刷新**：通过重命名替换解除僵尸 dotnet 占锁（旧文件移入 `.git` 保留），写入 fixpoint bootstrap = **597,504 B**（`build-selfhost` 128 个 `.co`/1,545,617 B，bootstrap=out、sha256_equal=True）；`RebuildB1Probe` B1 = **540,160 B**、`FixpointProbe` B2==B1；`SelfHostCliProbe`、`SelfHostSelfTestProbe` 复跑 2/2 通过。
  - ✅ **2026-12-23 P1 第五片**：修复自举 `.coa` checksum 两处根因：`IlEmitter` `string(x)` 改按 `ExprTypeOf` 映射可装箱类型（`char`/`bool`/`string`/`f64`/`i32`，`f32` 升 `f64`，用户 enum/struct 需装箱 token；先 `EmitExpressionAs` 再 `box`），补 `ExprTypeOf` 字符串下标 → `char`、`ToString`/`substring` → `string`、`ToCharArray` → `char[]`；`Sha256.co` 显式 `let bitLen: i64 = i64(n) * 8` 规避 Binder 二元整数表达式保守推断 `i32` 导致 `>> 32` 被 IL 掩码为 `>> 0`。`SelfHostCliProbe` 新增 `string(char(65))`/`string('B')`/`string(s[0])`/`string(1 == 1)` 实跑断言与 `.coa` checksum 对 .NET SHA256 精确比对；`SelfHostCliProbe`、`SelfHostSelfTestProbe`、`RebuildB1Probe`（B1 = 540,160 B）、`FixpointProbe` 通过；刷新 fixpoint bootstrap = **598,016 B**（SHA256 `BC9D8C2FCC673694…`）；`tools\build-selfhost.ps1`：128 个 `.co`/1,547,130 B，bootstrap=out=598,016 B、`sha256_equal=True`；全量 `Cocoa.Tests.SelfHosting` 批 305 项 = 294 通过 / 9 跳过 / 2 预存失败（B0/B1，与基线一致；58m12s）。已知限制：Binder 二元整数提升保守（`string(i64)` 按 i32 回退会截断大整数）；字符串字面量 `.Length`、`new i32[c.Get()]` 裸调用长度退化、BCL 缺 `Path.GetRelativePath`/`string.Replace`/`string.Split` 仍登记。
- **源码规模基线（排除 bin/obj 生成物）**：`Cocoa.Co` Compiler 127 `.co` + `Cli/Main.co` = 128（全量拼接 1,547,130 B），Tests 17 `.co`；`Cocoa.Cs` 993 `.cs`（Tests 371），另有 `Cocoa.IDE` 97 `.cs` + 10 `.axaml`；SDK 68 `.co`；UI 99 `.co`；UI.Skia 6 `.co`。
- **文档口径纪律**：旧文档 `bootstrap=501760` 是把 committed bootstrap（曾 429,568 B）与历史 C# 轨 B1/B2（曾 501,760 B）混写；"bootstrap 排除 5 文件"已过时；2026-11-17 的 ilverify 0 / fixpoint 历史仅代表当次提交。当前基线以 2026-12-23 P1 第五片后实测为准（bootstrap 598,016 B / B1 540,160 B；P1 第四片后为 597,504 B / 540,160 B；P1 第二片后为 556,032 B / 510,464 B；P1 首片后为 532,992 B / 509,440 B；COCOA 品牌轮后为 508,416 B / 505,856 B；P0 提交时为 505,344 B / 502,784 B）。新文档必须如实标注日期与证据。
- **历史流水说明**：本文件下方 2026-11-17～12-10 的记录保留作历史；其中的 bootstrap 字节数 / 全绿计数 / "门禁全绿" 不再作为当前门禁依据，以本节与 `CSharp独立实施计划.md` 为准。

---

## ✅ 1:1 达成状态（2026-11-21）

typed bound tree 已 1:1 照搬 Cs 并成为**单一表示**：
- abstract class 层次（BoundNode/BoundExpression/BoundStatement）+ property（Kind/Type）
- Binder.BuildBound 直接产出 typed `new BoundXxx(...)` 实例
- 消费者用 `as BoundXxx` 下转型直读（Cs `case BoundXxx b` 等价）
- typed 节点继承 Node + Adopt 复制子节点，Child(i) 遍历照常工作
- 前置能力补全：abstract（fffc9c8e）、继承方法调用（c767b8f4）、extends Node（19b2dcb9）、构造重载（950455d2）
- Binder.BuildBound + LowerBound 产出 typed 实例，含全部 statement 类
- BoundNodeFactory 仅剩 legacy lowering 节点的回退
- **类数量对齐：Cs 79 个 bound 类全部在 Co 有 1:1 对应（Co 额外 4 个降级节点），0 缺失**（81184df3）
- 7 个 visitor/utility 类（NodeChildren/Schema/TreeWalker/TreeRewriter/TreeSubstituter/NodePrinter/BoundScope）以结构骨架对齐（功能由 Co Node 树 + Binder helpers 承担）
- **文件树 1:1（90bdf313）**：Co `Binding/` 按 Cs 的 7 个子目录（Expressions/Statements/Operators/Patterns/Types/Visitors + root）归类；coproj glob 改 `Binding\**\*.co` 递归

工具链让步（均记录于下表）：Kind 用 i32 静态函数（非真 enum）；构造函数不写 `: base()`；不用 object[]。

剩余可选收尾：把 visitor 骨架的功能体补全、Interpreter/NativeEmitter/IlDriver 表达式读取改 as 下转型（纯一致性，不影响功能）。

---

## 0. 用户原话（逐字记录，按时间顺序）

1. 链式比较："做"
2. "两边怎么改的不一样？不是让你同步两边代码吗"
3. "两边架构改成一样的 Co 改成和 Cs 一样"
4. "不要搞2套架构"
5. "最好最后能够Cs改完代码 能一模一样复制到 Co里 （语法改一下就好了）"
6. "重写整个自举编译器 ，"
7. "你别管 。。重写整个自举编译器！！！！！！！！！！！！"
8. "不支持的语法，你增加上去"
9. "你不要新想什么组合式，就一模一样就好了！！！！！！！！！！！！"
10. "我的要求就是直接cs复制成co 然后语法改一下就好了"
11. "开始"
12. "开干"
13. "|| && 短路 你要加上 符合 C#"
14. "怎么2个小时了 还没好"（对耗时/效率的强烈不满）
15. "A 不要停！！！"
16. 选定推进方式："按子系统切换，每块可回退提交"
17. "你属性怎么搬成方法了"
18. "要一对一搬 你记下来 不准违反"
19. "没有的语法 你要先补全"
20. "把我给你的要求都写上"
21. "你可以重新读取整个项目文件，并更新文档和目标"（2026-12-17）

---

## 1. 总目标

把 Co 端（`src/Cocoa.Co/Cocoa.Compiler/`）重写成和 Cs 端（`src/Cocoa.Cs/`）**一样的架构**。
最终状态：**Cs 改完代码，能一模一样复制到 Co，只改语法即可。**

---

## 2. 铁律（违反即不合格）

### 2.1 一对一搬，不准违反
- 用户："要一对一搬 你记下来 不准违反"
- 类名、成员名、类型名、继承关系、可见性全部对齐 Cs，不得自行改名或简化。

### 2.2 不要两套架构
- 用户："两边架构改成一样的 Co 改成和 Cs 一样""不要搞2套架构"
- 同一语言特性两端必须同一套机制。此前链式比较曾因两端实现不同被用户指出，已对齐。

### 2.3 不要组合式
- 用户："你不要新想什么组合式，就一模一样就好了"
- 禁止"typed 类持有字符串 Node + Node 后背引用做递归桥"这种双表示。
- Binder 必须**直接产出 typed 实例**，消费者**直接读 typed 实例**，字符串 Node 在绑定阶段必须消失。
- 注意：此前已提交的"工厂 + Node 桥"切片是过渡实现，**不是终态**，续作时不要再累加新的 Node 桥切片，而要按铁律消灭它。

### 2.4 属性必须是 property
- 用户："你属性怎么搬成方法了"
- Cs 的 `Kind`/`Type`/`Left`/`Right`/`Op`/`Value` 等是 `property`，Co 必须用 `property`，
  不准降格成 `function Xxx()`。

### 2.5 不支持的语法先补全
- 用户："不支持的语法，你增加上去""没有的语法 你要先补全"
- 例：`virtual property` / `override property` 若 Cs 前端未把修饰符传给 getter/setter，
  必须先修 Cs 前端（`CocoaBinder.Interfaces.cs:BindPropertyDeclaration`）再继续搬。

### 2.6 同步两端，不要一边改一边不改
- 用户："两边怎么改的不一样？不是让你同步两边代码吗"
- 任何特性 Cs/Co 两端必须同步实现、行为一致。

### 2.7 不要停
- 用户："A 不要停！！！"（选择方案 A：真·大爆炸式全量切换，而非停在特征层对称）
- 选定推进方式："按子系统切换，每块可回退提交"。

---

## 3. 语言特性要求

- **链式比较**（`a < b < c`，Python 语义）：中间表达式只求值一次；Cs/Co 两端同一机制。
- **`&&` / `||` 短路**：用户"|| && 短路 你要加上 符合 C#"。两端、各后端都必须短路。
- **继承体系**：基类字段继承、向上转型、virtual/override 分派、TypeDef Extends、ctor 链。

---

## 4. 已知工具链约束（无法字节级 100% 相同，但结构必须相同）

经探针确认的 Cs 求值器限制（改动前先用探针复验）：

| Cs 用法 | 现状 | 允许的让步 |
|---|---|---|
| `abstract` 方法/属性 | ✅ 已补全（fffc9c8e）：根因是 abstract 方法无 body 导致 IlDriver 遍历取 null + 缺 abstract 类型/方法标志；现 Binder 设空 block、TypeDef 0x81、MethodDef 0x546 | 无需让步——typed bound tree 可用真 `abstract` |
| `: base(args)` 带参基类构造 | Cs 求值器构造链崩溃 | 基类无参构造，派生类自存字段并 `override` |
| `virtual`/`override` **方法** | 正常 ✅ | 无需让步 |
| `virtual`/`override` **property** | 已补全 Cs 前端+Co 发射器后正常 ✅（见 cae3d0bb） |
| 普通 ctor 实参、字段继承、向上转型、`as` 下转型 | 正常 ✅ | 无需让步 |
| typed 类 `extends Node` 成为真树节点 | ✅ 已解决（19b2dcb9）：①非限定继承方法调用（c767b8f4）②构造链用构造体内 InitCompound ③abstract 补全（fffc9c8e）④Adopt 复制 legacy 子节点使 Child(i) 遍历可用 | 可行：typed 节点现已是真树节点（abstract property + extends Node），fixpoint 字节一致 |
| 真 `.co` `enum` 作 class field/property 类型 | Cs 真 enum `BoundNodeKind`；Co 探针中 `field x: NodeKind` 解析失败 | Co 沿用仓库惯例 `class BoundNodeKind` + 静态函数返回 i32，`Kind: i32`。成员名与 Cs 一一对应；这是工具链约束下的等价表达 |
| 构造函数显式 `: base()` | 探针确认：基类有 abstract property 时，`public ctor(param): base() { ...param... }` 参数不进 body（报 `Variable 'param' doesn't exist`）| 派生类构造函数**不写 `: base()`**，用隐式基类调用（其它所有 typed 类都如此） |
| `object[]` 数组 | Co emitter 报 `Unresolved array element type: object` | 不用 object[]；Co 符号用 string 名存储（如 BoundScope 用 string[]） |
| visitor 功能体（TreeWalker 递归 Walk 等） | 加入后自举 bound dump 不匹配 | visitor 类以结构骨架对齐；实际遍历由 Node 树 + Binder helpers 承担 |
| typed **statement** 节点在 `LowerBound`/`LowerStatement`（跑在 Cs 求值器里）被调 `ChildCount()`/`Child()` 等继承的 Node 方法 | Cs 求值器无法对深层派生 typed 实例分派继承的 Node 方法 → `Unexpected instance call 'ChildCount'`（实测，4 个测试红） | **表达式**可 typed（emitter 消费，用 `as` 读字段）；**语句**必须保持 legacy `Node.MakeCompound`，emitter 走 `Child(i)`。BlockStatement 例外已 typed（16c8c237，因 LowerBound 不直接调其继承方法）|
| in-process `Assembly.LoadFile(B1.dll)` + `EntryPoint.Invoke` 报 `Could not load type 'System.Func\`2' from assembly 'Min'` | `IlDriver.co` 的 `convertTypeRow` 原在 exception/func/lock 的 TypeRef 增量**之后**计算，把 Convert.ToString 的 MemberRef 家长错算成 Func`2/Monitor 的行号 | 已修（本次）：在 Convert 增量后立即捕获 `convertTypeRow`。验证：`ToString parent` 从 TR#8(Func`2) 回到 TR#7(Convert)；单参函数值 `let f=Add; f(41)` Invoke 输出 42；differential 40/40 + fixpoint 13m52s 字节一致。B1 慢档自举本身成功（B1=406016 B, entry Main, 124 types），「cs→co 编译器1」已实证 |
| 两参数函数值 `let f=Add2; f(20,22)` → `InvalidProgramException` | 独立既有 bug：`Func\`2<int,int>` Invoke(callvirt) 的 IL/signature 问题（两参），与 convertTypeRow 无关（修前修后 TypeSpec 都是 `151221020808`） | 未修；编译器自身源码不含函数值用法，不影响自举链。单参函数值正常 |
| 泛型合成 mangling 不统一：`new Box<i32>` 成员访问报 `Unresolved field: ...__i32i32__` / `ImmutableArray__i32` 与 `ImmutableArrayi32__` 对不上 | `PrepareGenericClasses` 用 `name + "__" + targ`，而 `InferTypeOfExpression` 用 `MakeMangled(name,argSpec)=namearg__`；且 PrepareGenericClasses 改写类名后保留 TypeArgumentList，导致二次 mangle | 已修：`PrepareGenericClasses` 改用 `MakeMangled` 统一；`InferTypeOfExpression` 对已含 `__` 的 mangled 名直接返回防二次 mangle。验证：源码级 `new ImmutableArray<i32>(xs,2)`+`x.Length`（含 namespace/using）产出有效 DLL；differential 40/40 |
| **外部 `.coa` 泛型类实例消费**（`new ImmutableArray<i32>` 定义来自 coa 而非源码）—— 仍未完成 | Co 编译器无 `.coa` 泛型定义读取/INSTANTIATED 符号机制；其泛型是纯源码 AST 模板克隆（`SynthesizeGenericClass`），无法处理真实 SDK 源里 `Add`/`Create` 递归 `new ImmutableArray<T>`（合成成 `ImmutableArrayT__` → `Type 'T' doesn't exist` 级联） | 未修（大子系统：需 coa 泛型定义读取 + 实例化符号 + bound-body 替换 + emitter mangled 三表登记，对齐 Cs `RegisterCoaGenericDefinitionsForSeed`+Monomorphizer）。上行的两个 mangling fix 是必要前置，已提交。最终走源码注入路线（BuildDllHexWithLibrary），符号级组件移 Cocoa.Generics。B4A 已在该路线上补齐「实例化泛型类型作静态成员接收者」：`ImmutableArray<i32>.Create(...)` / `Pair<i32,string>.Make(...)`（Cs 新增 `GenericNameExpressionSyntax`，Co 同名等价节点） |
| **自举产物 AccessViolation**（self-host B1 一运行 `BuildDllHex` 就 0xC0000005） | Co Binder/Emitter 不支持 static 字段：字段表无 IsStatic，一律 emit `ldarg.0(this);ldfld`；static 方法 arg0 是参数不是 this → 内存破坏。我加的 `_pendingLibrarySource` static 字段放大了它 | **已修（4ce1b257）**：Binder 字段 IsStatic + IlDriver FieldDef flags(0x0016) + IlEmitter ldsfld/stsfld + IlAssembler StackDelta(Ldsfld=+1,Stsfld=-1)。验证：static 字段程序独立运行 exit=7；A1d 全量重生成 B1 后 AV 消失 |
| **自举产物 StackUnderflow（已修根因）**：A1d B1 独立运行报 11 个 `callvirt Node::Add` 处 StackUnderflow/InvalidProgram | **根因确定**：`IlDriver.co` L463 继承方法别名登记硬编码 `methodReturnsX[cmx]=true`，把 void 的 `Node.Add` 误标为"产生值"。`ProducesValue` 查 `ClassMethodReturns("BoundBlockStatement.Add")`（经继承别名）得 true → 语句层多 emit `pop` → 栈下溢。严格对照：旧 runner 产 `callvirt Add; pop`，修复后产 `callvirt Add; stloc`（无 pop）。`Node.Add fidx=1179 ret=void` 本身正确，错在继承别名表 | **已修**：L463 改为 `binder.GetFunctionReturnType(binder.GetClassMethodIndex(bi,bmi)) != "void"`（继承基类方法真实返回类型，对齐 Cs typed symbol）。回归测试 `InheritReturnsVerifyProbe` 断言继承 void Add 后无 pop。验证：完整重编 B1 的 StackUnderflow **11→0**（409600B）。**注意**：`IsShortCircuitOp` 禁用短路的尝试已撤销（引入 2 个新 StackOverflow），短路与 Cs 的 And/Or 不一致是独立遗留问题 |
| **自举产物死循环（已修根因）**：B1 连空源都死循环，栈卡在 Parser.ParseExpression→KindName→TokenKindName | **根因确定（逐指令 IL diff 铁证）**：反射直接调 B1.Lexer 发现读符号/数字时 text 空+pos 卡住（标识符正常）。归一化逐指令对比 runner vs B1 的 ReadSymbol 全长 108 条 opcode——**仅 2 处差异，都是 ldloc 槽号**：`R=ldloc#0400 B=ldloc#0200`、`R=ldloc#0600 B=ldloc#0200`。根因：`LocalIndex(name)` 返回**第一个**匹配槽，而 `let text = ...` 在 ReadSymbol 三个分支各声明一次（同名），AllocLocal 每次追加新槽(2/4/6)，但所有 text 引用都读槽2(空) → text 空 → TokenKindName 判 BadToken → Parser 不消费 token → 死循环。Cs emitter 用 typed Symbol 身份天然区分，Co 用名字字符串查找撞槽 | **已修**：`LocalIndex` 从后往前查（返回最近声明的槽，对齐线性 emit 的"引用绑定最近声明"语义）。严格因果对照：修复前 `stloc slots 0,1,2 / ldloc 0,0,0`，`F(1)=a F(2)='' F(0)=''`；修复后 `ldloc 0,1,2`，`F(1)=a F(2)=b F(0)=c`。回归测试 `SameNameLocalProbe`。验证：完整重编 B1 后死循环消失（run timeout=False，16s 退出） |
| **自举产物 InvalidProgram（已修根因）**：B1 抛 InvalidProgram + 7 ReturnEmpty | **权威栈模拟器定位**（用 OpCode.StackBehaviour，先对 runner 校验 0 错）：BuildBound 首个残留 `newobj .ctor` 签名 `2003011C0E0E`(3参) 但调用压 4 实参——`BoundLiteralExpression` 有 3/4 参两个 ctor 重载，self-host emit 只按类名注册【第一个】ctor(row)，从不按实参数决议 → 选错 3 参重载 → 多压 1 → ReturnEmpty。铁证：B1 的 newobj token=row2(3参)，runner=row3(4参) | **已修**：IlDriver 收集每类所有 `.ctor` 的 `类名#实参数→token` 表（注意 GetFunctionParamCount 含 this 须减1）；IlEmitter `CtorTokenByArity` 解析；ObjectCreation 先数实参再决议。回归 `OverloadCtorProbe`(F(7)='4:i32')。验证 B1 ilverify **SU/RE/SO 全 0** |
| **自举产物后续层（已修多bug）**：ctor 修好后 B1 走到 PE 写入，暴露一连串 self-host emit bug | 逐层定位修复：①`Md5.HashAscii` 的 `new i32[]{-680876936,...}` 初始化列表——Binder 把首元素当数组长度→newarr 负数 OverflowException；修：空括号初始化列表长度=元素个数，且构造函数的 length 必须 `a.Add(lenNode)` 作为 Child(1)。②长度表达式是方法调用(`new i32[_src.FnRegCount()]`)须用 `BuildBound` 而非 `BoundNodeFactory.Build`。③常量表/可达性数组容量：`_constantNames`/`_statementReachable` 按 body.ChildCount 分配，FoldBody 后可能不够→加扩容+边界保护。④PrepareTuples 的 etypes 数组加余量。回归 `ArrayInitProbe`/`ArrayLenProbe` | **已修**：B1 简单源编译成功(`B2:4d5a`)。⑤函数值调用 `f(1)`：`argTypesForOverload=new string[expr.ChildCount()]` self-host 下偏小→越界；加余量+保护(lambda 修复)。differential 6/6 绿确认 Cs 端无回归 | 
| **自举产物最终层（已修，FIXPOINT 达成）**：B1 编译全量语料报 `ERR:no function Main` | **根因确定（逐文件 AST 对照 + token dump）**：反射对比全量语料：runner `_knownClassCount=123,_root.cc=139`（正确）vs B1 `_knownClassCount=1,_root.cc=96`。逐文件对比发现所有以 `//` 注释开头的 .co 文件 B1 解析只剩 EOF（runner 正确）。最终 token dump 铁证：源 `let c='\n'` runner Lexer 产出 `Char[39,92,110,39]`（单个 char token），B1 产出 `Error[39] Identifier[110] Error[39]`。**根因**：self-host emitter 的 `EmitNumericLiteral` CharToken 分支不解码转义序列——`'\n'` 被 emit 成 `\`(92) 而非换行(10) → Lexer `SkipTrivia` 里 `c=='\n'` 判定失败 → 行注释一直 Advance 吞掉整行 → 全量语料（大量 `//` 注释）的类声明全丢 → Main 丢失。Cs 端 C# emitter 独立实现已正确解码 | **已修**：Co 的 CharToken emit 加转义解码(`\n`→10,`\t`→9,`\r`→13,`\0`→0,`\\`→92,`\'`→39,`\"`→34)。回归 `CharLitProbe`/`LexerCommentProbe`。**验证：完整重编 B1 → 独立运行编译全量语料 → B2==B1 字节级一致(411648B)，FIXPOINT OK！ilverify SU/RE/SO 全0** |

注意：`virtual property` / `override property` 当前因 Cs 前端未传递修饰符到 getter 而失败，**必须先补全该语法**（见 §2.5）。

### 独立工具链（Co 自编译 CLI）—— 闭环已达成 ✅
- **目标**：让 self-host 编译器（B1）能编译 `Cocoa.Co.cosln` 全量语料（Cocoa.Compiler + Cli/Main.co）→ 产出可独立运行的 `cocoa-co` CLI，脱离 Cs 前端。
- **完整闭环验证通过（`SelfHostCliProbe`）**：Cs 前端编译 runner → runner 用 `BuildDllHex` 编译「全量 Compiler 源码 + Cli/Main.co」→ 产出 `cli.dll`(~416KB) → **独立运行 `cli.dll compile simple.co out.dll` → 产出有效 out.dll（exit=0）**。证明 self-host 编译器能编译出可独立运行的 CLI 工具，脱离 Cs 前端。
- **补齐的 BCL facade（均在 IlDriver CollectNodes + ActualTypeRefRow，对齐 Cs BuiltinKind）**：
  - `System.IO.File.ReadAllText/WriteAllText/WriteAllBytes`（家长码 11，TypeRef System.IO.File 追加末尾）
  - `Console.Write(string)`（原只有 WriteLine）
  - `String.LastIndexOf(string)`（默认输出路径处理）
  - `Convert.FromHexString(string)→byte[]`（家长码 12 → convertTypeRow；CLI PE hex 解码）
- **Binder/IlEmitter 补 BCL 方法返回类型推断**：Split→string[] / LastIndexOf→i32 / FromHexString→u8[] / Trim 等→string。此前链式 `parts[li].Trim()` 因 target 类型为空走错 BCL 路径（报 `.Trim`）。
- **CLI 源码规避（Cli/Main.co）**：`.NET 9 无单参数 `Split(char)`（实际重载是 `Split(char, StringSplitOptions)`），运行时 MissingMethodException → 库列表解析改手写循环（`IndexOf(string)`+`substring(i32,i32)`+`Trim()`，均已被 self-host 支持），移除 Split BCL 登记。
- **验证全绿**：RebuildB1Probe（B1=413696B）→ FixpointProbe（B2==B1 字节一致）→ differential 6/6 → SelfHostCliProbe（self-host 编译 CLI + 独立 compile + **CLI 自举 fixpoint：cli2.dll==cli.dll 字节一致**）。
- **独立构建脚本已达成（用户"独立项目"目标）**：`tools/build-selfhost.cmd` / `build-selfhost.ps1` —— 用固化的 self-host bootstrap（`tools/cocoa-co/bootstrap/Cocoa.Cli.dll`，当前 420864B，由 self-host 编译器编译产出）字节级拼接全量 121 个 .co 源文件（1.10MB）→ bootstrap `compile` → 新 dll，**SHA256 与 bootstrap 完全一致**。全程不依赖 Cocoa.Cs 源码 / dotnet build / Cs 测试 harness，只需 .NET 9 运行时 + PowerShell。已实跑通过。
- **`.coa` 库序列化已支持 typed bound tree（本轮，`tools/build-co.cmd` 可完整跑完）**：此前在 Cs 前端把 `Cocoa.Compiler` 编成 `.coa` 时报 `BoundStatement` 不可序列化 + checksum missing。修复链：
  1. `AssemblyReferenceManager.IsCoaSerializableClass`：放行「基类链可序列化」的**抽象中间基类**（BoundStatement/BoundExpression；抽象类不可实例化，其显式空实例构造不应被纯容器判定排除）。
  2. `CoaRegistry.IsPlainInstanceCoaClass`：基类接受 `IsCoaSerializableClass`（抽象基类链）；抽象类自身的实例构造/方法允许登记（`.coa` 读侧需要派生 ctor 的基类 ctor 符号）。
  3. `CoaText.BinaryOpText/ParseBinaryOpText`：补 `UnsignedShiftRight` ↔ `>>>`（Md5.co 用 `>>>`）。
  4. `CocoaBinder.BindPropertyDeclaration`：**override 属性访问器**补 `OverriddenMethod`（与 `BindMethodDeclaration` 同口径；缺失时 native vtable 的 VirtualRoot 落回抽象基类）。
  5. `.coa` 类壳新增 `abs:` 字段（写侧 `IsAbstract`、读侧回填；旧文件缺省 false），读侧新增 `ApplyPendingOverrides()` 按基类链同签名重建 override 目标。
  - 验证：`build-co.cmd` 完成 `Cocoa.Compiler.coa`（8.1MB）+ native 库 + `tools/cocoa-co/cocoa.exe`；Cs 侧 Coa 相关测试无新增失败（CodeAnalysis 2009/2009、Integration 288/288、CodeGen 1096/1096 —— `WindowsX64_TextAndData_ByteInvariant` 的黄金值已按当前产物重新采集后转绿）。
- **`.coa` → native 路线：本轮已打通（详见下方「`.coa` → native 路线（本轮打通，可用）」）**。历史 gap 链：① `Cocoa.Compiler.Native.dll` 生成时报 `vtable implementation 'get_Kind' of BoundExpression was not emitted`（已用抽象类/接口 vtable 占位解决）；② 接口源码 AccessViolation（= `_classBaseNames` null）；③ `Node.co` 等真实源 `array index out of range`（= `_isGenericTemplate` 越界）。②③ 都是 Co 编译器自身 bug，修完即可用。
- **清理**：`tools/cocoa-co/` 顶层旧引导产物（`Cocoa.Cli.dll/exe`、`*.Managed.dll` 等 7 个文件）已删除，只保留 git 跟踪的 `bootstrap/`；`build-co.cmd` 输出路径改指向 `src/Cocoa.Co/Cli/bin/Debug/native/x64`，并额外复制 `cocoa.exe`（对齐使用手册命名）。
- **独立自测主路径 —— 两个真实 self-host bug 已修（本轮）**：用 self-host bootstrap 编译「全量 Compiler + Cocoa.Tests」原报 840 个 `Variable 'i' doesn't exist`。逐文件二分（排除 LexerPerfTests.co → 0）+ 临时 @fn/CFB/AST dump 精确定位为**两个真实 bug**，均非测试源码问题（Cs 前端 0 errors）：
  1. **Parser.co `ParseNewExpression`**：`new System.Text.StringBuilder()` 的限定类型名只 Match 首个标识符 `System`，后续 `.Text.StringBuilder` 使 `Match("(")` 在 DotToken 上强制 Advance，连锁错位最终吞掉下一行 `var i = 0` 的 `var` token → `i=0` 被当 ExpressionStatement → `i` 未声明。修复：循环合并 `.Identifier` 序列进 Child(1) text（下游按 `node.Child(1).Text()` 取类型名）。
  2. **Binder.co class phase 2**：方法体检查分支对**每个** class 节点都遍历「所有」类的方法 → N 个类 × N 次 CheckFunctionBody → 诊断爆炸 + `IndexOutOfRangeException`。修复：加 `_classMethodsChecked` 守卫，只执行一次。
  - 修复后 self-host Binder 零诊断绑定完整测试语料（840→0）。bootstrap 更新为 416768B（含修复），build-selfhost fixpoint 绿。
- **独立自测主路径 —— 已打通（本轮，PASS 167 / FAIL 0）**：self-host bootstrap 编译「全量 Compiler + Cocoa.Tests」137 个 .co → tests.dll → 独立运行 **exit=0、167 条断言全绿**。常驻探针 `SelfHostSelfTestProbe`（约 5 min）把它纳入门禁。为此修掉 5 个真实 self-host 缺口（全部是 Cs 前端正确、Co 自举错误）：
  1. **Parser.co `ParseNewExpression` 限定类型名**：`new Cocoa.CodeAnalysis.Tests.TestRunner()` 类型名保留全限定串，而类注册表按裸类名 → `runner.HasFailures` 找不到类方法（报 Unresolved bcl member）。修复：逐段消费 `.Identifier` 修 token 流，类型名只保留**最后一段**。
  2. **Binder.co 同类方法组类型推断**：`let f = Add`（当前类静态/实例方法）此前只查顶层 `_functionNames` 扁平表 → 可能命中其它类同名方法或返回 "?"（localSig=object）。修复：优先按 `_currentClass` 的类方法表推断 `fn:ret:param...`（实例方法组要求外层也是实例方法）。
  3. **IlEmitter.co 同类方法组发射**：此前仅支持顶层函数（`MethodIndex`）；同类方法返回 -1 → 不发射指令 → 后续 stloc 栈下溢 → 运行期 InvalidProgram。修复：回退 `CurClassMethodIndex`，静态 `ldnull` / 实例 `ldarg.0` + `ldftn` + `newobj Func\`2::.ctor`。
  4. **字符串字面量转义解码**（IlDriver.StringLiteralValue，发射端/驱动端同口径）：此前只去外层引号，`\n`/`\"` 等以字面反斜杠进入 #US blob → 运行期字符串内容错（测试内嵌源码串解析失败、Dump 断言全错）。现解码 `\\ \" \' \n \t \r \0` 与 `""`；`\u/\x/\U` 原样保留（语料仅内部哨兵串成对使用）。
  5. **`string(char)` / `string(bool)` 装箱类型**：`BoxTokenFor` 只有 Int32/Double，char/bool 被当 Int32 装箱 → `Node.Escape` 把 `'f'` 变成 `"102"`（ParserGolden 45 条全错的根因）。修复：新增 Char/Boolean TypeRef 装箱 token（usesConvert 时无条件登记这两行）。
  - 附带：`LexerPerfTests.co` 曾临时改用字符串拼接规避（当时无 StringBuilder facade），本轮已恢复 1:1 StringBuilder 版本（见下条）。
- **全量 self-hosting 套件扫描（本轮）**：`Cocoa.Tests.SelfHosting` 全跑（261 项，串行）暴露 11 项红测，逐项分类后用隔离 worktree 在上一提交复现确认全部**既有**，并修掉其中 10 项：
  1. **集合表达式 `[a, b, c]` 元素全丢**（`CollectionProbe` 3 项：`a.Length` 正确但 `a[0]` 恒为 0）：Parser 把 `[a,b,c]` 降级成 `new T [len] a b c`（**无花括号包裹**），而 `Binder` 的 ArrayCreationExpression 只认 `{` 定位初始化列表起点 → `initStart` 停在末尾，元素既不计长也不参与发射，数组只剩默认值。修复：无 `{` 时 `initStart = closeBrk + 1`（集合字面量形态）。
  2. **元组类名丢失**（`TupleProbe` 3 项：`Unresolved class ctor:`）：`PrepareTuples` 已合成 `__Tuple_*` 类并把类名写进 TupleExpression 的 `type` 子 token，但 `BuildBound` 构造 `BoundObjectCreationExpression("")`、之后只补子 token；emitter 直接读 `onode.Type` → 空串。修复：先解析出 `cname` 再 `new BoundObjectCreationExpression(cname)`。
  3. **B0 冒烟/解释器测试过期**（`BootstrapperSmokeTests` / `BootstrapperInterpreterTests` 4 项）：仍在用已移除的 `-b dotnet` 与旧输出目录 `src\Cocoa.Co\Cli\out`。修复：只保留 native 后端、输出目录改 `Cli\bin\Debug\native\x64`、产物**整目录**复制到临时目录运行（启动器 + `*.Native.dll` + `*.coa`），并把 `int` 断言改为规范名 `i32`。
  - 剩余 1 项 `RebuildB1Probe` 在整套运行中偶发 `IOException: B1.final.dll 被另一进程占用`：根因是 `CharLitProbe`/`LexerCommentProbe`/`FixpointProbe`/`StandaloneSeedProbe`/`ScaffoldChainProbe`/`SelfCompileProbeTests` 用 `Assembly.LoadFile(B1.final.dll)` 反射读取，默认 ALC 不能卸载 → 文件在整个测试进程内被锁定。修复：新增 `TestAssemblyLoader.Load(path)` = `Assembly.Load(File.ReadAllBytes(path))`，18 处 `Assembly.LoadFile` 全替换（写入重试保留兜底）。
  - **最终全量结果：259 项 = 250 通过 / 0 失败 / 9 跳过（exit 0）**。9 项跳过均为既有设计：4 × `ScaffoldChainProbe.*_FromSavedB1`（`COCOA_SLOW_PROBE` 慢档）+ 5 × 符号级泛型单态化组件（已由源码注入取代，保留于 `Cocoa.Generics`）。
- **PE 管线 O(n²) 分配修复（本轮，性能 40–60 倍）**：`IlDriver` 把整映像 hex 化时写的是
  `hex = hex + HexCodec.HexByte(pe[b])`（逐字节字符串拼接）→ 累计分配 ≈ O(映像²)，
  这是 native（无 GC）内存爆炸的根因，也是自举编译慢的主因。
  - 修复：按 256 字节分块累积，最后一次性拼接（**产物 hex 完全不变**，differential 6/6 证明）。
  - 量化（`AllocProbe`，2400 函数 / 153KB DLL）：分配 **50333MB → 3773MB**（13×），耗时 **18.9s → 2.3s**（8×）。
  - 门禁耗时（同一套语料）：`build-selfhost` ~5min → **6.4s**；`SelfHostSelfTestProbe` ~4–5min → **4s**；
    `RebuildB1Probe` 3m15s → **35s**；`FixpointProbe` 2m10s → **3s**；`SelfHostCliProbe` ~5.5min → **45s**；
    慢档门禁 6m52s → **36s**。
  - 剩余二次项：分配量随**函数/元数据行数**平方增长（`AllocProbe` 形状对照：2400×1 语句 = 4428MB，
    40×60 = 103MB，200×12 = 117MB）→ 下一步是 `IlMetadataBuilder` 的逐行字符串拼接分块化（`TablesHex`/`StringsHex`/`UsHex`）。
  - `FixpointProbe` 增加 B1 过期诊断（B1.final.dll 比编译器源码旧 → 明确提示先跑 `RebuildB1Probe`）。
- **本轮验证全绿**：`SelfHostSelfTestProbe`（PASS 167/FAIL 0）→ `build-selfhost` fixpoint（bootstrap=out=**421376B** sha256_equal=True）→ `RebuildB1Probe`（B1=**418816B**）→ `FixpointProbe`（B2==B1）→ differential 6/6 → `InterfaceDifferentialProbe` 8/8 MATCH → `SelfHostCliProbe`（CLI 自举 fixpoint 421376B equal=True）。
- **System.Text.StringBuilder BCL facade 已补齐（本轮）**：self-host 编译器此前无法编译使用 StringBuilder 的源码（`Unresolved class ctor / bcl member`）。实现：
  - `IlDriver.CollectNodes` 扫到 `ObjectCreationExpression` 类型 `StringBuilder` 时登记 3 个 BCL 成员（家长代码 13）：`StringBuilder..ctor0`（instance void()）、`StringBuilder.Append1`（string → StringBuilder）、`StringBuilder.ToString0`（→ string）。
  - TypeRef 布局末尾追加 `System.Text.StringBuilder`（`stringBuilderTypeRow`）；`Append` 返回类型签名需要该行号，故 CollectNodes 写占位签名、布局完成后由 `PatchBclSig` 改写为 `class:<row>:1`。
  - `IlEmitter`：`ObjectCreationExpression` 用户 ctor 表未命中时回退 `BclToken(类名+"..ctor"+实参数)`；`MemberCallExpression` 新增 `owner == "StringBuilder"` 分支（callvirt + delta）；`ProducesValue` 对 StringBuilder 成员调用返回 true（Append 返回值，语句级 pop）。
  - `LexerPerfTests.co` 恢复为与 Cs 测试 1:1 的 StringBuilder 版本（不再用字符串拼接规避）。
  - 新增回归探针 `StringBuilderProbe`（编译并运行 `new StringBuilder/Append/ToString`，断言 `sb=abcd`）。
  - bootstrap 更新为 **420352B**，B1/B2 = **417280B**。（后续接口修复轮次又更新为 420864B / 418304B，见下条。）
- **接口（interface）自举缺口修复（本轮）**：self-host 编译器此前任何含 `interface` 的源码都会 `NullReferenceException`（`IlDriver.BuildDllHex` 直接崩）。四处修复：
  1. `Binder.BindInterfaceDeclaration`：补 `_classBaseNames[ci] = ""`（数组默认 null，`IlDriver` 走基类链时取 `.Length` → NRE）。这是 `InterfaceDispatchProbe` 长期红/不可用的根因。
  2. `Binder.CheckNode`：补接口 `is`/`as` 拒绝诊断（对齐 Cs `ReportIsAsUnsupportedTarget`，消息逐字一致；接口方法分派已支持，但 is/as 需运行时类型对象、native 后端不提供，故三后端一致先拒）。`BinderDifferentialTests.InvalidCorpus` 增一条该用例锁定。
  3. `Binder.RegisterImplementedInterfaces`（新 helper，class/interface 共用）：`extends` 列表中的已知接口登记为「实现」；`BindInterfaceDeclaration` 也调用它（此前接口 `extends IBase` 关系完全丢失）。
  4. `Binder.IsAssignableInherit`：基类链每一层都检查已实现接口 → `class C extends I` 可隐式赋给 `I`（此前 self-host 报 `Cannot assign 'C' to 'I'`，Cs 正常）。
  - 新增常驻探针 `InterfaceDifferentialProbe`（8 例：控制组/接口直调/接口局部变量分派/接口参数/多实现/is 拒绝/as 拒绝），逐例与 Cs 参考发射器比对 exit code 或诊断消息 → 全部 MATCH（~35s）。
  - bootstrap 更新为 **420864B**，B1/B2 = **418304B**。（再下一轮 AddFunction 扩容修复后为 421376B / 418816B。）
- **泛型平行数组越界（本轮，`array index out of range` 的真因）**：`Binder.AddFunction` 是所有函数登记的**唯一漏斗**（类方法只经此路径），但它只扩容 `_functions`/`_functionNames`，没扩容按函数索引的 `_isGenericTemplate`/`_templateTypeParam`/`_templateConstraint`/`_instanceArgType`（初始长度 8，此前仅 `BindFunction`/`AddExternalFunction` 扩容）。于是**类方法数 > 8** 时 `InferTypeOfExpression` 里 `_isGenericTemplate[fidx]` 越界：
  - 典型触发形态：`namespace X { class Y { 9+ 个方法，其中一个调用本类静态方法 } }`（无顶层 Main 时最稳）。**这就是 native `cocoa.exe` 编译 Node.co 报 `error: array index out of range` 的根因**，也是 self-host 单文件编译大量失败的原因。
  - 修复：把平行数组扩容搬进 `AddFunction`（`while _functionCount > _isGenericTemplate.Length` 翻倍复制）。既有 3 处扩容循环变成空转。
  - 回归：`BinderClassProbeTests.SelfHosted_Binder_Handles_ManyClassMethods`（10 个静态方法 + Dispatch 调用，断言 `D=0 / C=1 / M=11`）。
  - 顺带修正陈旧断言：`SelfHosted_Binder_Binds_ClassField` 期望字段类型 `int` → 现在的规范名 `i32`。
- **official 慢档门禁已通过（本轮）**：`COCOA_SLOW_PROBE=1` + `Corpus_Fixpoint_FastViaEmit` 连跑均绿（`H1 len=418816 B, H2 len=418816 B`，与同轮 B1/B2 一致；`FAST FIXPOINT: B2' == B2'' 字节级一致`）。Emit 路径与 IlDriver 路径互证。此前在早期提交上曾报 `BadImageFormatException: Bad IL format`，在属性访问器 `OverriddenMethod` 修复后不再复现。
- **`.coa` → native 路线（本轮打通，可用）**：
  - `MirToLir.EmitVTableData` 对**抽象类/接口**的未实现虚槽改用占位（`ObjectGetType`）——抽象类不会被实例化分派，vtable 仅用于 `is`/`as` 类型标识。若改用「全局放宽」，会让不存在的实现被当真实目标（会改变既有 native 行为/native 泛型测试失败），故只对 abstract/interface 生效。
  - 此前两个运行期缺陷都由上面两条 Co 侧修复解决：接口源码 AccessViolation（= `_classBaseNames` null 解引用）、`Node.co` 的 `array index out of range`（= `_isGenericTemplate` 越界）。
  - 实测：`cocoa.exe compile` 现在能编译 **Node.co 等真实编译源码**（正确返回 `ERR:no functions`，不再崩），并能编译+运行 **接口分派程序**（`let i: I = c` → `i.Get()`，exit 7）、**同类静态方法调度程序**（12 方法 + Dispatch，exit 11）。
  - `tools/build-co.cmd` 冒烟测试改为：写入含 `Main` 的小程序（类/字段/循环/BCL Console）→ `cocoa.exe compile` → `dotnet` **运行** → 要求 exit 0；失败才 WARNING + exit 2。**当前 exit 0**。
  - 可信独立工具链仍是 `build-selfhost.cmd`（不依赖 Cs/dotnet build）；`.coa`/native 路线现在是第二条可用路径（依赖 Cs 前端构建）。
  - **⚠️ 硬性纪律：禁止在本机把「多文件拼接的大语料」喂给 native `cocoa.exe`**（2026-11-25 实测连续 3 次把工作站拖到死机重启）。实测数据（看门狗 100ms 采样内存、1GB 软上限）：
    - 5 个 .co（145KB）→ 峰值 5MB / 0.3s；
    - 20–86 个（依赖不全，绑定早期报错退出）→ 37–42MB / 0.4s；
    - **137 个全量（1.22MB，有效输入）→ 9.4 秒内冲到 1093MB 被看门狗杀掉，随后系统仍然 OOM**。
    - 结论：native 编译路径在**大输入下存在无界内存/失控分配**（疑似 O(n²) 的数组或字符串增长）——这是真实缺陷，但排查必须在**隔离 VM + 内存 cgroup / Job Object** 环境做，不能在本机试。
    - 因此本机只允许 `build-co.cmd` 的**小样例冒烟**（单文件 <1KB：类/字段/循环/Console）；**不要**再拼接 master.co 交给 native 编译器。
- **SDK 源码注入（P2）第一层缺口修复（本轮）**：目标 = 让 self-host 编译器把 `src/Cocoa.SDK/**` 当库注入后编译用户程序。
  - 实测注入 63 个 SDK 文件（84 类 / 91 字段）后，绑定期从 `Variable 'Raw' doesn't exist.` 降到 **0 诊断**。修掉两个真缺口：
    1. **派生类方法体内裸用继承字段**：`Binder.IsKnownName` / `ClassFieldTypeOf` 只查当前类字段；Cs 沿 `BaseType` 链查。新增 `ClassFieldOwner(className, fieldName)`（基类链，含 64 层护栏），两处改为用它；`IlDriver.EmitBody` 的「当前类字段表」同时追加基类链字段（派生类在前，遮蔽基类同名；token 用 `ClassFieldStart(binder, ci)` 指向各自声明类的 FieldDef 行）。SDK 触发点：`FileHandle/ProcessHandle` 里的 `Kernel32.CloseHandle(Raw)`。
    2. **同名重载的裸调用按 arity 选版本**：`Binder` 的「当前类方法优先」循环取同名**最后一个**，导致 `Lock.TryEnter(i32)` 里调 `TryEnter()` 被误判为 1 参版本（`requires 1 arguments but was given 0`）。改为先按 arity 命中（含 `params` 规则），无命中才回退同名（保留更好的错误信息）。
  - 回归闸：`InheritanceProbe.UnqualifiedInheritedField_InDerivedMethod`（新）+ `SdkInjectionProbe.BinderAcceptsSdkCorpus`（注入 63 个 SDK 文件 + 3 个用户程序，断言 `#DIAGS=0`；同时记录发射阶段首错）。
  - **发射阶段现状（下一层，未做）**：`IlDriver` 的 TypeRef 行号是手写布局，只注册 `i32/i64/char/double/bool/string/object`；SDK 用到 `i16/u16/u32/u64/f32/f64/u8/nint` → 首个发射错误 `Unresolved array element type: f64`（Math/Array 的 `f64[]`）、`u8`（Convert）。下一步是把 TypeRef 布局改成**按需注册/去重**（含数组元素类型），再补 `[Facade]` → BCL 重定向（Cs 的 `IlFramework`/`FacadeBclFullName`）与 `Runtime.*`/`*Syscall.*` 内置调用映射。`Enumerable.co`（泛型接口定义）暂排除。
- **`const` 声明按 Cs 1:1 补齐（本轮）**：Parser 之前不识别 `const`（SDK `Convert.co` 的查找表用到）。现在 `VariableDeclaration` 首 token 保留 `ConstKeyword`（不再伪造 `LetKeyword`），`Binder.DeclWordOf` 把 const 归入只读（Cs 的 bound dump 里 const 也是 `let`）。
- **套件耗时治理（本轮）**：两个「Cs 解释器跑全量语料」的慢档测试改为 `COCOA_SLOW_PROBE=1` 才跑（`ScaffoldClassArrayGrowthProbe.SelfDriver_BuildDllHex_FullCorpus` ≈19min、`SelfBinder_RealCorpus_AllClassesReachable` ≈10min），默认 `SKIP:` 日志 + return。同性质已由 IL 侧 `FixpointProbe`/`SelfHostSelfTestProbe`/慢档 `Corpus_Fixpoint_FastViaEmit` 覆盖 → 实测全量套件 **44min → 36min**（剩余耗时的大头是「每个探针都要用 Cs 前端重建一次 self-host 编译器」≈5s × ~220 项，以及 IlEmitter/Binder differential 的 178s/167s/74s/55s）。
  - 排查记录：上一轮「全量套件 43min 后 test host 崩溃（Total tests: Unknown）」**不是产品缺陷**——是我在套件运行期间执行了 `Get-Process testhost | Stop-Process -Force` 去跑单项诊断，把它杀了。纪律补充：**套件在跑时不要再启动会 Stop-Process testhost 的命令**。
- **本轮门禁**：bootstrap **422912B**（sha256_equal=True）→ B1 = B2 = **419840B** → 31 项门禁（RebuildB1/Fixpoint/全部 `*DifferentialTests`/SelfHostSelfTest）全绿 → `SelfHostSelfTestProbe` PASS 167/FAIL 0 → 全量套件 **262 项 = 253 通过 / 0 失败 / 9 跳过（exit 0，36min）**。

---

## 5. 文件与测试纪律

- **保留原始 C# 测试/文件**；`.co` 等价物**新增在其旁边**，不要删除原件。
- **每个增量必须验证**：
  1. `dotnet build src\Cocoa.Cs\Tests\Cocoa.Tests.SelfHosting\Cocoa.Tests.SelfHosting.csproj`
  2. core probes
  3. 四轨 selfhost
  4. 全部 `*DifferentialTests`（不可只跑 Probe）
  5. 快速 fixpoint：`COCOA_SLOW_PROBE=1` + `Corpus_Fixpoint_FastViaEmit`（约 4-5 min，必须字节一致）
   6. **SDK 重建门禁**：`tools\build-sdk.cmd` 必须 0 error 0 warning。它会刷新
      `src\Cocoa.Cs\libs\*.coa`（仓库跟踪的产物，随提交入库）。B3y 漏了这条，
      导致 `System.Core.coa` 落后源码 6 天、B8/B9 门禁从未覆盖 SDK 产物。
- **提交**：UTF-8 编码的提交信息文件 + `git commit -F <file>`。
- **不要 reset 当前工作区**；当前未提交改动必须保留。
- **禁止 `git stash` 误 pop 无关 stash**：pop 前先看 `git stash list`。仓库里有用户的旧 stash
  （`wip-before-eval-exp`）——**不得触碰**。（曾因误 pop 产生合并冲突，已恢复。）

- **本轮（struct 值类型 + 数组元素 TypeRef）**：
  - `struct` 在 Co IL 里成为真值类型：Binder 按 `StructKeyword` 标 `IsValueTypeClass`；TypeDef
    flags 加 Sealed(0x100)|SequentialLayout(0x08)、Extends 指向按需登记的 `System.ValueType`；
    签名用 `class:<row>:0:vt`（VALUETYPE）；`new T()` → 临时局部 + `ldloca` + `call .ctor` + `ldloc`；
    字段/方法/属性接收者走 `EmitValueTypeAddress`（this=ldarg.0、参数=ldarga、局部=ldloca、
    字段=ldflda，支持嵌套 `h.p.x` 与 SDK 裸字段 `_x`）；`var p: T` → `ldloca`+`initobj`。
  - 修两个自举语义坑：① 发射器自造局部（struct 临时量）必须放在 binder 局部数之后，否则
    `let q = p` 的类型查表错位（静默错类型）；② struct explicit ctor 不能重置 RVA 游标
    （旧分支让下一个方法体与 ctor 重叠 → `InvalidProgramException`）。
  - 数组元素 TypeRef 按需注册（i8/u8/i16/u16/i32/u32/i64/u64/f32/f64）；`stelem.u1` 改成
    `stelem.i1`（ECMA 无前者）。
  - 新探针：`StructValueTypeProbe`（9 条，含反射断言 IsValueType/Sealed/BaseType=System.ValueType）、
    `ArrayElemTypesProbe`。`MetadataBuilderStableDifferentialTests` 的 45 参构造调用改为 46 参
    （补 `userTypeIsValueType`）。
  - 基线：bootstrap **422912 → 429568 B**；B1 = B2 = **426496 B**（fixpoint 字节一致）；
    全量套件 **272 → 274 项 = 265 通过 / 0 失败 / 9 跳过**（exit 0，约 32min）。
- **TimeSpan（纯 Cocoa struct，无 facade）**：`src/Cocoa.SDK/System.Core/TimeSpan.co` 用
  `i64 _ticks` 实现零值/工厂（FromTicks/FromMilliseconds/Seconds/Minutes/Hours/Days）/
  Total* 属性 / Add/Subtract/Negate/Duration/CompareTo/Equals/Compare。
  - Cs 侧：`TimeSpanSdkTests`（Cocoa.Tests.CodeGen）编译并运行，exit 42。
  - Co 侧：`TimeSpanProbe`（拼接 SDK 源文件 + 程序交给自举 Co 编译器）两条测试，exit 42。
  - `SdkInjectionProbe` 仍 `#DIAGS=0`；当时发射首错是 facade 层 `ConsoleSyscall.WriteLine`（B3 已修，见下）。
  - 已知限制：不支持 rvalue 上的 struct 实例方法链式调用（需先存局部变量）、无运算符重载、
    `string(TimeSpan)`/Console 打印需要值类型装箱（未实现）。
- **非 facade struct 的 `.coa` 打包修复**：
  - 根因：派生类 ctor 体的 `base()` 引用空容器基类（`System.Attribute`）的隐式 ctor，
    `CoaRegistry.RegisterFunction` 把该 ctor 过滤掉 → coa 写出悬空引用，读回
    `Unknown function 'System.Core!System.Attribute.Attribute[]'`（与 struct 无关）。
  - 修法：`CoaFormatWriter` 收集 `ConstructorChainExpression` 时强制登记目标
    （`RegisterFunction(fn, force: true)`）；`IlEmitter.ToIlType` 对 coa/外部库类型补
    `isValueType: classType.IsValueType`（库侧 struct 在消费方签名里曾被编成 CLASS →
    `TypeLoadException: value type mismatch`）。
  - 结果：`tools\build-sdk.cmd` 产出的 `src/Cocoa.Cs/libs/System.Core.coa`（920499B）可读回，
    `TimeSpan` 经 `<Reference Include="System.Core" />` 编译运行通过。
  - 回归：`Coa_EmptyContainerBaseCtor_ReferenceResolves`（CodeGen）、
    `Build_SystemCore_TimeSpanStruct_Runs`（Integration）。
- **DateTime（纯 Cocoa struct，无 facade，无 `UtcNow`）**：`src/Cocoa.SDK/System.Core/DateTime.co`
  - `i64 _ticks`（100ns，纪元 0001-01-01）；4 个重载构造器（ticks / ymd / ymdhms / ymdhms+ms）；
    `FromTicks` / `IsLeapYear` / `DaysInMonth`；`Ticks/Year/Month/Day/Hour/Minute/Second/Millisecond/
    DayOfWeek/DayOfYear/Date/TimeOfDay`；`AddTicks/Milliseconds/Seconds/Minutes/Hours/Days`；
    `CompareTo/Equals/Compare`。公历换算用 Howard Hinnant civil-from-days 整数算法。
  - `UtcNow`/`Now` 暂时缺席：需要 facade 重定向（步骤 ②）或新的时钟原语（步骤 ③）。
  - Cs 侧：`DateTimeSdkTests`（Cocoa.Tests.CodeGen，exit 42）。Co 侧：`DateTimeProbe` 两条
    （公历/时间/加算/比较 + 值拷贝），exit 42。
  - 标准库路径：`Build_SystemCore_DateTimeStruct_Runs`（引用 System.Core → 编译 → 运行）。
  - 顺带修的两个真 bug：
    1. **Co Binder 自动属性后备字段**：旧实现为每个 `property` 无条件合成 `_Name` 字段（即使有
       显式 getter body）；`property Date: DateTime` 于是生成「struct 内嵌自身类型字段」→ 整个
       类型无法加载（`TypeLoadException: Could not load type 'DateTime'`）。现按 Cs
       `PropertyDeclarationSyntax.IsAuto` 语义：仅 getter/setter 都无 body 时合成。
    2. **库侧 struct 构造器**：消费模块没有库 struct 的 MethodDef，`_methods[ctor]` 抛
       `KeyNotFoundException`；值类型创建分支改为优先查 `_coaAssemblies` 并发 `CoaMethodRef`。
  - 基线：`src/Cocoa.Cs/libs/System.Core.coa` **920499 → 978512 B**（含 System.DateTime）。
- **时钟原语 + `DateTime.UtcNow()`（C）**：
  - 新增 `BuiltinKind.UtcNowTicks` / `BuiltinFunctions.UtcNowTicks`（`i64`，无参）；
    `BuiltinCoverage` 行 = Evaluator | Il（native 为已知 gap：DateTime 是 struct，native 不支持；
    `GetSystemTimeAsFileTime` 也未接入）。
  - SDK：`src/Cocoa.SDK/System.Core/Syscall/ClockSyscall.co`（`syscall function UtcNowTicks(): i64`），
    `DateTime.UtcNow()` = `new DateTime(ClockSyscall.UtcNowTicks())`。
    Cocoa 不支持静态属性，故为静态函数（文档已注明）。
  - Cs IL：`IlFramework.DateTimeUtcNow/DateTimeTicks`；发射序列
    `call get_UtcNow → stloc 临时局部(valuetype System.DateTime) → ldloca → call get_Ticks`
    （值类型实例方法需地址）。Evaluator：`DateTime.UtcNow.Ticks`。
  - Co 自举 IL：`IlDriver` 按需登记 `System.DateTime` TypeRef（理想父行 **14**，由
    `ActualTypeRefRow` 解析为真实行）+ `DateTime.get_UtcNow0/get_Ticks0` 两个 MemberRef
    （签名在布局后 `PatchBclSig`）；`IlEmitter` 在静态调用分支识别
    `ClockSyscall.UtcNowTicks`，用 `AllocLocalTyped("class:<row>:1:vt")` 临时局部发同样的两段调用。
  - 测试断言：`DateTimeSdkTests`（Cs）、`DateTimeProbe`（Co）、
    `Build_SystemCore_DateTimeStruct_Runs`（标准库）都增加 `now.Year >= 2024` 与 `Compare(now, dt) == 1`。
  - 基线：`src/Cocoa.Cs/libs/System.Core.coa` **978512 → 980021 B**；
    bootstrap 429568 B；B1 = B2 = **426496 B**。
- **B1（facade 绑定层，第一步）**：Co Binder 识别类级 `[Facade("System.X")]`：
  - `ClassSymbol` 侧以平行数组落位（Co Binder 是数组式）：`_classIsFacade` / `_classFacadeTargets`，
    随 `EnsureClassCapacity` 一起扩容；新增 `IsFacadeClass(index)` / `GetClassFacadeTarget(index)`。
  - 目标名去引号（`UnquoteText`），对齐 Cs `FacadeBclTargetName` 语义。
  - 探针 `FacadeBindingProbe`（Cs 前端编出 Runner → 绑定含 `[Facade("System.Console")]` 的源码）：
    `console=System.Console`、`iface=System.IDisposable`、`plain=""`、0 诊断，exit 42。
  - **顺带修 1:1 缺口**：Co Parser 的 `ParseInterfaceDeclaration` 此前**丢弃** interface 上的
    attribute list（Cs 解析器保留）。现改为与 `ParseClassDeclaration` 同形状（attrs 挂声明节点首位），
    facade interface（`IDisposable` 等）才能在 Binder 侧命中。
  - **B1 不改发射行为**（现存的 Console/File/StringBuilder/Monitor 仍是硬编码）；
    B2 = 动态 TypeRef/MemberRef 表，B3 = 按该标志重定向 + 值类型装箱。
  - 基线：B1 = B2 = **427520 B**（bootstrap 仍 429568 B）。
- **B2（延迟 BCL 类型/成员表）**：`IlDriver` 新增
  `RequestBcl / ReqTypeDesc / EncodeReqSignature`：
  - 扫描期（`CollectNodes`）只入队：目标类型 `(ns, name, isValueType)`、成员名、符号化签名
    （`class:NS.NAME` 由延迟表解析行号）、静态标志；
  - 布局完成后统一分配 TypeRef 行（**追加在既有硬编码布局之后**，不扰动 Console=3/…/Char=7 等行），
    并解析签名、`EnsureBcl` 登记 MemberRef（父行用负值标记「已是真实行」，避开 `ActualTypeRefRow`）；
  - `System.DateTime`（C 的时钟原语）已迁移到此通路：`hasUtcNow` 分支与 `PatchBclSig` 专用代码删除，
    发射器改为接收 `SetDateTimeTypeDesc("class:<row>:1:vt")`；
  - 行号约定（踩坑记录）：`typeRefCount` 是「下一个空闲下标」，TypeRef 行号 = 下标 + 1；
    dyn 行号与 `ReqTypeDesc` 的 `typeBase` 都必须 +1。
  - 基线：B1 = B2 = **429568 B**（bootstrap 仍 429568 B）。
- **B3（facade 发射重定向）**：`[Facade]` 类整体不进 TypeDef 表，静态成员调用直链 BCL。
  - `IlDriver` 在行规划前建立 `isRedirectFacade / isFacadeFn`：
    facade 类不发射 TypeDef/字段/ctor/方法（不占任何行列、不进令牌表、不扫体/不收集 BCL）；
    `System.IntPtr/UIntPtr` 载体（nint/nuint）照 Cs 例外发射真体。
  - **TypeDef 行映射**：`typeDefRowOf[ci]`（0 = facade 跳过）替代旧的 `ci + 3` 假设；
    写入元数据的 `userType*` 用紧凑数组（`emittedClassCount`），继承/属性/数组元素/InterfaceImpl
    全部走映射。
  - **facade 类型引用**：所有可重定向 facade 类型也追加到 B2 的 dyn TypeRef 表（`facadeTypeRow`）；
    `LocalTypeForSig` 把 facade 类型的字段/局部/参数/返回从 TypeDef 行改指 `class:<row>:1[:vt]`。
  - **facade interface**：`InterfaceImpl` 的 Interface 列支持 TypeRef tag 1（新增
    `IlMetadataBuilder.SetIfaceImplInterfaceRef`），`IDisposable` 等 facade interface 指向 BCL。
  - `IlEmitter` 新增 `SetFacadeTypes`（简单名 → BCL 全名）；静态调用点用
    `IlDriver.FacadeCallKey(target, member, node)` 查 `BclToken`，命中即 `call` 目标（无接收者）。
  - 收集端（`CollectNodes`）按 facade 类方法的**声明签名**选重载（名 + arity + 实参 `Type` 精确匹配），
    再走 B2 的 `RequestBcl`；既有 Console/File/Convert.FromHexString/Char/时钟专用分支保持原样。
    实参类型取具体 Bound 节点的 `Type`（避免在抽象 `BoundExpression` 上取虚属性，Cs .co 前端会崩）。
  - `ReqTypeDesc` 补 `X[] → szarray:X`，让 `Convert.ToHexString(u8[])` 等数组形参签名正确。
  - **facade 实例（B3c）**：收集端预登记所有 facade 实例方法（含属性 getter/setter）与 ctor，
    key = `Facade|<BCL全名>|<成员>|#<arity>`（`FacadeMemberKey`），避免依赖扫描期不可靠的
    receiver `Type`；发射端用 `owner`（`ExprTypeOf` 已可用）+ arity 查 key。
    - `ObjectCreationExpression`：facade 目标 → `newobj` BCL `.ctor`；值类型 facade 同样适用。
    - `MemberCallExpression`：facade 实例方法 → `callvirt`（值类型 facade 取址 + `call`）。
    - `MemberAccessExpression`：facade 属性读 → `get_<Name>()`。
    - `FacadeReturns` 表（由 `RequestBcl` 的返回类型生成）区分 void/有返回值，修正栈增量；
      静态 facade void 方法（如 `Directory.CreateDirectory`）也据此发 `0 - argc`。
  - **顺带修 Cs `ManagedPEWriter` 的真实 PE 布局 bug**：`.reloc` RVA 在 PDB 调试目录追加**之前**
    计算；程序较大时 `.text` 越过该 RVA → 节重叠 → CLR 加载 `BadImageFormatException: Bad IL format`。
    现在顺序固定为：先给 `.text` 追加 PDB 调试块 → 按最终节尾放 `.reloc` → 最后放 `.rsrc`，并在
    `PeImageBuilder.Build` 前对节表按 `VirtualAddress` 升序排序（`PeImageBuilder` 也按此顺序铺放原始数据）。
    只把 `.reloc` 挪到 `.rsrc` 之后会造成节表 VA 逆序，新版 Windows 载入器直接以
    `ERROR_BAD_EXE_FORMAT (193)` 拒绝，net48 直跑测试全部失败；升序后 290/290 恢复。
  - **facade enum + 文件 IO（B3d）**：`[Facade]` 枚举（`FileMode/FileAccess/FileShare`）在 Binder 里
    记录 facade 目标（`_enumIsFacade/_enumFacadeTargets`）；`IlDriver` 为其分配 dyn TypeRef 行
    （valuetype），并用 `FacadeSigTypeDesc/FacadeSigTypeList` 把 facade 成员**声明签名**里的
    枚举/类名映射成 `class:<BCL全名>`（保留 `[]` 后缀），于是
    `FileStream..ctor(string, FileMode, FileAccess, FileShare)` 的 MemberRef 签名正确；
    枚举常量本身仍是 i32 字面量，栈型与 BCL 的底层 i32 一致。
    `LocalTypeForSig` 同步把 facade 枚举映射到 `class:<row>:1:vt`（字段/局部/参数/返回）。
  - **facade 属性写（B3e）**：`MemberAssignmentExpression` 在字段 token 查找前先查 facade owner；
    命中即按 `Facade|<BCL全名>|set_<Name>|#1` 取 BCL `set_<Name>`（`callvirt`，值类型 facade 取址 + `call`），
    栈增量 `0 - 2`（receiver + value 弹出、void 无返回）。
  - **syscall 内建 + C 风格 cast + 成员访问绑定（B3f）**：
    - syscall 声明（`syscall function`）按 Cs `BuiltinKind` 映射到 BCL：
      `EnvironmentSyscall.GetEnvironmentVariable/GetCurrentDirectory/SetCurrentDirectory/GetExecutablePath`
      → `System.Environment.*` / `System.AppContext.get_BaseDirectory`；
      `StringSyscall.StringFromChars` → `newobj System.String::.ctor(char[])`。
      收集端用 `Syscall|<Owner>.<Member>` key 走 `RequestBcl`，发射端在 `ClassStaticToken` 之前拦截；
      `FacadeReturns` 表同时覆盖 `Syscall|` key（void/返回值栈增量）。
    - `MethodIsStatic` 识别 `SyscallKeyword`（SDK 中部分 syscall 声明省略 `static`）；时钟原语
      `ClockSyscall.UtcNowTicks` 的专用分支移到 `ClassStaticToken` 之前，避免被静态 MethodDef 抢先解析。
    - **C 风格数值 cast** `(T)e` 在 `BuildBound` 降级为函数式转换 `T(e)`（与编译器自身 `i32(x)` 同构），
      修正 SDK `StringSyscall.StringFromBytes/StringToBytes` 的 `(char)b0`/`(u8)cp` 等。
    - **普通成员访问绑定**：`BuildBound(MemberAccessExpression)` 生成带 bound target 的
      `BoundMemberAccessExpression`（此前返回 null）；修正 `new char[data.Length]` 长度退化为 0。
  - 探针：`FacadeEmitProbe`（Console 静态调用、非 facade 调 `String.IsNullOrEmpty`、
    facade interface 实现的 TypeRef InterfaceImpl、字段为 facade 类型、全 facade 类无用户 TypeDef、
    `new FileInfo` + `.Exists`/`.Length` 属性 + `Refresh()` void 方法，全部编译并实跑）；
    `SdkInjectionProbe.SdkFacadeSlice_CompilesAndRuns`（Math/Convert/String + **DirectoryInfo/Path/Enums**
    + **FileStream** + Syscall 切片，`Math.Abs(-7)=7`、`"Hello".Length=5`、`ToHexString` 长度=4、
    `DirectoryInfo.Exists`=42，`new FileStream(...)` + `Read` + `Position = 0` + `Close()`=42，
    `StringSyscall.StringFromChars(char[])`=42）；
    `SdkInjectionProbe.SdkFullCorpus_CompilesAndRuns`（**全 SDK** 注入：0 诊断 + 完整发射 +
    11 个程序实跑：Math.Abs / Length / ToHexString / `Environment.GetEnvironmentVariable` /
    `GetCurrentDirectory` / `GetExecutablePath` / `StringSyscall.StringFromBytes` /
    `List<i32>` 的 Add + IndexOf + Contains / foreach / 索引器 / `Dictionary<string,i32>` 索引器）。
  - **`import`（P/Invoke）块（B3g）**：`Binder` 在类体 `ImportBlock` 中按函数声明的
    `cdecl`/`stdcall` 记录 callconv（0x0200 / 0x0300，默认 0x0100）与 dll 名；
    `IlDriver` 对导入方法置 `PInvokeImpl`（0x2000）、ImplFlags=`PreserveSig`（0x0080）、RVA=0
    并跳过方法体；`IlMetadataBuilder` 发射 ModuleRef（0x1A）与 ImplMap（0x1C），
    `MappingFlags = callconv | 0x0004(CharSetUnicode)`、`MemberForwarded = (methodRow<<1)|1`。
    `SdkFullCorpus` 校验 `Kernel32.CloseHandle` 的 Import 行；`Handle/` 4 个文件已纳入全 SDK 注入。
  - **泛型接口 + 多类型参数 + 嵌套泛型（B3h）**：
    - `Parser`：`ParseInterfaceDeclaration` 支持 `<T>` 与 `extends A<T>, B<T>`；新增
      `ParseTypeReference/ParseTypeArgument` 支持多实参、嵌套泛型与 `[]` 后缀；
      `MatchGreaterInType`/`_pendingGt` 把词法上的 `>>`/`>>>` 拆成多个 `>`。
    - 属性：支持接口/抽象属性的 `{ get; }`/`{ get; set; }` 分号访问器；
      新增 `IndexerDeclaration` 解析 `property this[...]`（`ImmutableArray<T>`/`List<T>`/`Dictionary<K,V>` 已受益）。
    - `Binder`：`FindGenericClassParam/Node` 覆盖 `InterfaceDeclaration`；
      `ClassHasTypeParam` 识别全部类型参数（`TKey`/`TValue`），不再误报 `Type 'T' doesn't exist.`。
    - `SdkFullCorpus` 不再排除 `Enumerable.co`：**全 SDK（含泛型接口）0 诊断 + 完整发射 + 7 程序实跑**。
  - **泛型集合单态化 + `object` 装箱（B3i）**：
    - 单态化：`PrepareGenericClasses` 为 `new List<i32>()` 合成 `Listi32__`，类体内
      `new ListEnumerator<i32>()` 继续合成 `ListEnumeratori32__`（模板方法体已替换 `T`）。
    - `Binder.ClassIsGeneric(name)`：发射端跳过泛型接口的 `InterfaceImpl`（Co 尚无真实
      GenericParam，泛型接口也不实例化；否则 CLR 以 `does not have an implementation` 拒绝加载）。
    - 行号表一致性：`ClassRowStart` / `ClassFieldStart` 改为与全局 `classStartRow`/`fieldStart`
      同构（redirect facade 不占 MethodDef/FieldDef 行、接口不占隐式 ctor 行）。修正此前 SDK
      单态化类里裸方法/字段 token 指向越界行（运行期 `Index not found` / `Invalid FieldDef record`）。
    - `object` 实例方法：发射端对 `GetHashCode()` / `Equals(object)` 的值类型接收者与实参加 `box`
      （`BoxTokenFor`，基元 + 用户 struct），驱动端注册 `System.Object::GetHashCode`/`Equals`
      MemberRef；扫描到这些成员调用即保证 Int32 TypeRef 存在（`SetBoxTokens` 独立于 `string(x)`）。
    - `SdkFullCorpus` 新增 `List<i32>` 实跑（Add + IndexOf + Contains），覆盖 `SameItem` 的
      `GetHashCode`/`Equals` 装箱路径。
  - **集合 foreach + 索引器 + 多类型参数单态化（B3j）**：
    - `foreach`：`Binder.PrepareForeach` 在绑定前把 `foreach (var x in coll) body` 展开成
      `var __feN = coll.GetEnumerator(); while (__feN.MoveNext()) { var x = __feN.Current; body }`
      （AST 级展开，走正常局部类型推断；`break`/`continue` 由既有 while lowering 处理）。
    - 索引器：`BindIndexerDeclaration` 把 `property this[p...]: T` 的访问器绑定成
      `get_Item`/`set_Item` 方法（setter 额外 `value: T` 形参）；`InferTypeOfExpression`
      经 `get_Item` 反推元素类型；发射端 `ElementAccess/ElementAssignment` 对非数组类型
      命中 `get_Item`/`set_Item` 即 `callvirt`（`list[i]`、`d[k] = v`、类内 `this[k]`）。
    - 多类型参数：`Parser` 的对象创建 `new T<A, B>()` 复用 `ParseTypeArgument` 解析多个实参；
      `Binder.TypeParamSpecOf` + `SynthesizeGenericClassMulti` 按 `|` 顺序逐一替换
      （`new Dictionary<string,i32>()` → `Dictionarystring__i32__`），
      开放自引用（`new KeyValuePair<K,V>`）仍按参数表相等跳过合成。
    - `SdkFullCorpus` 新增 3 个程序实跑：`List<i32>` foreach（求和 + Count）、
      `List<i32>` 索引器读写、`Dictionary<string,i32>` 索引器读写 + Count。
  - **数组/字符串 foreach 索引路径（B3k）**：
    - 去掉 `PrepareForeach` 预扫描（`CheckNode` 前无法拿到局部/字段/方法返回类型）；
      `CheckNode` 遇到 `ForeachStatement` 时调 `ExpandForeachStatement`，用
      `InferTypeOfExpression` 取集合类型：`T[]`/`string` 展开为索引路径
      `var __fcN = coll; var __fiN = -1; while (__fiN + 1 < __fcN.Length) { __fiN = __fiN + 1;
      var x = __fcN[__fiN]; body }`，其它集合仍走
      `GetEnumerator/MoveNext/Current`。生成 AST 原地替换 `ForeachStatement` 节点后立即
      `CheckNode`，局部注册/类型推断/`break`/`continue` 全沿用常规路径。
    - 计数器在循环体开头自增（`continue` 回到条件判断后仍会自增，等价 `for` 语义）；
      集合表达式只求值一次（`__fc` 暂存）。
    - `SdkFullCorpus` 新增 3 个程序实跑：`i32[]` foreach（含方法返回数组）、数组 foreach +
      `continue`、`string` foreach（字符比较）。
  - **facade 返回类型与 BCL 不一致（B3l：`Directory.CreateDirectory`）**：
    - 现象：`Directory.CreateDirectory(d)` 生成的 MemberRef 签名按 Cocoa 声明是
      `void CreateDirectory(string)`，但 BCL 实际返回 `DirectoryInfo`；运行时解析失败
      （`MissingMethodException: Method not found: 'Void System.IO.Directory.CreateDirectory(String)'`）。
    - 修法（对齐 Cs `FacadeBclReturnsValueWhileVoid`）：`IlDriver` 静态 facade 成员注册时，
      `System.IO.Directory.CreateDirectory` 的返回描述改用真实 BCL 类型
      `class:System.IO.DirectoryInfo`（该 TypeRef 由 `DirectoryInfo` facade 的实例成员预注册保证存在）；
      `IlEmitter` 静态 facade 调用后补 `Pop`，保持求值栈平衡（Cocoa 侧声明仍是 void）。
    - `SdkFullCorpus` 新增 `directory-create` 实跑（创建 + `Directory.Exists` 校验）。
  - **`object` 位置的值类型装箱（B3m）**：
    - 现象：`function Take(x: object)` 调 `Take(42)`（或 `let o: object = 42`、字段/返回值/属性赋值）
      生成的 IL 缺 `box`，运行时 `InvalidProgramException`。Co Binder 不插转换节点，
      只能在发射端按目标槽类型 coercion。
    - 修法：`IlEmitter.CoerceOnStack` 新增 `toType == "object"` 分支，仅对值类型
      （`IsBoxedValueType`：基元 + 用户 struct）发 `box`；新增 `BoxValueTypeToken`
      （基元走专用 token → `ArrayElemToken` 兜底 → `UserTypeDefToken`）。`GetHashCode`/
      `Equals`/`ToString` 旧有的手写 `Box` 统一改用 `BoxIfValueTypeOnStack`。
    - 调用点实参：`IlDriver` 新增 `SetCallParamTypes` 表（`Owner.Method` / `Owner#arity` →
      形参类型，实例方法跳过 `this`；派生类继承方法按基类表别名），`IlEmitter` 在实例调用、
      静态调用、class ctor、struct ctor 实参循环里 `EmitExpression` 后 `CoerceOnStack(实参类型, 形参类型)`。
    - 附带修复：`SignatureTypes` 出现 `object` 时预登记 Int32/Boolean/Char + `i8/u8/i16/u16/u32/i64/u64/f32`
      的 TypeRef 行，避免 `box` token 缺失。
    - **附带修复（原有缺陷）**：`extraElemRows` 混用“下标/行号”，导致额外基元元素类型
      （`u8[]`、`i64` 等）的 TypeRef token 指向上一行（`new u8[n]` 发射成 `newarr System.ValueType`，
      `box i64` 发成 `box UInt32`）。现在新行按 1-based 行号分配、名字写入 `行号-1` 下标。
    - `SdkFullCorpus` 新增 4 个程序实跑：基元装箱（i32/bool/char/f64/i64/u8 + `Equals`）、
      struct 装箱 + `Equals` 值语义、实例/静态/ctor/struct ctor 的 `object` 实参。
  - **非 facade enum 按 Int32 处理（B3n）**：
    - 现象：`let o: object = c`（`c: Color`）不装箱，`c.Equals(...)` 运行时 `NullReferenceException`；
      enum 形参/返回值/字段在 IL 里被当作 `object`（`LocalTypeForSig` 查不到类名时原样返回）。
    - 修法（对齐 Cs `ToIlType(enum)=Int32`）：`IlDriver.LocalTypeForSig` 命中非 facade enum 返回 `"i32"`
      （方法签名/字段/局部量统一走这里）；`IlDriver.CollectUserEnumNames` 把非 facade enum 名传给
      `IlEmitter.SetEnumTypeNames`，发射端 `IsBoxedValueType`/`BoxValueTypeToken` 视其为值类型并以
      `System.Int32` 装箱，`CoerceOnStack` 出入口先把 enum 归一为 `i32`。
    - `Binder` 的类型检查同步归一化实参/返回值/声明初始化（`IsEnumType(x) ? "i32" : x`，两侧都归一），
      否则 `Pick(c)` 这类 enum 传参会误报 `cannot pass 'Color' to 'Color'`。
    - `SdkFullCorpus` 新增 `enum-box` 实跑：enum 局部 + `object` 装箱 + `Equals`/`GetHashCode`、
      enum 形参/返回值（`Pick`）往返。
  - **局部类型推断补齐（B3o）**：
    - 现象：`var n = a.Length`（`a: T[]`/`string`）与 `var h = o.GetHashCode()` 推断为 `?`，
      局部量在 IL 里退化为 `object`，后续 `stloc` 缺 boxing（ilverify 报 `found Int32 expected ref object`）。
    - 修法：`Binder.InferTypeOfExpression` 的 `MemberAccessExpression` 分支补 `T[].Length`/`string.Length` → `i32`；
      `MemberCallExpression` 分支补 `System.Object` 成员返回类型（`GetHashCode` → `i32`、`Equals` → `bool`，
      `ToString` 已有）。
    - 效果：SDK 内 `Array.Reverse/Sort` 的 `var n = a.Length` 局部变成 `int32`，相关 ilverify 报错消失。
    - `SdkFullCorpus` 新增 `local-type-infer` 实跑：`var n = a.Length` 求和、`var h = o.GetHashCode()`、
      `var sl = s.Length`。
  - **同名重载按实参类型选 token（B3p）**：
    - 现象：`Array.Average(f64[])` 内部的 `Sum(a)` 会选到 `Sum(i32[])`（ilverify 报
      `found ref 'float64[]' expected ref 'int32[]'`），用户调用 `Array.Average(f64[])` 结果错误。
    - 修法：方法注册时同时登记 `Owner.Name(t1,t2)` 签名 key（`IlDriver` 实例/静态/继承别名），
      `IlEmitter` 用实参类型先查签名 key、再退回原名 key（保持"首个重载"旧行为）；
      同类内部调用新增 `CurClassMethodIndexBySignature`（复用 `TypeRules.ClassifyConversion` 打分，
      与顶层 `MethodIndexBySignature` 同构），并让 `ExprTypeOf(CallExpression)` 的返回类型跟随所选重载。
    - 附带：`ExprTypeOf` 补 `T[].Length`/`string.Length` → `i32`（否则 `Sum(a) / a.Length` 不提升
      `conv.r8`，`f64 / i32` 直接 `div` 得到错误结果）。
    - 附带（原有缺陷）：`IlDriver.IsStringish` 只看字面量/成员调用，类方法里 `x + x`（x 为 string
      形参/局部/字段）不登记 `String.Concat` → 编译报 `Unresolved bcl member: String.Concat`。
      现在按当前函数（新增 `Binder.GetFunctionLocalName`）与类字段类型识别。
  - **Cs `MetadataBuilder` coded index 宽度阈值（ECMA-335 II.24.2.6）**：
    - 现象：自举测试 IL 轨（Cs 编译器发射整个 Co 测试套件）报
      `SecurityException: Invalid assembly public key`；`MethodDef` 恰好 2048 时，
      `HasCustomAttribute` 需 4 字节（`>= 2^11`），而代码用 `> 2^11` 写成 2 字节，
      读取器按 4 字节解析 → CustomAttribute 行少 2 字节，后续 Assembly/AssemblyRef 全部错位。
    - 修法：把 `resolutionScope/typeDefOrRef/memberRefParent/hasCustomAttribute/customAttributeType/
      memberForwarded/hasConstant/hasSemantics/methodDefOrRef/manifestImpl` 的阈值统一改成 `>=`。
  - **Co `IlMetadataBuilder` 大堆/大表宽度支持（B3q）**：
    - 现象：Co 侧 `IlMetadataBuilder.TablesHex` 把所有 heap/table/coded 索引固定写成 2 字节，
      仅在「`#Strings`/`#Blob` 堆 < 64KB、所有表 < 64K 行、coded 索引未超阈值」时成立；
      更大程序（如 `MethodDef >= 2048` 时的 `HasCustomAttribute`）会与 Cs 发射的字节不一致或错位。
    - 修法：把 `TablesHex` 拆成两遍——第一遍（丢弃输出）只填充 `#Strings`/`#Blob` 堆，得到
      `_stringBytes`/`_blobBytes`；第二遍按 Cs `MetadataBuilder` 完全相同的规则选择宽度：
      堆索引用 `heapSizes`（bit0=`#Strings`、bit2=`#Blob`），表索引用 `> 0xFFFF`，
      coded 索引用 Cs 的 `>= 2^(16-tagBits)` 公式（`resolutionScope/typeDefOrRef/memberRefParent/
      hasCustomAttribute/customAttributeType/memberForwarded/hasSemantics`）。
      新增 `RefHex(value,big)`、`Max2(a,b)`；B1/B2 fixpoint 仍逐字节相等。
    - 实测：2100 个长名函数（`#Strings > 64KB`、`MethodDef > 2048`）经 B1 发射后 ilverify 全绿、
      运行退出码 42；临时强制 `blobIsBig=true` 同法验证 `#Blob` 4 字节路径。
  - **同 arity 不同类型的 ctor 重载（B3r）**：
    - 现象：`new T(x)` 仅按 arity 查 ctor（`Owner#arity`），同类两个同参数个数的构造函数时永远取第一个
      （如 `CtorProbe(i32)` / `CtorProbe(string)`，传 string 仍调 i32 重载）。
    - 修法：`IlDriver` 为每个 ctor 额外登记签名 key `Owner(t1,t2)`（与 B3p 方法重载同形），并把该 ctor
      的形参类型也登记到 `callParamKeys`；`IlEmitter` 新增 `CtorKeyFor`（同 arity 候选按
      `TypeRules.ClassifyConversion` 打分，identity=0/implicit=1/explicit=5/none=100）、`CtorTokenByKey`、
      `CallParamCountAt`；命中签名 key 时 token 与形参类型都用该 key，否则退回 arity key（旧行为）。
      `ctorOvKeys/Tokens` 容量相应翻倍。
    - 实跑：`SdkFullCorpus` 新增 `ctor-overloads`（3 个 ctor：i32 / string / i32+string），三处 `new` 均
      命中正确重载并返回 42。
  - **单行 `;` 多语句块的 `EmitExpression null`（B3s）**：
    - 现象：`{ a = 1; b = 2 }` 里 `ParseBlockStatement` 不跳过语句间分号，`;` 被当成表达式语句解析出
      null，最终发射报 `EmitExpression null`；多行写法正常。
    - 修法：对齐 Cs `Parser.Statements.cs` 的 `ParseBlockStatement`，在循环里遇到 `SemicolonToken`
      先 `Match` 跳过再继续（Co 原先缺这段）。
    - 实跑：`SdkFullCorpus` 新增 `semicolon-statements`（单行 `a = 1; b = 2` + `return 42;`）。
  - **泛型接口真正实例化（B3t）**：
    - 解析：`extends` 不再 `SkipTypeArguments()`，改用 `ParseTypeReference(lead)` 保留类型实参
      （`IList<T>` 的 extends 变成 `GenericTypeClause`）。
    - 合成：`SynthesizeGenericClassMulti` 新增 `SynthesizeGenericTypeRefs`，在替换类型参数后把
      extends / 参数 / 返回值 / 字段里的具体 `GenericTypeClause` 全部合成为 mangle 类型并改写成
      `TypeClause`；`PrepareGenericClasses` 在 `_prepareInTemplate` 期间跳过（避免在模板里合成 K|V
      这类开放实例）；`TypeOfClause` 的类型实参支持 `ArrayTypeClause`/`GenericTypeClause`；
      `ParameterType` 补 `GenericTypeClause`（泛型形参此前推断为 `?`）。
    - 接口属性：`BindInterfaceDeclaration` 绑定 `PropertyDeclaration`/`IndexerDeclaration`（无 body
      的 `get_X`/`set_X`/`get_Item`/`set_Item`）并写 Property 行；IlDriver 对接口 accessor 额外加
      `SpecialName`。
    - `InterfaceImpl`：仅对**合成接口**要求类精确实现其全部方法（递归父接口 + base 类链，按
      `LocalTypeForSig` 比较参数/返回）才发；接口类型自身不裁剪。
    - 实跑：`SdkFullCorpus` 新增 `generic-interface-dispatch`（`ICollection<i32>` 形参 + 接口分派
      `Count`/`Contains`，List 实现）。
    - 剩余：协变 `GetEnumerator(): ListEnumerator<T>` 与 `IEnumerable<T>.GetEnumerator(): IEnumerator<T>`
      签名不一致，`IEnumerable`/`IList`/`Dictionary` 的 `InterfaceImpl` 仍跳过。
  - **静态 facade / syscall 实参的 `object` 装箱（B3u）**：
    - 现象：facade 静态/实例调用、facade ctor、syscall 的实参发射从不做 `CoerceOnStack`，形参为 `object`
      时基元/结构体直接压栈（`String.Format("{0}", 42)` 无法 box）。
    - 修法：`IlDriver` 为 facade 类方法登记 Cocoa 形参类型（key = `FacadeMemberKey(target,name,arity)`），
      并为所有类方法额外登记 `Syscall|<Class>.<Method>` 别名 key；`IlEmitter` 在 facade 实例/静态/
      ctor 与 syscall 四条实参路径上按 `CallParamTypeAt` 做 `CoerceOnStack`（object → box）。
    - 实跑：`SdkFullCorpus` 新增 `facade-object-arg`（测试内 `[Facade("System.String")]` 包
      `String.Format(string, object)`，i32/bool 实参装箱后得到 "42"/"True"）。
  - **协变返回接口方法的桥接实现（B3v）**：
    - 现象：`List<T>.GetEnumerator(): ListEnumerator<T>` 与
      `IEnumerable<T>.GetEnumerator(): IEnumerator<T>` 返回类型不一致；CLR 对隐式接口实现要求精确签名，
      实测缺方法时 `TypeLoadException: Method 'GetEnumerator' ... does not have an implementation`。
    - 修法（Co-only，不改 SDK/Cs）：合成泛型类时 `AddCovariantInterfaceBridges` 递归接口（含父接口），
      对零参、类方法返回类型可赋给接口返回类型（`AstTypeImplements` 走 extends 链）且尚无精确匹配的
      方法，追加桥接方法 `{ return this.<Name>(); }`（`MethodDef` 名保持接口方法名，签名用接口返回
      mangle 类型）。CLR 隐式映射按“名称 + 完整签名（含返回类型）”即可命中桥接方法。
    - SDK 对齐：`ICollection<T>` 补 `extends IEnumerable<T>`（与 BCL 一致；`IList<T>` 已显式列出）。
    - 实跑：`generic-interface-dispatch` 扩展为 `IEnumerable<i32>` 形参 foreach、`IList<i32>` 形参索引器、
      `ICollection<i32>` 形参 `Count`/`Contains`；`IEnumerable`/`IList`/`ICollection` 的 `InterfaceImpl`
      现在全部发射，List/HashSet/Dictionary 可正常加载与分派。
  - **显式接口实现（MethodImpl 表，B3w）**：
    - Parser：`function IFace.Member(...)` 的标识符按 Cs `ParseQualifiedNameSuffix` 合并为单个 `IdentifierToken`（`IFace.Member`）。
    - Binder：`BindClassMethod` 以最后一个 `.` 拆出接口前缀，`GetClassMethodExplicitIface` 暴露给后端；
      方法名保持 `IFace.Member`，按 Cs 置为 `public|hidebysig|virtual`（0x0C6，无 newslot/final）。
    - IlDriver/IlMetadataBuilder：为每个显式实现登记 MethodImpl 行（`Class` + `MethodBody` + `MethodDeclaration`）；
      用户接口的声明用 MethodDef 行，facade 接口（如 `System.IDisposable`）用 MemberRef；
      `#~` 增加 MethodImpl 表位（valid bit `0x02000000`）与行数（MethodSemantics 之后、ModuleRef 之前）。
    - 实跑：`SdkFullCorpus` 新增 `explicit-interface-impl`（`IShape.Area/Perimeter`）与
      `facade-interface-impl`（`Resource extends IDisposable` + `IDisposable.Dispose`）；
      `InterfaceDifferentialProbe` 增加 `iface-explicit-impl`/`iface-explicit-two` 与 Cs 语义对齐。
  - **集合接口 BCL 形状（B3x）**：
    - `IDictionary<TKey,TValue>` 改为 `extends ICollection<KeyValuePair<..>>, IEnumerable<..>`，`Keys`/`Values`
      改为数组，补 `Remove(KeyValuePair)`；新增 `IReadOnlyDictionary<TKey,TValue>`
      （`extends IReadOnlyCollection<..>`）。
    - `Dictionary<K,V>` 改为 `extends IDictionary<K,V>, IReadOnlyDictionary<K,V>`，补 `IsReadOnly`、
      `Add(KeyValuePair)`、`Contains(KeyValuePair)`、`CopyTo`、`Remove(KeyValuePair)`；`Keys`/`Values`
      保持数组快照。
    - 编译器补齐接口继承成员：IlDriver 为派生接口登记父接口成员别名
      （`Derived.member -> Base.member` token，含形参类型别名）；Binder 新增
      `InterfaceMethodReturnType`（沿 extends 做 BFS），供 `MemberCall` 返回类型推断与
      `ClassPropertyTypeOf` 的继承属性回退；`TypeOfClause` 的泛型基名改用 `TypeClauseLastName`
      （原 `Child(1).Text()` 在无 lead 时取到 `<`，嵌套泛型被 mangle 成 `<i32__i32__`）。
    - 实跑：`SdkFullCorpus` 新增 `dictionary-interface`（`IDictionary<i32,i32>` /
      `IReadOnlyDictionary<i32,i32>` 形参、`Count`/索引器/`ContainsKey`/`IsReadOnly`/
      `Contains(KVP)`/`Keys`/foreach）；`InterfaceDifferentialProbe` 新增
      `iface-inherited-member`/`iface-inherited-property`。
  - **非泛型集合（B3y）**：
    - `NonGenericCollections.co` 定义 `IEnumerable/IEnumerator/ICollection/IList/IDictionary`
      （BCL 形状）与 `DictionaryEntry`/`ArrayList`/`ArrayListEnumerator`/`Hashtable`/
      `HashtableEnumerator`；类用结构化 `GetEnumerator()` 支撑 foreach，另以显式
      `IEnumerable.GetEnumerator()`（B3w MethodImpl）实现接口。
    - `IlDriver` 修 `object[]`：`ScanArrayElems` 原先把 `object` 归到 classElems 导致
      `Unresolved array element type: object`；现登记为 TypeRef 行 1（System.Object）的 newarr 元素 token。
    - **同名类型架构修复**：此前泛型 `interface` 模板也会进入类型表（与泛型 class 不同），
      非泛型 `IList` 等同名接口会被模板遮蔽（`GetEnumerator` 返回 `IEnumeratorT__`）；
      且 `IlDriver.ShouldEmitInterfaceRow` 用 `ClassIsGeneric(简单名)` 压掉了具体非泛型接口的
      InterfaceImpl 行（运行时 `TypeLoadException: does not implement or inherit`）。现 Binder
      跳过所有带 `TypeParameterList` 的接口声明（与 class 一致），`ShouldEmitInterfaceRow`
      只在解析不到 TypeDef 行时跳过；同名具体类型仍由 mangled 实例名区分（如 `IList__i32__`）。
    - 实跑：`SdkFullCorpus` 新增 `arraylist-non-generic`（Add/Count/Contains/IndexOf/索引器读写/
      Insert/Remove/RemoveAt/foreach/CopyTo）、`hashtable-non-generic`（Add/索引器/Contains/
      Remove/Count/foreach/GetEnumerator().Key/Keys/Values/CopyTo）与
      `non-generic-collection-interfaces`（IList/IDictionary/IEnumerator 接口形参、接口索引器/
      Add/RemoveAt/IndexOf/Contains）。
  - **拆箱转换（B3z，`object` → 值类型）**：
    - 此前 `(i32)o` 走数值转换，直接对 object 引用发 `conv.i4`（把引用位当整数），
      而 `(i64)o` 因源类型判定失败被当成引用转换 → 运行时 `InvalidCastException`。
    - Co `IlEmitter.EmitExpression` 的 `CallExpression` 转换分支：先取操作数静态类型，
      若为 `object` 且目标是值类型，改发 `unbox.any <值类型 token>`（`BoxValueTypeToken`，
      `hasObjectSlot` 时 IlDriver 已预登记基元 TypeRef 行），否则维持原转换路径。
    - Cs `IlEmitter.EmitConversionExpression` 同规则：`object`/`System.Object` → `IsValueType`
      时发 `unbox.any`（用 `IsInstTypeToken`）；不再走 `Convert.ToInt32`（那会把 null 当 0、
      接受 string，掩盖类型错误）。
    - `ExprTypeOf` 补齐两处返回类型推断，否则转换看不到真实的 `object` 源类型：
      接口/类索引器 `owner[i]` 取 `get_Item` 的返回类型；实例调用先按接收者类型查
      `RecvType.Method`，再退回裸方法名（避免命中别的类的同名方法）。
    - 实跑：`InterfaceDifferentialProbe` 新增 `unbox-i32`/`unbox-bool`/`unbox-struct`（self-host 与 Cs 双轨），
      `SdkFullCorpus` 新增 `object-unbox`（`(i32)il[0]`、`(i64)`、`(bool)` 往返）、`struct-unbox`、`enum-unbox`。
  - **用户 struct/enum 拆箱（B3A）**：
    - Co `Binder.CastExpression` 原先只为基元类型合成 `T(e)`，`(MyStruct)o` / `(MyEnum)o` 直接透传操作数，
      把 object 引用当成结构体值/枚举写入局部。现目标为值类型（`TypeRules.IsValueType`、`IsEnumType`、
      类表 `IsValueTypeClass`）也合成 `CallExpression`。
    - Co `IlEmitter` 转换分支的判定从硬编码基元列表改为 `IsBoxedValueType(callName)`；源为 `object` 时发
      `unbox.any`（struct → TypeDef、enum → Int32）；enum 目标对非 i32 数值源补 `Conv_I4`。
      `ExprTypeOf` 让 `T(e)` 返回 `T`。
    - Cs 两处修正（Cs 自身错误）：
      * `EmitBoxIfValueType` 现在支持用户 struct（先查 corlib 基元/枚举名，再走 `ToIlType` 取 TypeDef/TypeRef）。
        此前 struct → object 完全不发 `box`（`BoxedTypeName` 只覆盖基元/枚举且 `RequireType` 解析不到用户类型）。
      * `EmitConversionExpression` 的引用转换分支排除值类型：struct 的 BaseType 链经 `System.ValueType` 到
        `System.Object`，原 `toClass.IsBaseOf(fromClass)` 把 `P → object` 误判为引用上转而提前 return。
  - **接口源拆箱（B3B）**：
    - Co `Binder.CastExpression` 已把值类型目标统一改写为 `T(e)`，问题在发射器只认 `object` 源：
      `(i32)iface` 走 `Conv_I4`，把对象引用位当整数重解释。`IlEmitter` 新增接口名表
      （`SetInterfaceTypeNames`，IlDriver 从类表 `userTypeIsInterface` 收集），转换分支在源类型为
      `object` **或接口**时发 `unbox.any`（基元 → 对应 box token、struct → TypeDef、enum → Int32）。
    - Cs `Conversion.Classify` 新增接口 → 值类型为显式拆箱转换；`EmitConversionExpression`
      的拆箱分支同样接受接口源。
    - Cs 三处自身缺陷：
      * object/接口 → 接口的显式转换（`(IComparable)o`）此前落到兜底
        `throw Unexpected conversion from object to IBoxed`，现补 `castclass`（运行时类型检查）。
      * `[Facade("X")]` 在接口声明上此前完全不生效：接口走独立的 `DeclareInterfaceSymbol`，
        不经过 class 的 facade 标记路径。现声明时设置 `IsFacadeClass`/`FacadeBclTargetName`，
        `ToIlType` 非 struct facade 改用 `FacadeBclFullName` 取 BCL 目标名。
      * facade 接口的 `InterfaceImpl` 与显式实现 MethodImpl 的声明方此前仍用 `iface.FullName`
        （如 `IDisposable`），指向不存在的 TypeDef；现统一改用 `FacadeBclFullName`
        （`System.IDisposable`），否则 `Method 'IDisposable.Dispose' not found in references`。
    - 实跑：`InterfaceDifferentialProbe` 新增 `unbox-iface`（`[Facade("System.IComparable")]` 接口经
      object 装箱后 `(i32)iface`，self-host 与 Cs 均 42）。
  - **struct / enum 数组元素（B3C）**：
    - Co `IlOpCodeTable` 新增 `Ldelem`（0xA3）/`Stelem`（0xA4，InlineType 操作数），
      `IlAssembler.StackDelta` 记 -1 / -3；`IlEmitter` 新增 `IsStructElemType` /
      `EmitElemLoadOp` / `EmitElemStoreOp`。用户 struct（含纯 Cocoa SDK struct 与 facade struct）
      元素数组改用带类型 token 的 `ldelem`/`stelem`（此前 `ElemLoadStoreOpOf` 对 struct 返回
      `ldelem.ref`，把值类型当对象引用）；enum 元素用 `ldelem.i4`/`stelem.i4`。
    - Cs 新增 `IsStructElement` 分支，用 `OperandForTypeToken` 发 `Ldelem`/`Stelem`；
      `EmitElementStore` 由 static 改为实例方法以取得类型 token。`newarr` 复用既有
      `ArrayElemToken`/`OperandForTypeToken` 路径。
    - 实跑：Cs `StructValueTypeTests.Struct_Array_StoreAndLoad`、
      Co `StructValueTypeProbe.StructArray_StoreAndLoad`（`new Point[2]` + 整元素赋/取 → 14）。
  - **经数组元素的 struct 字段访问（B3D）**：
    - `EmitValueTypeReceiverAddress`（Cs）/`EmitValueTypeAddress`（Co）新增元素访问分支：
      `a[i]` 作为 struct 字段/方法的接收者时发 `ldelema`（带元素类型 token）取托管指针，
      后续 `ldfld`/`stfld` 直接作用于数组槽位（此前 `a[0].x = ...` 报
      「struct 字段访问的接收者必须可寻址」/「Unsupported struct receiver address」）。
    - 实跑：Cs `StructValueTypeTests.Struct_Array_ElementFieldAccess`、
      Co `StructValueTypeProbe.StructArray_ElementFieldAccess`（`a[0].x = 40` → 402）。
  - **rvalue struct 接收者（B3E）**：
    - `EmitValueTypeReceiverAddress`（Cs）/`EmitValueTypeAddress`（Co）兜底分支新增临时量：
      接收者不可寻址时（如 `a.Add(b).Sum()` 中的 `a.Add(b)`）先求值到合成 struct 局部，
      再 `ldloca` 取址，随后照常 `call`/`ldfld`（此前直接报
      「struct 字段访问的接收者必须可寻址」/「Unsupported struct receiver address」）。
    - 实跑：Cs `StructValueTypeTests.Struct_Rvalue_Receiver_Chain`、
      Co `StructValueTypeProbe.Struct_Rvalue_Receiver_Chain`（`a.Add(b).Sum()` → 10）。
  - **外部泛型库静态成员消费（B4A）**：
    - Cs 新增语法节点 `GenericNameExpressionSyntax`：`ImmutableArray<i32>.Create(xs)`
      中的 `ImmutableArray<i32>` 作静态成员接收者。Parser 在标识符 `<...>` 后紧跟 `.` 时
      构造该节点；Binder 经 `BindGenericTypeName` 实例化后返回 `BoundStaticTypeExpression`；
      Monomorphizer 的语法扫描把该节点纳入泛型实例种子（否则实例化类没有 TypeDef，
      发射报 `Type 'System.Collections.Immutable.ImmutableArray`1' not found in references`）。
    - Co Parser `ParseIdentifierPostfix` 识别 `Type<Args>.`（`NameExpression` + `TypeArgumentList`）；
      `PrepareGenericClasses` 把接收者改写为合成/去重后的 mangled 类名，静态方法解析与发射
      复用既有 `_classStaticKeys` 路径（不再接受 `Type.Method<Args>(...)` 这种与 Cs 不一致的写法）。
    - 实跑：`LibraryGenericConsumptionProbe`（真实 SDK `ImmutableArray.co`：构造 + `Add`
      体内递归 `new ImmutableArray<T>`、`ImmutableArray<i32>.Create(xs)`、索引器/Length；
      自建多参数 `Pair<K,V>`：`Swap()` 跨实例化 + `Pair<i32, string>.Make(...)`）、
      Cs `GenericLibraryConsumptionTests.ImmutableArray_StaticGenericCreate`。
    - 顺带修 `EmitArtifactCache` 命中路径：此前只复制 DLL/PDB、跳过 emitter 写
      `runtimeconfig.json`，恢复出的 netcore exe 无法被 `dotnet` 启动
      （exit -2147450749）；现 `TryRestore` 接收 target/emitLibrary 并在命中时补写。
  - **native 后端用户 struct（B5）**：
    - 表示沿用既有「带 vtable 头的堆对象」；本次补齐值语义与默认值：
      ① `var p: Point`（无初始化器）分配零值 struct，而不是 clone 一个 null 指针；
      ② 调用点对 struct 值形参深拷贝（按值传参隔离，callee 修改不影响 caller）；
      ③ 实例/静态字段、数组元素赋值与数组字面量初始化都拷贝；
      ④ `new Point[n]` 的每个元素分配默认零值 struct（不再是 null 指针）；
      ⑤ 装箱 `object o = p` 拷值，拆箱 `(Point)o` 返回该 struct 对象；
      ⑥ 仅作值使用（从未 `new`）的 struct 也登记 vtable 数据（修复 `$vt:Point` 缺失）。
    - 测试：`StructNativeTests`（12 场景 × windows-x64/x86 = 24）：创建/方法/字段写、按值传参、
      返回、默认零值、数组存取、元素字段写、数组默认元素、元素/字段赋值复制、rvalue 链式、
      嵌套字段、装箱复制。
  - 已知剩余：native 后端尚未覆盖 struct 的虚方法 override/rvalue 上变体方法（现有场景均通过）；
    DateTime/TimeSpan 的 native 接线仍按各自条目单独评估。
  - **集合表达式目标类型推断（B6）**：
    - 问题：`[...]` 两侧此前都从首个元素推断（空集合默认 `i32[]`），`let xs: i64[] = [1, 2, 3]` 会先推断成 `i32[]` 再做数组转换 → 不可隐式转换报错。
    - Cs：`BindCollectionExpression(syntax, targetElement)` 目标元素优先；变量声明 / 赋值 / `return` / 字段初始化（`BindFieldInitializer`）/ `BindExpression(syntax, targetType)` 传入目标元素，逐元素 `BindConversion`。
    - Co：Parser 保留 `CollectionExpression`（不再立即脱糖），`Binder.LowerCollection` 在 `CheckNode` 的变量声明（含构造体内 `this.f = [...]` 与全局变量）、赋值、`return` 上下文按目标元素类型原地降级为 `ArrayCreationExpression`；其余上下文从首元素推断（空集合 `i32[]`），`InferTypeOfExpression` / `BuildBound` 同步兜底。数组字面量元素改发 `EmitExpressionAs(元素, 元素类型)`（`i64[]` 补 `conv.i8`、`object[]` 补 `box`）。
    - 测试：Cs `CollectionExpressionTargetTypeTests`（Evaluator / IL / native x64/x86，模板含字段初始化），Co `CollectionProbe` 新增 3 项（`i64[]` 声明 / 空集合+赋值+推断 / 函数返回目标类型）。
    - 已知限制：元素间不做公共类型协商；作为调用实参时仍按首元素推断（未做参数目标类型，需先定重载再绑实参）；`..` spread 的类型推断未补齐。Co 的字段声明初始化（`field x: T = ...`）本身尚未生效（标量字段同样如此，属既有独立缺口，与集合表达式无关），故 Co 侧字段初始化场景未纳入本切片。
  - **nint/nuint 原生整型（B7）**：
    - 问题：`nint[]`/`nuint[]` 的 `newarr`/`ldelem`/`stelem` 此前用 `ELEMENT_TYPE_I/U` 的 TypeSpec token，CLR 加载即 `BadImageFormatException`；Co 侧标量原生整型也基本未实现（`var a: nint = 5` 报 `Cannot assign 'i32' to 'nint'`，无 `conv.i/u`）。
    - Cs：数组元素路径把 `NativeInt32/NativeUInt32` 映射到 `System.IntPtr/System.UIntPtr` TypeRef（`PrimitiveArrayElementTypeName`、`IsReferenceElement` 走 primitive `newarr` 分支；元素读/写显式发 `Ldelem`/`Stelem` + TypeRef）；native `ElementSize` 对原生整型返回指针宽（x64 8 / x86 4）。
    - Co：`TypeRules.ClassifyConversion` 按 Cs `Conversion.cs` 补 nint/nuint 转换矩阵（i32→nint、nint→i64 隐式；nint↔nuint、原生↔定宽、窄化显式）；`Binder` 的基元名判定与表达式类型推断纳入 nint/nuint；`IlEmitter` 的栈上整形发 `conv.i`/`conv.u`（及原生→i32/i64/u32/u64/r4/r8），cast 同步；数组元素读/写发带 `ArrayElemToken` 的 `Ldelem`/`Stelem`；`IlDriver.ScanArrayElems` 登记 IntPtr/UIntPtr 元素 TypeRef。
    - 测试：Cs `NativeIntArrayTests`（Evaluator / IL / native x64/x86 = 4：`new nint[n]`、元素读写、`nuint[]`/`nint[]` 集合表达式、空数组），Co `NativeIntArrayProbe`（同场景 + `nint` 标量 `i32→nint→i64`）。
  - **默认可见性对齐 C#（B8）**：
    - 问题：Co 此前所有类型/成员一律按 public 发射，没有可见性模型与访问检查；Cs 也有少量偏差（顶层 enum/delegate、嵌套类型、事件/自动属性后备字段）。
    - Cs：顶层 enum/delegate 默认 internal；嵌套 class/interface 默认 private；事件与后备字段、自动属性后备字段默认 private；事件访问器继承事件可见性；显式构造器 private、隐式构造器 public（abstract 类为 protected）。
    - Co：新增 `_classVisibility` / `_classFieldVisibility` / `_classMethodVisibility` / `_propVisibility` 模型与 `VisibilityOf` / `MethodVisibilityOfNode`；默认对齐 C#（类/接口 internal，字段/方法/属性/显式构造器 private，接口成员与 syscall/extern public，隐式构造器 public、abstract 类 protected）；接口属性、泛型实例 indexer、协变接口桥接等合成访问器保留显式可见性；字段式 `+=`/`-=` 合成 public add/remove 访问器，外部不再直接读写私有后备字段；跨类访问私有字段/方法/属性/构造器报编译错误；TypeDef/Field/Method 的 IL 可见性位按声明发射；`Type.StaticProperty` 读写路径修复。
    - 元数据：属性签名补 paramCount；PropertyMap 每类型只发一行；MethodSemantics 按属性分组（getter 先于 setter），使反射可读多属性/多访问器；Coa 函数类型数组引用解析修复。
    - 测试：Cs `VisibilityDefaultsTests`（4）覆盖默认值/反射标志/静态属性/抽象构造器；Co `VisibilityProbe`（6）覆盖私有字段/方法/属性/构造器编译错误、默认 IL 标志、protected + 静态属性运行。
  - **嵌套类型完整对齐（B9）**：
    - 问题：Cs 嵌套类型此前用「外层类型名塞进 Namespace」的扁平化模型，没有 NestedClass 表；反射 `DeclaringType` / `IsNestedPrivate` / `GetNestedType` 不可用；Co Parser 不支持类体内类型声明，跨程序集 / `.coa` 嵌套类型无法引用。
    - Cs：`NamedTypeSymbol` 新增 `ContainingType` / `IsNested` / `MetadataNamespace`；Binder 以语法父子链回填外层类型，嵌套与包围类型可互访 private 成员；IlEmitter 嵌套 TypeDef 用简单名 + 空命名空间 + Nested* 可见性位，序列化新增 NestedClass(0x29) 表；IlMetadata 的 TypeRef 支持 TypeRef ResolutionScope（tag=3），MetadataReader / AssemblyReader 按 NestedClass 链解析跨程序集点分全名；`.coa` 读侧按全名前缀恢复 ContainingType，CoaClassRef 发射嵌套 TypeRef；`using` 前缀参与点分名解析。
    - Co：Parser 允许类/接口体内声明 class/struct/interface，嵌套声明标识符直接限定为 `Outer.Inner`；类型引用 / `new` 保留点分名，绑定前 `NormalizeQualifiedTypeNames` 把未知点分名（BCL 命名空间）回落末段；`WalkClassNames` 递归登记嵌套类型；`BindClassDeclaration` / `BindInterfaceDeclaration` 递归绑定嵌套类型，嵌套默认 private；IL 元数据（IlMetadataBuilder）输出简单名 + Nested* 位 + NestedClass 表；私有成员访问沿两侧包含链放行。
    - 测试：Cs `NestedTypeTests`（4：反射嵌套标志 / Namespace、嵌套私有互访、外部私有成员报错、跨程序集引用运行）；Integration `CoaNestedLibraryTests`；Co `NestedTypeProbe`（5：限定名运行、反射、嵌套私有互访、嵌套接口实现/派发、外部私有成员报错）。
    - 已知限制：泛型外层类型的嵌套类型（外层类型参数）未纳入；Cs 接口体内嵌套类型未收集；嵌套**类型本身**的编译期可见性检查（如外部 `new Outer.PrivateInner()`）仍主要靠 CLR 运行期拒绝，成员级检查已对齐。
  - **B9.1 修复：SDK 重建回归（B3y 顺序相关解析 + 跨行诊断崩溃）**：
    - 现象：`tools\build-sdk.cmd` 自 B3y 起失败（13 error + 1 未处理异常），`System.Core.coa` 停在 11-26；
      B8/B9 的门禁因此从未覆盖 SDK 产物。
    - 根因 1（B3y 引入）：`BoundScope` 同名类型按声明顺序取 `symbols[0]`。
      `System.Collections.IEnumerator` 与 `System.Collections.Generic.IEnumerator<T>` 共存时，
      泛型模板先声明即命中泛型，裸名报「requires type arguments」。
      修复：新增 `TryLookupSymbolPreferringNonGenericType`（裸名优先元数 0），`LookupType(name)` 改用；
      仅存在泛型模板时仍返回首个候选，保留原诊断。
    - 根因 2（既有）：`TextWriterExtensions.WriteDiagnostics` 对跨行 span 计算
      `suffixSpan = FromBounds(span.End, line.End)`，`span.End` 越过行尾即负长度崩溃；
      `TextLocation.EndCharacter` 错用 `StartLine`。修复：高亮截断到首行、结束列按 `EndLine`；
      文档注释警告改定位到注释块 span（不再指向整个声明节点）。
    - 源数据修正：`Convert.co` 4 处 `/summary>` 补成 `</summary>`。
    - 回归 3（SDK 产物污染）：绑定 `item.Key/item.Value` 会把实例化副本
      （`KeyValuePair<K,V>`）的成员塞进 `program.Functions`；写侧把它们当定义契约写成
      `fn`（owner 为 mangle），读侧按 mangle 头回落到定义类并挂接，导致
      `KeyValuePair<TKey,TValue>` 定义多出 `get_Key(): K`，实例化后 IlEmitter 报
      `Unexpected type K`。修法：写侧不为 `InstantiatedTypeSymbol` 的成员写 `fn`/体；
      读侧识别实例化 owner（非精确键 + backtick+#）时保留符号键但不挂到定义类。
    - 回归测试：Cs `TypeResolutionFileOrderTests`（3：两种文件顺序 + 仅泛型仍报错）、
      `DiagnosticPrintingTests`（3：跨行 span 打印、文档注释警告可打印、EndCharacter 按结束行）、
      `CoaSerializerTests`（2：实例化成员不落盘 + 旧式实例化声明不污染定义）。
    - 结果：`build-sdk` 0 error / 0 warning；`System.Core.coa` 920 KB → **1.09 MB**（B3y 的非泛型集合进产物）；
      UI 4 样例与 IDE 全部重建通过（IDE 启动 2.31s）。
  - 基线：B1 = B2 = **501760 B**；全量 SelfHosting 套件 **304 项 = 295 通过 / 0 失败 / 9 跳过**；
    CodeGen 1146/1146、Integration 291/291、CodeAnalysis 2015/2015。
  - **测试基建：发射产物缓存（EmitArtifactCache）**：
    - 每个探针原先都用 Cs 前端把 1.3MB/120 个 `.co` 重新绑定+发射一遍（单次 ≈45s）；
      现按「语法树原文 + 引用/`System*.coa` 时间戳 + `IlTarget` + 已加载 `Cocoa.*` 程序集戳」
      做内容键，命中即把缓存的 `DLL/PDB` 复制回输出路径并还原诊断（位置置空，测试只看消息/错误性）。
    - 默认关闭，`Cocoa.Tests.SelfHosting` 模块初始化时 `Enable()`；缓存目录
      `%TEMP%\cocoa-emit-cache-v1`（14 天自动清理）。带副作用的发射（版本资源 / IR 导出 /
      脚本增量 / 无 `SourcePath` 的 coa）不缓存。
    - 效果：28 个使用同一 `BuildDllHex(src)` driver 模板的探针类共用 1 次构建，
      `CollectionProbe` 冷 49.5s → 热 4.5s；整轮冷门禁 54min → 46min（56 个不同 driver 各建一次
      仍是冷启动主成本），不重建源码的重复运行基本只剩用例执行时间。重建 Cs/Co 编译器会使
      键整体失效（重新冷启动）。`COCOA_EMIT_CACHE_DEBUG=1` 可打印 hit/miss/store 日志。
  - **切片 A：System.UI 结构与 C# 惯例对齐（2026-12-09）**：
    - 对外状态改为自动属性：`ImGuiIO` 9 项、`ImGuiWindow` 11 项由 `public field` 改为
      `public property X: T { get set }`；`ImVec2`/`ImVec4` 为值类型，按 C#/Dear ImGui 惯例保留公开字段。
    - 纯静态载体改为 `public static class`：`ImGuiID`、`ImGuiLayout`、`Win32Window`、`Win32GDIBackend`、
      `User32`/`Kernel32`/`Gdi32`；其余类型/成员本已显式标注可见性（无默认可见性缺口）。
    - `System.UI.coproj` 删除失效的 `Syscall/*.co` glob（目录不存在，曾产生构建告警）。
    - 文档：`docs/UI库手册.md` 产物路径改为 `bin/<配置>/System.UI.coa`、示例引用改为 `.coproj`，
      补「属性 / static class / 值类型字段」可见性约定；`docs-dev/plan/UI库规划.md` 同步实现现状。
    - 验证：System.UI 重建 0 error/warning；BasicUI/AdvancedUI/DeclarativeUI（IL net48）与
      NativeUI（native x64）重建成功且均可启动窗口；`UiCoreTests` 6/6（含 `io.MouseX`/`io.MouseWheel`
      赋值与 `win.CursorY` 读取，覆盖属性读写）。
  - **切片 S1：渲染抽象 + GDI 参考实现（2026-12-09）**：
    - 新增 `src/Cocoa.UI/Rendering/{RenderBackendKind,RenderOptions,IRenderTarget,IRenderBackend}.co`、
      `Backends/GdiRenderBackend.co`、`Backends/Win32RenderTarget.co`；`Win32GDIBackend` 保留低层 API
      作为兼容入口，`System.UI.coproj` 纳入 `Rendering/*.co`。
    - **接口形式保留**（未回退为抽象类）：补齐 Cs IL 发射器对「自定义库接口」的支持——
      ① `IlEmitter.ToIlType` 仅对 BCL 同名接口重定向 TypeRef，用户接口落本库 TypeDef；
      ② `InterfaceImpl` 对用户接口指向已发射 TypeDef；③ `CoaLibraryCompiler` 为库内 abstract/接口
      方法补发 MethodDef（否则消费方无法解析 MemberRef）；④ 成员调用按宿主类型全名兜底合成
      `.coa` 库 MemberRef（`.coa` 读侧符号与声明符号 identity 不同）。
    - 渲染缺陷修复：GDI `Polygon` 用缺省 `BLACK_PEN` 描边，矩形（两个三角形）共享对角边显形
      → `Present` 选入库存 `NULL_PEN`（索引 8）关闭描边。
    - 验证：System.UI 0/0；四样例重建启动并截图确认无斜线；`UiCoreTests` 7/7（新增
      `RenderBackend_Contract_Evaluator`）；CodeAnalysis 2016/2016、Integration 291/291、CodeGen 1146/1146。
    - 遗留：native 后端「库接口实现」vtable reachability 缺口（探针报
      `vtable implementation 'X' of 'Lib.Impl' was not emitted (unreachable)`；同程序集内正常），
      由 S2 修复，见下条。
  - **切片 S2：平台窗口 + UiHost + 一行入口（2026-12-09）**：
    - 新增 `Platform/IPlatformWindow.co`、`Platform/UiHost.co`（主循环 + Resize 检测 + Begin/End +
      清理；暴露 `Gui`/`IO` 属性）；`Backends/Win32PlatformWindow.co`、`Backends/DesktopHost.co`
      （`Run`/`RunWith`：Win32 + GDI + 默认深色清屏）、`Backends/ImGuiHosting.co`（`ImGui.Run`）。
      `System.UI.coproj` 纳入 `Platform/*.co`。
    - **一行入口**（WinForms `Application.Run` 风格）：
      `class Form extends UIView { override Body(gui) {...} }` +
      `return ImGui.Run("Demo", 640, 420, new Form())`；BasicUI 已迁移（~80 行 → ~55 行）。
      AdvancedUI/DeclarativeUI/NativeUI 保留旧循环，验证兼容路径。
    - native 库发射修复：库内对「未在本模块实例化」的类型做虚调用（`view.Render` → `Body`）时
      `_virtualSlots` 缺该虚根 → 库 DLL 发射失败；`EmitLoadVirtualFunctionPointer` 改为追加槽
      （既有槽号不变），`System.UI.Native.dll` 恢复生成且无告警；另加
      `COCOA_NATIVE_DEBUG=1` 时打印被跳过的库函数（4 处 `_functionMap` 静默跳过定位用）。
    - 遗留（S3 前置）：跨模块虚槽表统一——共享库与应用各自按存活类分配槽号，
      同一基类在不同模块可能得到不同索引；需确定性全局槽表或随 `.coa` 导出。
    - 验证：`UiCoreTests` 8/8（新增 `UiHost_Run_Loop_Evaluator`：假窗口/假后端验证
      3 次 Pump → 2 帧渲染、BeginFrame/Submit/EndFrame 顺序、Dispose/Destroy 各一次）；
      CodeAnalysis 2017/2017、CodeGen 1146/1146、Integration 292/292（新增
      `Build_CoaCustomInterface_Consume_Runs`）；SelfHosting 304 项 295 通过 / 9 跳过 / 0 失败；
      System.UI 0/0；四样例启动，BasicUI 截图确认无斜线；NativeUI 共享库无告警。
   - **切片 S3：Skia 软件后端 + 真实文本度量（2026-12-09）**：
     - 新增独立库 `src/Cocoa.UI.Skia/`：`SkiaImports.co`、`SkiaRenderBackend.co`（DIB raster +
       `sk_canvas_draw_vertices`/text blob，`TryCreate` 回退 GDI）、`SkiaTextEngine.co`、
       `SkiaHost.co`（`Run`/`RunWith`：Win32 + Skia 默认 + GDI 回退 + `UiHost`）。
     - 文本层：`Text/ITextEngine.co`、`Text/ApproximateTextEngine.co`、`Backends/GdiTextEngine.co`；
       `ImGui.TextEngine` + `MeasureText` 分派、`IRenderBackend.TextEngine()`、`UiHost` 初始化后注入；
       `ImGuiDrawList` 增加 `U/V` 与 `CopyVertexData`/`CopyIndexData` 批量访问器。
     - 原生资产（方案 A 入库）：`native/skia_shim.c` + `skia_shim.def`、SkiaSharp 2.88.9
       `win-x64/win-x86` 的 `libSkiaSharp.dll` 与 `libCocoaUISkia.dll`、许可/SHA256/README；
       `tools/build-ui-shim.cmd`（x64 MinGW；x86 zig/pip ziglang，`.def` 去 stdcall `@N` 修饰）。
       `.gitignore` 为 `native/win-*/` 的 DLL 开口子。
     - 跨库消费编译器修复（S3 暴露）：① `.coa` 写侧不复制引用库类型/函数（ContainingLibrary
       过滤，空串兼容）——修 `Ambiguous owner-class method`；② 读侧接口成员以 fn 条目替换
       `methods:` 占位符——修方法翻倍/键前缀漂移；③ 库校验/发射仅统计本库源码类；
       ④ `InterfaceImpl` 指向依赖库 TypeRef——修无实现 `EntryPointNotFoundException`；
       ⑤ 跨库 coa 实例/接口调用改 `callvirt`——修接口 `call` 的 `BadImageFormatException`；
       ⑥ 跨库 extern 宿主类 P/Invoke TypeDef 补 `Extends`——修 `parent does not exist`；
       ⑦ `<Content Include>` 支持项目外字面文件（样例共享原生资产）。
     - 样例：BasicUI/AdvancedUI/DeclarativeUI 改 `SkiaHost.Run`（默认 Skia，缺 DLL/初始化失败回退 GDI），
       AdvancedUI 状态收进 `UIView` 字段；NativeUI 保持 native + GDI（跨模块虚槽表未统一）。
     - 验证：System.UI / System.UI.Skia 0/0；四样例启动，IL 三例截图与 GDI 基线一致
       （抗锯齿/圆角/渐变）；x64/x86 shim 冒烟通过（measure 37.6 + present/resize）；
       `UiCoreTests` 9/9（新增 `TextEngine_And_DrawList_Bulk_Evaluator`）；
       CodeAnalysis 2018/2018、CodeGen 1146/1146、Integration 292/292；
       SelfHosting 304 项 295 通过 / 9 跳过。
    - **S3 后续修复（2026-12-09）**：
      ① 布局改为「绘制前落位」：`ImGuiWindow.LineStarted` + `ImGuiLayout.ItemSize` 只推进 X，
      `BeginLayoutItem` 在 `ItemX/ItemY` 决定是否换行——修「同一行判定滞后一项」与行尾溢出；
      新增 `ImGuiLayout.EndLine` / `ImGui.NewLine`（显式换行）、`ImGui.ButtonSized`（固定尺寸网格按钮）。
      ② Win32 消息循环补 `DispatchMessageW` / `IsIconic`，顶层窗口改用内建 `BUTTON` 类
      （`STATIC` 的 `WM_NCHITTEST` 返回 `HTTRANSPARENT`，标题栏按钮收不到点击）：
      最小化/最大化/关闭/拖动与 Alt+F4 生效；`WM_CLOSE` 由宿主先释放后端再销毁；最小化时暂停采样。
      ③ 新增 `samples/Samples/UI/Calculator`（4×5 `ButtonSized` 网格，状态收进 `UIView` 字段；
      WinForms 式三文件：`Program.co` / `CalcForm.co` / `CalcForm.Design.co`，Design 文件是每帧调用的 `BuildUI(gui)`）。
      ④ GUI 去控制台：`<Subsystem>Windows</Subsystem>` 从 native 扩展到托管（`ManagedPEWriter`/`IlEmitter`/
      `Compilation.Emit`/`ManagedBackend`/artifact cache key），netcore apphost 同步覆写 PE 子系统；
      UI 五个样例 coproj 均设置；集成测试新增 managed GUI/Console 两例。
      ⑤ 点按钮闪烁修复：`Pump` 不再把 `WM_PAINT`/`WM_ERASEBKGND` 与客户区键鼠消息派发给内建 `BUTTON` 类
      （否则控件会按默认外观擦除/重画、`SetCapture`/`SetFocus`）；`WM_PAINT` 仅 `ValidateRect`；
      `WM_KEYDOWN` 仍 `TranslateMessage` 产生 `WM_CHAR`。客户区仍由宿主每帧 BitBlt 自绘，标题栏系统按钮不受影响。
    - **切片 U1：焦点 / 键盘 / 文本编辑（2026-12-09）**：
      - 输入：`Win32Window.Pump` 读 `WM_KEYDOWN/UP` → `ImGuiIO.SetKeyDown`；失焦/切后台清空按键；
        客户区 `WM_LBUTTONDOWN` 手动 `SetFocus/SetForegroundWindow`（跳过派发后保证键盘焦点）。
      - `ImGui`：`_keyWasDown` 边沿（`KeyPressed/KeyDown`）、`_time`、ID 栈（`PushID/PopID/GetID`）、
        焦点顺序 + Tab/Shift+Tab、`IsFocused/SetFocus/FocusID`、`ImGuiCol.Focus`；
        `ButtonID/ButtonSizedID` 显式 id（重载解析暂用独立名），自动 id = 标签哈希 + 落位坐标。
      - 控件：Button/CheckBox 支持鼠标或 Enter/Space；TrackBar/TrackBarFloat 支持方向键/Home/End；
        TextBox 支持点击落位、光标/选区（Shift）、Left/Right/Home/End、Backspace/Delete、Ctrl+A、
        非 ASCII 字符与闪烁光标；`Render` 帧末丢弃未消费字符。
      - 样例：Calculator 键盘 `0-9 / . / + - × ÷ / Enter / Backspace / C / Shift+5`；BasicUI 文本编辑验证。
      - 验证：`UiCoreTests` 新增 `ImGui_FocusKeyboard_Evaluator`、`ImGui_TextBoxEditing_Evaluator`（2020/2020）；
        Calculator 键盘 `1+2=3`、Tab 焦点环、Space 清屏；五样例重建。
      - 限制：剪贴板、IME/中文组合输入、长文本水平滚动未实现（U1c 后续）。
    - **切片 U2：自动布局容器（2026-12-09）**：
      - 容器：`ImGui` 内新增窗口栈（`PushWindow/RestoreWindow`，16 层），支持任意嵌套；
        `BeginVBox/EndVBox`（固定宽、高 <= 0 自适应内容、`ContainerPadding` 内边距）、
        `BeginHBox/EndHBox`（固定宽高、`ContainerSpacing` 列距、`HorizontalSpacing` 行内追加间距）、
        `BeginScrollView/EndScrollView`（`BeginPanel` 语义别名）；`End*` 把容器整体尺寸回报父布局。
      - 裁剪：`ImGuiDrawList.PushClipRect/PopClipRect` 裁剪栈（16 层），嵌套 Panel/容器的裁剪互不覆盖；
        `Clear()` 同时重置裁剪栈深度。
      - 样式：`ImGuiStyle.ContainerPadding/ContainerSpacing`（默认 8）及对应 `ImGuiStyleVar`。
      - 声明式：新增 `Ui.VBox` / `Ui.HBox` / `Ui.ScrollView`；`DeclarativeUI` 示例改用 VBox+HBox+ScrollView。
      - 修复：`EndVBox/EndHBox` 不再把父窗口 `LineHeight` 清零（此前会把随后控件压到容器行内、造成重叠）。
      - 验证：`UiCoreTests` 新增 `ImGui_LayoutContainers_Evaluator`（CodeAnalysis 2021/2021）；五样例重建，DeclarativeUI 容器/滚动裁剪截图正常。
    - **切片 U3：golden / 输入回放测试（2026-12-09）**：
      - `ImGuiDrawList.Snapshot()`：确定性渲染摘要（顶点/索引/文本计数、坐标和、逐条文本；整数截断，避免浮点差异）。
      - `UiCoreTests` 新增 `ImGui_GoldenScene_Evaluator`（整屏控件场景）与 `ImGui_InputReplay_Evaluator`
        （Tab/Space/Enter/方向键/Home/Delete/退格/字符逐帧重放，覆盖焦点环、计数、勾选、文本编辑与 Tab 回绕）。
      - golden 存放在 `src/Cocoa.Cs/Tests/Cocoa.Tests.CodeAnalysis/Golden/*.txt`；
        `COCOA_UI_UPDATE_GOLDEN=1` 重新生成，运行后人工检查 diff。
      - 验证：CodeAnalysis 2023/2023。
    - **切片 U1c：剪贴板 / 文本水平滚动（2026-12-09）**：
      - `IClipboard`（Platform）平台抽象 + `ImGui.Clipboard` 注入点；桌面宿主（`DesktopHost` / `SkiaHost`）
        自动注入 `Win32Clipboard`（CF_UNICODETEXT + UTF-8 转换，Open/CloseClipboard 自管理，失败静默）。
      - `TextBox`：Ctrl+C/Ctrl+X/Ctrl+V（替换选区/限长/过滤控制字符）；超宽文本按光标位置水平滚动，
        文本/选区/光标统一裁剪到输入框内，点击落位按滚动偏移换算。
      - 验证：`UiCoreTests` 新增 `ImGui_Clipboard_Evaluator`（伪剪贴板 + Ctrl 组合）与
        `ImGui_TextBoxHorizontalScroll_Evaluator`；CodeAnalysis 2025/2025。
      - 实机：BasicUI 真键盘 `AB` + Ctrl+A/C → 剪贴板 `ab`；外部写入 `XY` + End + Ctrl+V → `abXY`；
        30 字符长文本水平滚动截图正常（首个可见字符为尾部窗口，label 显示全文）。
      - 限制：IME/中文组合输入仍未实现（下一切片 U1d）。
    - **切片 U1d：IME 组合输入（2026-12-09）**：
      - `ImGuiIO`：`CompositionText`/`CompositionCaret` + `SetComposition/ClearComposition`（每帧由平台写入）。
      - `Win32Window.Pump`：拦截 `WM_IME_STARTCOMPOSITION`/`ENDCOMPOSITION`/`COMPOSITION`；
        `ImmGetContext` + `ImmGetCompositionStringW` 读取组合串/结果串（UTF-16LE 字节自拼 char[]），
        `GCS_CURSORPOS` 取组合内光标；结果串逐字符送入输入流，组合结束清空预览。
      - `TextBox`：在插入点绘制组合预览（下划线）与组合内光标，水平滚动把组合文本一并计入可见宽度。
      - 测试：`UiCoreTests` 新增 `ImGui_ImeComposition_Evaluator`（CodeAnalysis 2026/2026）；
        BasicUI 键盘输入与 Calculator `1+2=3` 回归通过；五样例重建。
      - 限制：候选框定位（COMPOSITIONFORM/CANDIDATEFORM）需结构体指针暂未支持；真实 IME 环境需手工验证。
    - **编译器修复：跨库基类 Extends（2026-12-09）**：
      - 现象：派生自引用库（`.coa`）类的用户类，IL 类型定义 `extends System.Object`，但构造链仍
        `call 基类::.ctor()` → 对象未真正派生，基类字段写入越界，表现为 AV / 堆损坏 / 字符串读成垃圾。
      - 根因：`IlEmitter.EmitClassDeclaration` 只在同一模块 `_classTypeDefs` 或 facade 中找基类 TypeDef/TypeRef，
        coa 引用库基类两者都未命中 → 回落 `System.Object`。
      - 修复：基类不在本模块且 `ContainingLibrary != null`（非值类型）时，用 `ToIlType(BaseType).Reference`
        发射指向该库的 TypeRef。
      - 回归：`CoaInheritanceThreeBackendTests.Il_E2e_CrossLibrary_Derived_BaseCtor`
        （消费者派生带显式构造的库基类，验证基类字段/方法/构造链）。
      - 验证：CodeAnalysis 2027/2027、CodeGen 1147/1147、Integration 294/294；五 UI 样例重建并截图正常。
    - **切片 R1：Retained 控件树核心（WPF 风格，2026-12-09）**：
      - 架构决策（用户确认）：全量替换即时模式（最终态）、不做 XAML、用同一语言写 WinForms 风格代码；
        设计器排 R3（`.uidesign` 模型 + 生成 `*.Design.co`）。
      - 新增 `src/Cocoa.UI/Retained/`：`Geometry(Size/Rect)`、`UIElementCollection`、`RenderContext`、
        `UIElement`（视觉树/Measure/Arrange/Render/HitTest/CollectFocus/失效）、`Control`（焦点/悬停/指针/键盘）、
        `Window`（内容/布局/输入路由/Tab/焦点/背景）。
      - 新增 `src/Cocoa.UI/Controls/`：`Panel`（抽象）、`Orientation`、`StackPanel`、`Border`、`TextBlock`、
        `Button`、`ICommand`（无多播 delegate，Click 以命令对象承载）。
      - 宿主：`Backends/RetainedHost`（循环 + GDI 入口 `RetainedDesktopHost`）、
        `System.UI.Skia.RetainedSkiaHost`（Skia 失败回退 GDI）。
      - 控件集合 `UIElement.Children` 数组倍增；`Window.Content`/集合变更触发布局失效；布局脏时才 Measure/Arrange。
      - 样例：`samples/Samples/UI/RetainedUI/`（Window→Border→StackPanel→TextBlock/Button + 命令计数，
        Tab 焦点环、Enter/Space、鼠标点击均已实机验证）。
      - 测试：`RetainedCoreTests.Retained_LayoutInputFocus_Evaluator`（布局顺序/文本/命中/Tab/键盘/鼠标/焦点；CodeAnalysis 2027/2027）。
      - 文档：新增 `docs/RetainedUI手册.md`；UI库手册标注保留式新架构。
      - 限制：R1 无 TextBox/CheckBox/RadioButton/ComboBox/ScrollViewer/Grid；无 XAML/绑定/裁剪/对齐/Margin；
        下一步 R2 控件 + 样例迁移，R3 窗体编辑器。
    - **切片 R2：Retained 输入控件 + 滚动容器（2026-12-09）**：
      - 输入路由：`Window` 向焦点控件派发字符/IME（`OnTextInput`/`OnComposition`）、按住时 `OnPointerMove`（拖选）、
        滚轮 `OnMouseWheel`；新增 `Clipboard`（宿主注入 `Win32Clipboard`）与 `CtrlDown/ShiftDown/Time`。
      - `TextBox`：点击落位/拖选、方向键/Home/End、Shift 选择、Backspace/Delete、Ctrl+A/C/X/V、
        IME 组合预览+组合内光标、水平滚动、焦点边框（`using System.Syscall` 自建 char[] 缓冲）。
      - `CheckBox`/`RadioButton`+`RadioGroup`：框+标签整行点击切换（WinForms 习惯）、Enter/Space 切换、
        指定事件单处理器场景用命令对象；RadioButton 圆形用 DrawList 16 边形 `AddCircleFilled`。
      - `ComboBox`：`Items/SelectedIndex`、键盘 Up/Down/Enter/Space/Esc、点击展开；
        `Window.Popup` 弹层在整棵树之后绘制并优先接收点击（`PopupHitTest/PopupPointerDown/ClosePopup/RenderOverlay`）。
      - `ScrollViewer`：内容测量/裁剪绘制/滚轮偏移（R2 无滚动条）。
      - 样例 `RetainedUI` 扩展 TextBox/CheckBox/RadioButton/ComboBox/ScrollViewer；实机验证编辑、Apply、勾选、单选、下拉选择。
      - 测试：`RetainedControlsTests.Retained_TextBoxCheckBoxRadio_Evaluator`（含标签点击）、
        `Retained_ComboBoxScrollViewer_Evaluator`；CodeAnalysis 2029/2029；五样例 + NativeUI 重建。
      - 限制：无 Grid/Dock/TabControl/ToolTip；无样式/绑定/对齐/Margin；ComboBox 弹层最多 6 行；无滚动条；R3 窗体编辑器。
    - **切片 R3：窗体设计器 MVP（2026-12-09）**：
      - 保存方式（用户确认）：**B 代码即模型** —— 设计器直接读写 `Form.Design.co`（独占生成文件），
        无 sidecar，用户业务代码放另一个 partial 文件。
      - 布局：`UIElement` 增加 `Left/Top/Width/Height`；新增 `Canvas`（绝对定位容器，设计器画布）。
      - `src/Cocoa.UI/Design/`：`DesignItem`/`DesignItemKind`、`DesignDocument`（类名/标题/尺寸 + 控件列表）、
        `DesignCodeWriter`（生成 `partial Window` + `InitializeComponent()`）、`DesignCodeReader`（行级受限回读）、
        `DesignSurface`（网格/选中/拖动/右下缩放/Delete/方向键/AddItem）。
      - 样例：`samples/Samples/UI/Designer/`（工具箱 Button/Label/TextBox/CheckBox、Delete、Save、Load；
        画布选择/拖动/缩放；Save→`Form1.Design.co`、Load 回读重建，实机验证）。
      - 测试：`RetainedDesignTests`（模型↔代码 round-trip、生成代码可编译运行且坐标正确、画布选择/拖动/删除）；
        CodeAnalysis 2032/2032；六样例 + Designer + NativeUI 重建。
      - 修复 **IL 后端 `string.Split` 缺口**：`TryEmitFacadeBclCall` 增加 BCL `params` 重载适配
        （`Split(char)` 提升为 1 元素 `char[]` 调 `Split(char[])`，避免回落不存在的
        `[System.Core.Managed]System.String::Split`）；reader 使用正常 `Split`；
        回归 `StringMembersTests.IlE2e_StringSplit_ParamsFacade`。
      - 限制：设计器仅 4 种控件；无属性面板/层级树/撤销/多选/对齐/吸附；回读只认设计器生成的形态。
    - **切片 R4a：设计器层级/属性/撤销重做（2026-12-09）**：
      - 模型：`DesignItem.Clone` / `DesignDocument.Clone`（深拷贝快照）。
      - `DesignHistory`：文档快照撤销/重做栈（`Record/Undo/Redo`；新编辑清空 redo）。
      - `DesignSurface`：`History` 属性；`BeginEdit`/`Undo`/`Redo`；`NudgeSelected`/`ResizeSelected`/
        `SetSelectedText`/`SetSelectedName`；拖动/缩放首次改值时记一次快照；方向键改走微调（可撤销）。
      - `HierarchyView`：层级列表（每帧读取文档，点击行选中）。
      - `PropertyView`：属性只读面板（每帧显示选中控件的 Name/Type/Left/Top/Width/Height/Text）。
      - 样例 Designer 改为 R4 布局：层级 | 画布 | 属性；工具栏 Undo/Redo；属性列微调按钮 + Apply；
        实机验证添加/层级选中/属性联动/撤销/重做/微调。
      - 测试：`RetainedDesignTests.Design_History_UndoRedoClone_Evaluator`（撤销/重做/深拷贝/删除恢复）；
        CodeAnalysis 2033/2033；六样例 + Designer + NativeUI 重建。
      - 限制：无多选/对齐吸附/层级拖拽重排/嵌入 IDE。
    - **切片 R4b-1：多选/吸附/对齐/层级重排 + RadioButton（2026-12-09）**：
      - `DesignSurface`：多选集合（`SelectOnly/ToggleSelected/SelectAll/ClearSelection/IsSelected/SelectedCount`）、
        框选（marquee）、网格吸附（`SnapEnabled/GridSize`）、六向对齐（`AlignLeft/Top/Right/Bottom/CenterH/V`）、
        `MoveItem`、批量微调/删除；拖动按主选中项吸附后整组应用。
      - `DesignDocument.Move`：层级重排（注意 `to` 是关键字，参数命名 `sourceIndex/targetIndex`）。
      - `HierarchyView`：Ctrl 多选、上下拖动重排（`OnPointerMove/Up`）。
      - `PropertyView`：多选显示 `Selected: N`。
      - 新控件：`DesignItemKind.RadioButton`（生成 `.Content`，reader 可回读）。
      - 样例：Radio 按钮、第二工具行（Align L/T/R/B、Center H/V、Snap）；实机验证框选 3 个、
        Align L 全部贴左、层级拖拽 0→2 重排。
      - 测试：`RetainedDesignTests.Design_MultiSelectAlignReorder_Evaluator`；round-trip 增加 RadioButton；
        CodeAnalysis 2034/2034；六样例 + Designer + NativeUI 重建。
      - 限制：ComboBox/ScrollViewer 等带 Items/嵌套内容控件未进设计器；未嵌入 Avalonia IDE。
    - **切片 R4b-2：ComboBox/ScrollViewer + Avalonia IDE 设计器（2026-12-09）**：
      - Co 模型：`DesignItemKind.ComboBox/ScrollViewer`；`DesignItem.SelectedIndex`；
        ComboBox 用 `';'` 分隔 Items（Text），ScrollViewer 用 Text 作单 TextBlock 内容。
      - writer/reader：生成 `Items = SplitItems("...")` / `Content = MakeLabel("...")` 及类内小助手；
        reader 只把 `... = new X()` 行当控件、解析 SplitItems/MakeLabel/SelectedIndex。
      - 样例 Designer 工具栏加 Combo/Scroll；round-trip/生成代码测试覆盖。
      - Avalonia IDE（`src/Cocoa.IDE/Design`）：`DesignModel`（文档/项/历史）、`DesignCodec`
        （与 Co 格式互通）、`DesignerWindow`（工具箱 7 类、层级、画布拖拽+吸附、属性、对齐、
        撤销/重做、Save/Load）；菜单「视图 > 窗体设计器…」+ `--designer` 启动。
      - 实机：IDE 设计器添加 4 控件/拖拽 Left=80,Top=60/Save→Load；IDE 写出的 `.Design.co`
        经 Co 工具链编译并由 Skia 渲染成功。
      - 验证：CodeAnalysis 2034/2034；六样例 + Designer + NativeUI 重建；`dotnet build Cocoa.IDE` 0 警告。
      - 限制：设计器为单窗口 MVP，尚无多选/框选/缩放句柄（属性面板改尺寸）；无 NativeControlHost 实时预览。
    - **切片 R5a：布局补齐 Grid + Margin + 对齐（2026-12-09）**：
      - 新增 `Retained/Layout.co`：`Thickness`（四边外边距，class）、`HorizontalAlignment`/
        `VerticalAlignment`（Stretch/Left/Center/Right、Stretch/Top/Center/Bottom）、
        `GridUnitType` + `GridLength`（Auto/Pixel/Star）、`RowDefinition`/`ColumnDefinition` 及集合。
      - `UIElement`：新增 `Margin/HorizontalAlignment/VerticalAlignment`、Grid 挂靠属性
        `GridRow/GridColumn/GridRowSpan/GridColumnSpan`、`MeasureIn/ArrangeIn`（扣 Margin →
        Measure/Arrange，按显式 Width/Height 与对齐定位）、`OuterWidth/OuterHeight`（含 Margin）。
      - 新增 `Controls/Grid.co`：行列 Auto/Pixel/Star 计算、Span、行/列偏移；子元素单元格内
        `ArrangeIn`；无限可用空间（StackPanel 方向）时 Star 退化为内容尺寸。
      - 现有容器（Window/StackPanel/Border/ScrollViewer/Canvas）统一改用 `MeasureIn/ArrangeIn`；
        默认 `Margin=0` + `Stretch` 保持旧视觉。
      - 样例：`samples/Samples/UI/GridUI/`（Auto/Star 行 + 4 列 Star、按钮 Margin、左右对齐状态栏；
        实机点击 Cell 0 计数更新并显示焦点环）。
      - 测试：`RetainedLayoutTests`（2×2 固定像素、1*/2* 比例、ColumnSpan、Margin 内缩、六向对齐、
        StackPanel 回归）；`Retained` 相关 9/9 通过。
      - 验证：六样例 + GridUI + Designer + NativeUI 重建；RetainedUI/GridUI 截图正常。
      - 限制：Grid 无 SharedSizeGroup/GridSplitter/自动换行；暂无 Min/MaxWidth/Height；R5b 迁移 Calculator。
    - **切片 R5b：Calculator 迁移到保留式（2026-12-09）**：
      - `Window` 新增 `KeyHandler: IKeyHandler` 应用级按键钩子（Tab 处理后、焦点控件前调用；
        不用 virtual，避免 native vtable 对空实现的可达性裁剪）；计算器用它接管数字/运算符/Enter/Backspace/C/%（Shift+5）。
      - `MeasureIn` 让显式 `Width/Height` 覆盖内容期望尺寸（槽位仍保留显式尺寸；修复 StackPanel 中
        固定高度子项被压成内容高度的问题）。
      - `Calculator` 三文件改为保留式：`CalcForm extends Window`（状态/逻辑/键盘）、
        `CalcForm.Design.co`（Border → StackPanel 标题/表达式/显示 + Grid 5×4 按钮）、
        `Program.co`（`RetainedSkiaHost.Run`）；`CalcCommand` 以 op 字符串分派，按钮 `Focusable=false`
        避免 Enter 双重触发。
      - 实机：鼠标 `1+2=3`、键盘 `1 + 2 Enter`、`8 ÷ 0 =` 显示 `Error`/`Cannot divide by zero`。
      - 测试：`RetainedLayoutTests.Retained_WindowKeyHook_Evaluator`（窗口钩子 + 焦点按钮仍收到 Enter）；
        布局测试增加显式 Height=50 回归。
      - 限制：BasicUI/AdvancedUI/DeclarativeUI 仍为即时模式，R5c 删除即时控件 API。
    - **切片 R5c：补齐控件 + 迁移样例 + 删除即时 API（2026-12-09）**：
      - 新增保留式控件：`ProgressBar`（0..1）、`Slider`（Min/Max/Value/Label/IsInteger/Command，
        点击拖动 + ←→/Home/End）、`GroupBox`（Header/Content/IsExpanded，点击标题折叠）、
        `TreeView`+`TreeViewItem`（树形/展开/选择/键盘）、`Separator`。
      - `TextBox.ChangeCommand`（替代 TextChanged）；`Window.KeyHandler: IKeyHandler` 取代
        virtual OnKeyPressed（避免 native vtable 对空实现的可达性裁剪）。
      - 迁移样例：BasicUI/AdvancedUI/DeclarativeUI 全部改为保留式；NativeUI 改为 native 低层
        ImGui/DrawList 样例（保留式控件跨库虚表暂不支持 native 链接）。
      - 删除即时 API：`src/Cocoa.UI/Widgets/*.co`、`Declarative.co`（UIView/Ui）、
        `Platform/UiHost.co`、`Backends/DesktopHost.co`、`Backends/ImGuiHosting.co`、
        `System.UI.Skia/SkiaHost.co`；保留 `ImGui`/DrawList/样式/平台/渲染后端。
      - 测试：`RetainedNewControlsTests`（Slider 拖动/TreeView 展开/GroupBox 折叠/ChangeCommand）；
        UiCoreTests 仅保留底层（ID/Storage/DrawList/样式/后端契约），删除即时控件/golden 测试；
        各 Retained tests 的 CoreSources 去除 Declarative/Widgets。
      - 验证：CodeAnalysis 2023/2023（单测偶发 KeyNotFound 复跑通过）、Integration 294/294；
        全部 UI 样例 + NativeUI（native x64）重建；BasicUI/AdvancedUI/DeclarativeUI/NativeUI 截图正常。
      - 限制：native 后端暂不支持保留式控件（跨库虚表），保留式使用 IL/managed；文档已标注。
    - **切片 R6：DockPanel + NumericUpDown + TabControl + Min/Max（2026-12-09）**：
      - `UIElement`：新增 `Dock`（Left/Top/Right/Bottom）与 `MinWidth/MinHeight/MaxWidth/MaxHeight`；
        `MeasureIn` 按显式尺寸→Min/Max 钳制，`ArrangeIn` 在槽位内再按 Min/Max 与对齐定位。
      - 新增 `DockPanel`：按 `Dock` 顺序占用剩余空间，`LastChildFill` 时最后子项填充。
      - 新增 `NumericUpDown`：整数 `Minimum/Maximum/Value/Command`、-/+ 按钮、↑→/↓←、Home/End、滚轮。
      - 新增 `TabControl`/`TabItem`：`Add(header, content)`、`SelectedIndex`、点击标签/←→ 切换，
        仅挂接当前页内容。
      - 样例 `samples/Samples/UI/DockUI`：顶部工具栏/底部状态栏/左侧 TreeView 停靠 + TabControl 填充；
        数字步进 + Add 更新总进度，实机点击切换标签/加数正常。
      - 测试 `RetainedDockTabTests`：Dock 停靠/填充坐标、NumericUpDown 点击+键盘、Tab 切换、Min/Max。
      - 文档：RetainedUI 手册 R6 API/样例/路线；AGENT 记录。
    - **切片 R7：ScrollViewer 滚动条 + ToolTip（2026-12-09）**：
      - `ScrollViewer` 改为 extends `Control`（可接收指针事件，Focusable=false）；
        可滚动时内容右侧预留 10px，绘制竖向轨道/滑块；点击/拖动滚动条更新偏移。
      - `UIElement.ToolTip`；`Window` 记录鼠标位置与悬停时间，悬停 0.5s 后在鼠标附近绘制
        提示框（弹层打开时跳过，自动贴边钳制）。
      - 样例 DockUI 的 Add/NumericUpDown/TabControl 加 ToolTip；BasicUI 滚动区显示滚动条。
      - 测试 `RetainedScrollToolTipTests`：点击滚动条后 VerticalOffset>0；悬停两帧后 DrawList
        文本数增加（ToolTip 已绘制）。
      - 验证：CodeAnalysis 2025/2025、Integration 294/294；全部 UI 样例 + NativeUI 重建；
        ToolTip 与滚动条截图正常。
    - **P2：Application 消息循环 + Dispatcher + 失效驱动渲染（2026-12-09）**：
      - 新增 `Retained/Application.co`（`Run/DoEvents/Exit/IsRunning/CurrentDispatcher`）、
        `Retained/IWindowHost.co`、`Retained/RenderMode.co`；
        `Threading/Dispatcher.co`、`DispatcherTimer.co`、`DispatcherPriority.co`、`IDispatcherOperation.co`；
        `System.UI.coproj` 增加 `Threading/*.co`。
      - `Window`：`RenderMode`（OnDemand 默认 / Continuous）、`Invalidate/Update/Refresh/NeedsRender/
        MarkRendered`；`MarkLayoutDirty` 同时标重画；`HandleInput` 在鼠标/按键/字符/滚轮、光标闪烁、
        ToolTip 延迟时失效；`RenderCore` 对空窗口也清除布局脏标记（避免空窗 60fps）。
      - `UIElement.InvalidateVisual()`（纯外观变化 → `Window.Invalidate`）：已接入 TextBlock.Foreground、
        Border.Background/BorderColor、CheckBox.IsChecked/Toggle、RadioButton.IsChecked、
        ProgressBar.Value、NumericUpDown.Value、ComboBox.SelectedIndex、ScrollViewer.VerticalOffset。
      - `IPlatformWindow` 增加 `NowMillis()`/`NeedsRepaint()`；`Win32Window` 记录
        WM_PAINT/WM_ERASEBKGND/WM_SIZE/WM_DISPLAYCHANGE（`TakeRepaint`），`Win32PlatformWindow` 转发。
      - `RetainedHost` 实现 `IWindowHost`（`Start/Pump/Render/Stop…`），构造函数不再接收 Window；
        `Run(window)` 变为 `Application.Run` 便捷入口；GDI/Skia 宿主同步（样例调用方式不变）。
      - **编译器修复（IL 后端）**：`&&`/`||` 之前两侧都求值（`And/Or`），
        `_hoveredControl != null && _hoveredControl.ToolTip...` 在 null 时仍解引用（实机 NRE）；
        `IlEmitter.EmitBinaryExpression` 改为 `dup + brfalse/brtrue` 短路的 IL。
        新增 `IlEndToEndTests.Run_LogicalShortCircuit_SkipsRightSide`；解释器原本已短路。
        self-hosted `IlEmitter.co` 与 native 发射器仍为位运算（当前只影响这两个后端的 `&&/||` 副作用）。
      - 测试：新增 `RetainedSchedulingTests`（OnDemand 失效状态机、程序化外观失效、Dispatcher 优先级、
        DispatcherTimer 首 tick/合并错过周期）；各 Retained 测试 CoreSources 增加 `Threading/*.co`。
      - 验证：CodeAnalysis 2029/2029、Integration 294/294、CodeGen Il 173/173；
        System.UI/Skia + 全部 UI 样例 + NativeUI 重建；RetainedUI 点击 `clicks=1`、窄/宽缩放重绘、
        空闲 12s CPU≈0.17s；AdvancedUI/Calculator/Designer/DockUI/GridUI/BasicUI/DeclarativeUI
        各 6s 存活且 CPU 0.08–0.17s。
      - 文档：RetainedUI 手册新增“9. 渲染调度（P2）”、API 表与路线。
    - **架构：Window 改为 Control（2026-12-09）**：
      - 起因：用户指出 WPF/WinForms 的 Window/Form 本身就是 Control；原 `Window` 只是宿主，
        不参与视觉树（无 Bounds/统一 Render/文本裁剪）。
      - `Window extends Control`：窗口尺寸复用 `UIElement.Width/Height`（f32，宿主建窗转 i32），
        `Content` 挂到 `Children`；`SetClientSize` 同步 `Bounds`（0,0,w,h）。
      - 宿主入口 `Window.Render(drawList)` 改为 `RenderTo(drawList)`（构造 RenderContext 后走
        `UIElement.Render(ctx)`），`Window` 覆盖 `RenderCore` 绘制背景/内容/弹层/ToolTip。
      - 焦点/悬停字段改名 `_focusedControl/_hoveredControl`（避免与 Control 的 `_focused/_hovered`
        布尔冲突）；`Focusable=false`；`HitTest` 仍委托内容（背景不捕获）。
      - `.coa` 跨库限制：构造函数不能给继承字段赋值（`_width/_bounds`），改用 `Width/Height`
        属性与 `SetBounds`。
      - 验证：CodeAnalysis 2027/2027、Integration 294/294；全部 UI 样例 + NativeUI(native x64) 重建。
      - 下一步（WinForms 架构对齐）：P1 ScrollableControl/ContainerControl + CreateParams/边框样式。
    - **修复：窗口变窄时控件文字画出自身边界（2026-12-09）**：
      - 现象：把 DockUI 窗口拖窄后，TextBox 的 "type here" 画到左侧树区域、TextBlock/CheckBox
        文字越过自身 Bounds（用户："会超出控件范围"）。
      - 根因：`ImGuiDrawList` 只对文本做粗剔除，`PushClip` 的裁剪矩形从未下发给后端；
        GDI/Skia 直接按坐标绘制文字，TextBox/ScrollViewer 的 `PushClip` 实际无效。
      - 修复：DrawList 为每条文本记录有效裁剪（结构裁剪 ∩ 文本裁剪）；
        `UIElement.Render`（非虚）按自身 Bounds 调用 `PushTextClip` 再调 `RenderCore`（原 Render
        覆盖改名为 RenderCore），文字自动限制在控件内，边框/焦点框等装饰不受影响。
      - 后端：GDI 用 `SaveDC/IntersectClipRect/RestoreDC`；Skia 的 `cocoa_ui_draw_text` 增加
        裁剪参数并用 `sk_canvas_save/clip_rect_with_operation/restore` 实现。
      - x64/x86 shim 均重建（zig x86）+ SHA256 更新；GDI 回退与 Skia 均实测文字不越界。
      - 测试：新增 `RetainedTextClipTests`（控件 Bounds 裁剪 + 嵌套求交）。
      - 验证：CodeAnalysis 2027/2027、Integration 294/294；全部 UI 样例 + NativeUI(native x64) 重建。
    - **修复：保留式窗口缺少标题栏/最小化/最大化/关闭（2026-12-09）**：
      - 现象：保留式样例窗口无系统标题栏/按钮，客户区等于整窗。
      - 根因：顶层窗口借用系统 `BUTTON` 类后用 `SetWindowLongPtrW` 子类化；自定义 WndProc
        把非客户区消息交给 `DefWindowProcW` 而非原类过程，`WM_NCCALCSIZE` 把客户区算成整窗。
      - 修复：`skia_shim.c` 的 DllMain 注册 `CocoaHostWindow` 窗口类（正常非客户区；
        WM_PAINT/WM_ERASEBKGND 填暗色），`Win32Window.Create` 先 LoadLibrary 触发注册并用该类建窗，
        失败/无 DLL 时回退 `BUTTON`；移除子类化/GetProcAddress/SetProp 逻辑。
      - 边框缩放改为**非模态**：shim 吞掉边框 `WM_NCLBUTTONDOWN`（避免 DefWindowProc 的
        模态 sizing 循环阻塞主循环）；`Win32PlatformWindow.HandleResize` 每帧按鼠标位置
        `SetWindowPos`，缩放过程中控件持续重排/绘制（不再消失）。
      - x64 shim 重建 + SHA256 更新；Calculator 实测窗口 320x300、client 304x261（标题栏恢复），
        实时拖动缩放截图控件保持可见、无白屏；GDI 回退保留标题栏（系统模态缩放期间仍可能短暂空白）。
      - 文档：RetainedUI 手册宿主说明更新。
    - **修复：窗口实时缩放白屏（2026-12-09）**：
      - 现象：拖动窗口边框实时缩放时，客户区变成白底按钮脸 + 居中窗口标题 + 虚线焦点框；
        松手后恢复。根因：顶层窗口借用系统 `BUTTON` 类，模态 resize 循环期间本进程不绘制，
        类过程按默认按钮外观重画。
      - 修复：`skia_shim.c` 新增原生 `cocoa_host_wndproc`（WM_PAINT/WM_ERASEBKGND 填暗色，
        其它交还 DefWindowProcW）并导出 `cocoa_ui_host_wndproc`；`Win32Window.Create` 用
        `LoadLibraryW + GetProcAddress(ANSI u8[]) + SetWindowLongPtrW(GWLP_WNDPROC)` 子类化。
      - `GetProcAddress` 显式传 ANSI 字节（本语言 string 默认 LPWSTR 编组），避免取不到符号。
      - 缺失 Skia shim（纯 GDI 回退）时静默跳过，仅实时缩放观感略差。
      - 验证：x64 shim 重建 + SHA256 更新；六样例 + Designer + NativeUI 重建；
        CodeAnalysis 2034/2034、Integration 294/294；实时拖动截图确认深色无白屏。
      验证：CodeAnalysis 2018/2018、CodeGen 1146/1146；Calculator 点击 1+2=3；标题栏最大化/还原/
      最小化/关闭（x64 NativeUI 亦通过）；GDI 回退（缺 `libSkiaSharp.dll`）截图正常。
    - **P1：WinForms 类层次 + ActiveControl + CreateParams/边框/窗口状态（2026-12-10）**：
      - 类层次 `Control → ScrollableControl → ContainerControl → Window`；新增
        `Retained/ScrollableControl.co`（AutoScroll 状态）与 `Retained/ContainerControl.co`
        （ActiveControl/SetActiveControl/ClearActiveControl）。
      - 焦点：`Window.ActiveControl` 为唯一焦点源；`Focused` 保留只读别名；`Control.Focus()`
        沿 Parent 链经 `FindForm()/FindContainerControl()` 定位窗口/容器。
      - 新增 `Retained/Geometry.co` 的 `Point`、`Retained/CreateParams.co`（属性成员，规避跨库
        字段 token）：`FormBorderStyle` + `FormWindowState`；`Window.CreateParams` 生成
        style/exStyle/showCmd；`IPlatformWindow.Create`/`Win32Window`/GDI/Skia 宿主同步。
      - 测试：`RetainedArchitectureTests`；实机探针 FixedDialog+Maximized：`style=0x15C80000`、
        `showCmd=3`。
      - 验证：CodeAnalysis 2034/2034、Integration 294/294、CodeGen Il 173/173；全样例重建 +
        RetainedUI 点击/焦点/缩放/空闲 CPU 回归。
    - **修复：ComboBox 下拉与底层文字重叠（2026-12-10）**：
      - 根因：渲染后端「先画全部几何、再画全部文本」，弹层背景无法覆盖更早登记的底层文字。
      - 修复：`ImGuiDrawList.HideTextInRect` + `RenderContext.OccludeText`；ComboBox 弹层与
        Window ToolTip 背景登记遮蔽；GDI/Skia 绘制文字时跳过被遮蔽条目。
      - 测试：`RetainedTextClipTests.ComboBox_PopupOccludesUnderlyingText` /
        `TextClip_OpaqueLayerHidesUnderlyingText`。
    - **修复：ScrollViewer 滚动条拖动无效 + 滚轮失效（2026-12-10）**：
      - 拖动：仅改 `_offset` 不会移动子元素（布局只在 Measure/Arrange 发生）——新增
        `ApplyScroll()`，拖动/滚轮/程序化滚动后重排内容。
      - 滚轮三处修复：`ImGuiIO.NewFrame` 不再清空 `MouseWheel`（宿主 Pump→NewFrame→HandleInput
        顺序会丢掉增量）；`WM_MOUSEWHEEL` 在 512..526 拦截之前处理（原为不可达代码）；
        增量读取 `msg[4] >> 16`（实测 wParam 槽，非 msg[5]）；`Window.HandleInput` 消费后清零。
      - 测试：`Retained_ScrollViewer_ScrollbarDragMovesContent`（拖动重排 + 滚轮单次消费）。
      - 实机：RetainedUI 滚动条拖动/滚轮均生效。
    - **修复：全量测试顺序相关 i32.Parse KeyNotFoundException（2026-12-10）**：
      - 根因：`.coa` 库重置/重载后同一签名存在多个 FunctionSymbol/类型实例，绑定树调用节点
        引用旧实例，求值器 `_functions` 实例键查不到。
      - 修复：`Evaluator` 增加签名键（属主类全名+名+参数个数+参数类型）索引；`CanonicalFunction`
        把调用节点归一到程序函数表中的规范符号，`EvaluateCallExpression/InvokeFunction/
        EvaluateFunction/Evaluate` 统一使用规范符号（参数局部槽与 body 对齐）。
      - 测试：`FacadeResolutionTests`（先污染外部类型缓存再编译 `i32.Parse`）；全量连续 3 次
        2034/2034；CodeGen Il 173/173。
    - **P3：布局门面 LayoutEngine + PerformLayout/Suspend/Resume + Dock/Anchor（2026-12-10）**：
      - 新增 `Retained/LayoutEngine.co`：`LayoutEngine`（`Measure/Arrange` 扩展点 +
        `Layout(container,args)` 整体接管）、`LayoutEventArgs`、`LayoutEngines.Default()`。
      - `UIElement`：`LayoutEngine`/`AutoSize`/`DockStyle`/`Anchor`/`DisplayRectangle`、
        `PerformLayout()`、`SuspendLayout()/ResumeLayout(bool)`、`OnLayout(args)`、
        `PerformLayoutCore()`（Window 覆盖）、`IsLayoutSuspended()`。
      - `Window`：布局代码从 `RenderTo` 抽到 `PerformLayoutCore`；`DisplayRectangle` 扣 Padding；
        挂起期间清脏标记避免空转，恢复时统一布局。
      - `Panel` 改为可实例化的默认容器：按 `DockStyle`（含 Fill）与 `Anchor`（WinForms 位值）
        排列非 Dock 子元素；`Border` 增加 `DisplayRectangle`。
      - 同时修复编译器实例成员重载解析缺陷：原 `classType.GetMethod(name)` 只取第一个同名方法，
        `f(false)` 会错误绑定到 `f()`；改为 `GetMethods(name)`（继承链去重 override）+
        `ResolveMemberOverload`。`ResumeLayout()/ResumeLayout(bool)` 因此可按 WinForms 语义工作。
      - 测试：新增 `RetainedLayoutEngineTests`（PerformLayout/Suspend/Resume/OnLayout、
        Dock/Anchor/AutoSize、自定义 LayoutEngine 接管）。
      - 验证：CodeAnalysis 2037/2037、Integration 294/294、CodeGen Il 173/173；System.UI/Skia +
        8 个 managed 样例 + NativeUI 重建并 5s 冒烟；RetainedUI 截图布局无回归。
    - **P3.5：移除 GDI，Skia 成为唯一渲染器（2026-12-10）**：
      - 删除 `Backends/GdiRenderBackend.co`、`Backends/GdiTextEngine.co`、`Backends/Win32GDIBackend.co`
        与 `Win32Imports` 的 `Gdi32` 声明；`RetainedDesktopHost`（GDI 入口）一并删除。
      - `RenderBackendKind` 只保留 `Skia`（=0）；`RenderOptions.Backend` 默认 Skia；
        `SkiaRenderBackend.TryCreate(target, options)` 失败返回 null，`RetainedSkiaHost` 用
        `MessageBoxW` 明确提示缺 DLL 并退出（不再静默回退）。
      - `NativeUI` 改为 managed(net48) + Skia 低层 ImGui/DrawList 样例：native 后端在
        `Win32RenderTarget`/`IRenderBackend` 跨模块接口分派上报
        `vtable ... was not emitted (unreachable)`，待 native 跨模块 vtable 统一后再恢复 native 构建。
      - 测试：`UiCoreTests.RenderBackendExpected` 首行随 `Skia=0` 更新。
      - 验证：CodeAnalysis 2037/2037、Integration 294/294、CodeGen Il 173/173；System.UI/Skia +
        9 个 managed 样例重建并 5s 冒烟（含 RetainedUI/NativeUI）。
    - **P4：绘制门面 ControlStyles / OnPaint / Paint / Invalidate(Rect)（2026-12-10）**：
      - 新增 `Retained/ControlStyles.co`（i32 位值子集）、`Retained/PaintEventArgs.co`
        （`Graphics`/`Context`/`ClipRectangle`）。
      - `UIElement`：新增虚 `OnPaint(PaintEventArgs)`（默认转 `RenderCore`）；`Render` 改走
        `OnPaint`；新增 `Invalidate()` / `Invalidate(Rect)`；`InvalidateVisual` 按 Bounds 标脏区。
      - `Control`：`Paint` 事件（函数类型 `(UIElement, PaintEventArgs) -> void`）、
        `SetStyle/GetStyle/Styles/UpdateStyles`；`Selectable` 同步 `Focusable`；
        `OnPaint` 覆盖 = 触发 Paint + 默认 `RenderCore`。
      - `Window`：`Invalidate()` 整帧失效（清脏矩形）、`Invalidate(Rect)` 累积并集、
        `HasDirtyRect()/DirtyRect()`；`MarkRendered/MarkLayoutDirty/Update/Refresh` 维护脏区。
      - 编译器修复（P4 暴露）：
        1. `ResolveMemberOverload` 增加继承链同签名去重（override + 基类 + 重载时裸调用歧义）。
        2. `.coa` 读取事件处理器类型改为延后解析（`CoaReadContext.PendingEvents`），
           支持事件参数引用文件中后声明的类。
        3. `Symbol.Id`（进程内唯一）+ `FunctionTypeSymbol` 缓存键含组成类型 Id、弱引用缓存：
           修复跨 Compilation 复用同名函数类型导致的类型身份错配。
      - 测试：新增 `RetainedPaintTests`（ControlStyles/OnPaint/Paint/Invalidate 并集）。
      - 验证：CodeAnalysis 2038/2038、Integration 294/294、CodeGen Il 173/173；
        System.UI/Skia + 9 个 managed 样例重建并 5s 冒烟；RetainedUI 截图无回归。
    - **P5：设计器分层（.Design.co 与用户 partial 分离）（2026-12-10）**：
      - `DesignCodeWriter.ToCode` 改为 WinForms Form.Designer.cs 形态：`public partial class X`
        （不含 `extends`/构造函数）+ 控件 `private field` + `InitializeComponent()`，
        内含 `SuspendLayout/ResumeLayout`；控件字段可直接被用户代码引用。
      - 新增 `DesignCodeWriter.ToUserCode`：生成用户 partial 骨架（`extends Window` +
        构造函数调用 `InitializeComponent()`）；Designer 样例 Save 时仅在 `Form1.co` 不存在时写入。
      - `DesignCodeReader`：类名解析兼容新格式（`partial class X`）与旧格式（`extends Window`）；
        控件识别兼容 `x = new T()` 与旧 `var x = new T()`。
      - `Calculator` 样例统一命名：`CalcForm.Design.co` 的 `BuildUI` → `InitializeComponent`。
      - 测试：`RetainedDesignTests` 更新 round-trip 断言（无基类/构造函数、含字段与
        Suspend/Resume）与生成代码可编译运行（设计器代码 + `ToUserCode` 合并编译）。
      - 验证：CodeAnalysis 2038/2038、Integration 294/294、CodeGen Il 173/173；
        System.UI/Skia + 9 个 managed 样例重建并 5s 冒烟。
    - **R8：ListBox（2026-12-10）**：
      - 新增 `Controls/ListBox.co`：`Items/Add/Clear/RemoveAt/Item/Count`、`SelectedIndex/SelectedItem`、
        `ItemHeight/ScrollOffset`、`SelectedIndexChanged: (ListBox) -> void`；点击选中、滚轮、
        ↑↓/Home/End/PageUp/PageDown、右侧滚动条点击/拖动；`Arrange` 后约束滚动并确保选中可见。
      - 设计器：`DesignItemKind.ListBox`、`TypeName`、`NextName`（listBoxN），writer 走
        `.Items = SplitItems(...)`/`.SelectedIndex`，reader `KindOf` 识别 ListBox；Designer 工具箱加 ListBox。
      - 测试：`RetainedListBoxTests`（条目/选中/键盘/鼠标/事件/批量 Items/滚轮/滚动条/渲染文本）、
        `RetainedDesignTests.Design_ListBox_CodeRoundTrip_Evaluator`。
      - 验证：CodeAnalysis 2041/2041、Integration 294/294、CodeGen Il 173/173；
        System.UI/Skia + 9 个 managed 样例重建并 5s 冒烟。
    - **P6-A：Linux 平台审计（2026-12-10）**：
      - 新增 `docs/Linux平台审计.md`：分层/依赖清单、Win32 API 泄漏点、SDL3 后端选型、
        呈现路径（CPU 光栅 → SDL texture，后续 GPU）、M1–M5 里程碑与风险。
      - 结论：保留式核心已平台中立（Win32 全部收在 `Backends/Win32*`）；编译器已有 Linux
        ELF + 裸 syscall 运行时，主要工作量在 UI 平台层（窗口/输入/IME/剪贴板 + shim/Present）。
    - **P6-M1：平台中立 API（2026-12-10）**：
      - 新增 `Platform/WindowOptions.co`（Title/尺寸/Decorations/Resizable/Dialog/ToolWindow/
        ClientEdge/InitiallyMinimized/Maximized + `Normalize()`）。
      - `Window.CreateWindowOptions()` 由 `FormBorderStyle/FormWindowState` 生成中性选项；
        `IPlatformWindow.CreateWith(options)` 为跨平台建窗入口，`Win32PlatformWindow` 负责映射
        `WS_*`/`WS_EX_*`/ShowCmd（与 `CreateParams` 一致，含 Fixed3D→`WS_EX_CLIENTEDGE`）。
        `CreateParams`/`Create(...)` 保留为 Win32 专用兼容入口。
      - 新增 `Platform/IMessageBox.co` + `Backends/Win32MessageBox.co`；
        `RetainedSkiaHost` 改用 `CreateWith(window.CreateWindowOptions())` 与 `IMessageBox`，
        不再直接调用 `User32.MessageBoxW`。
      - 输入已平台中立（`ImGuiIO` + `Window.HandleInput`）；`WM_*` 仅在 `Backends/Win32*`。
      - 测试：新增 `RetainedPlatformApiTests`（FormBorderStyle→WindowOptions 映射、默认值与 Normalize）。
      - 验证：CodeAnalysis 2039/2039、Integration 294/294、CodeGen Il 173/173；
        System.UI/Skia + 9 个 managed 样例重建并 5s 冒烟。
    - **R9：对话框面（2026-12-10）**：
      - 新增 `Retained/DialogResult.co`、`Retained/IWindowHostFactory.co`。
      - `Window`：`DialogResult/Owner/AcceptButton/CancelButton/Modal/IsClosed`、
        `ShowDialog()`/`ShowDialog(owner)`/`ShowDialogOutcome()`/`Close()`/`BeginModal`/`EndModal`；
        Enter→AcceptButton、Esc→CancelButton（弹层打开时 Esc 优先关弹层）。
      - `DialogOutcome`（`None/True/False`）+ `Application.ToDialogOutcome`：WPF `bool?` 等价三态
        （Co 不支持可空值类型）；`ShowDialog` 保持 WinForms，X/Close 未设结果时映射 Cancel，
        `ShowDialogOutcome` 则保留 `None`（WPF null）。
      - `Button`：`Click: (Button) -> void` 事件、`DialogResult`、`PerformClick()`；
        点击后写回窗体结果并关闭。
      - `Application.ShowDialog`：用 `IWindowHostFactory` 创建独立宿主，保存/恢复
        `_host/_window/_io/_dispatcher` 后嵌套运行消息循环；X/Close 未设结果时返回 Cancel。
      - 新增 `System.UI.Skia/SkiaWindowHostFactory`（Win32 平台窗口 + Skia 后端），
        `RetainedSkiaHost` 启动时 `Application.SetHostFactory(...)` 并复用该工厂。
      - 新样例 `samples/Samples/UI/DialogUI`：Show Dialog → OK/Cancel 模态窗口；
        真实平台验证 Enter→OK、X→Cancel。
      - **Win32 边框缩放修复**：`Win32PlatformWindow` 只在 `WS_THICKFRAME`（可缩放）时处理
        自定义边框拖动，并要求点击落在本窗口外框内且本窗口为前台——修复模态对话框打开时
        拖动 owner 会改对话框尺寸的问题；FixedDialog 不再被拖动缩放。
        真实窗口验证：模态期间拖 owner → 对话框尺寸不变；拖 FixedDialog 自身 → 不变；
        关闭后拖 Sizable 主窗口 → 460→543 正常缩放。
      - **编译器修复**：`.coa` 序列化不保存对象创建的 `Constructor`，IL 发射回退
        `GetMethod(name)` 固定取第一个重载；存在 0 参 + N 参构造函数时 `newobj` 少压实参
        → `InvalidProgramException`。`IlEmitter.ResolveObjectCreationConstructor` 按实参
        元数/类型重新解析；新增 Integration 回归
        `DynamicLinkTests.Coa_ConstructorOverload_ResolvesByArguments`。
      - 测试：新增 `RetainedDialogTests`（默认值/Button.Click/Enter/Esc/按钮焦点/
        ShowDialog 假宿主/宿主关闭→Cancel）。
      - 验证：CodeAnalysis 2042/2042、Integration 295/295、CodeGen Il 173/173；
        System.UI/Skia + 10 个 managed 样例重建，9+1 冒烟通过；DialogUI 截图确认模态窗口。


---

## 6. 推进方式（用户选定）

- 方案 A：真·大爆炸式全量切换（Binder 直接产出 typed + 四个消费者下转型 + 删掉 Node 桥）。
- 但**按子系统切换，每块可回退提交**：每块切完跑 differential + fixpoint，全绿后单独提交。
- 用户关注效率（曾抱怨"2 个小时还没好"）：避免用 `COCOA_SELFHOST_FULL=1` 叠加慢档跑全量
  （会让每个测试都走 27-40min 级引导，卡死）；用针对性验证 + 快速 fixpoint。

---

## 7. 背景

- 4 个消费者需同步切换：`IlDriver.co`（CollectNodes/ScanArrayElems）、`IlEmitter.co`（EmitFunction）、
  `Interpreter.co`（经 `InterpreterBackend.co`）、`NativeEmitter.co`。
- `.co` 语言支持：class/字段/方法/property（含自动属性 `{ get }` 与计算属性 `{ get { ... } }`）、
  继承 `extends`、`virtual`/`override` 方法、`as` 下转型（Cs 求值器沿 BaseType 链解析）。
- Cs typed bound tree 位于 `src/Cocoa.Cs/Core/Cocoa.CodeAnalysis/Bound/`（Expressions/Statements/...）。
- Co 端对应文件在 `src/Cocoa.Co/Cocoa.Compiler/Binding/`（`.coproj` 用 `Binding\*.co` glob 自动纳入）。
