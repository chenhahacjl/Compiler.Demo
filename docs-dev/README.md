# Cocoa 开发文档索引（docs-dev）

> 状态：✅ 生效（2026-09-06，文档体系整理）
> 定位：开发文档分类导航 + ADR（架构决策记录）索引；开发文档按 **根（总纲）/ plan（规划·待办）/ archive（已实现·设计依据）** 三层组织。
> 相关：[docs/README.md](../docs/README.md)（正式参考入口）、[docs/文档格式规范.md](../docs/文档格式规范.md)（格式约定）

---

## 1. 根级（总纲 / 现状执行）

| 文档 | 定位 |
|------|------|
| [开发计划.md](开发计划.md) | 阶段路线图总纲（阶段 0-9，含各里程碑提交与进度） |
| [标准库设计.md](标准库设计.md) | System.Core 单库布局 · Syscall 收口 · facade 原则与例外 |
| [架构与目录.md](架构与目录.md) | 仓库结构约定：Cocoa.Cs 依赖图 · CoaFormat 子命名空间 · docs/tools 分层（结构整理 2026-09） |

## 2. plan/ — 规划 · 待办（🧭/📋）

| 文档 | 定位 |
|------|------|
| [plan/CSharp独立实施计划.md](plan/CSharp独立实施计划.md) | **当前主线目标**：脱离 C# 工具链（档 A：自举/CLI/SDK/测试/native；档 B：仓库零 C#）— 2026-12-17 重盘，A1～A7 验收与 P0～P4 路线 |
| [plan/自举缺口分析.md](plan/自举缺口分析.md) | 阶段 7 前置盘点：语言面现状 / 标准库缺口分级 / 实施顺序（已定稿，历史） |
| [plan/自举实施计划.md](plan/自举实施计划.md) | 阶段 7 实施主线：管线增量分解 / 验收护栏（增量一~五 ✅ 全部完成；阶段 8 B1≡B2 fixpoint 达成；2026-12-23 P1 第五片后：自举门禁绿（bootstrap=out=598,016 B，B1=B2=540,160 B；自举 CLI 支持 `--help/new/list/clean/build/add reference/remove reference/inspect`、`.coa` 语义加载/`OutputType=Cocoa`、SDK 集合按需加载与 checksum 修复）） |
| [plan/CSharp兼容性差距报告.md](plan/CSharp兼容性差距报告.md) | C# 兼容性差距总账（v1.1，2026-09-12；10 月特性批次后需重核） |
| [plan/N3-glibc动态链接诊断.md](plan/N3-glibc动态链接诊断.md) | N3 glibc `.so` 动态链接实现记录（已打通）：PT_INTERP/PT_DYNAMIC + GLOB_DAT 等价 Windows IAT + 踩坑 checklist |
| [plan/N4-linux-extern互操作面.md](plan/N4-linux-extern互操作面.md) | N4 extern 互操作面（已打通）：UTF-8 字符串编组 + f64 xmm ABI（SysV/Win64 同步）+ 样本实机验证 |
| [plan/IR分层与格式设计.md](plan/IR分层与格式设计.md) | HIR/MIR/LIR 三层语义与命名、「.coa 存 HIR」决策（S-7 定稿为准） |
| [plan/语义债务清单.md](plan/语义债务清单.md) | 定夺类设计偏差 D1-D5（非 bug），修或维持需逐项拍板 |
| [plan/语言特性对照表.md](plan/语言特性对照表.md) | **语言面权威表**：C# 语义 × 双轨（C# / .co）逐特性状态，源码实证（`SyntaxKind` / 绑定器 / 发射器 / 测试），含 Attribute·反射·运算符重载三专题与 20 项补齐路线 |
| [plan/未完成盘点.md](plan/未完成盘点.md) | 全仓未开发/未完成/已后置内容总账（自举主线 / stdlib 遗留 / 语言面 / native 硬边界 / Evaluator / 语义债务 / 远期），逐项状态·阻塞·证据 |
| [plan/重构执行计划.md](plan/重构执行计划.md) | 重构步骤与进度表（⬜/🔄/✅/⏭️ 标记） |
| [plan/优化方案.md](plan/优化方案.md) | Cocoa.Cs 五轴治理（架构/结构/命名/质量）方案与执行清单（2026-10-17 定稿，A/B/C 三阶段推进中） |
| [plan/Cocoa.IDE设计.md](plan/Cocoa.IDE设计.md) | 类 Visual Studio 桌面 IDE：Avalonia 11 路线 + 功能矩阵 |
| [plan/UI库规划.md](plan/UI库规划.md) | UI 生态系统：Handle 句柄类型 + System.UI（6e-M25 历史规划：早期立即模式控件 API 已于 2026-12-09 删除；现行保留式控件树 R1～R9.32 见 [docs/RetainedUI手册.md](../docs/RetainedUI手册.md)，底层 ImGui/DrawList 保留为渲染设施） |
| [plan/Stage5-语言特性补全路线图.md](plan/Stage5-语言特性补全路线图.md) | Stage 5 语言特性补全路线（Phase 1-5 + 模式匹配 + using 已实现；被后续阶段覆盖，历史参考） |
| [plan/Stage6-Native后端对齐设计.md](plan/Stage6-Native后端对齐设计.md) | Native 后端对齐设计（N1-N3：lock/Index/Range/yield；N3 方案 B 定稿） |
| [plan/产物元数据节设计.md](plan/产物元数据节设计.md) | native 产物内嵌 `.cocoa` 元数据节（`"COCOA"` 魔数 + 多流符号表，工具链/运行期自省）——📋 定稿，M1~M7 推进中 |

## 3. archive/ — 已实现 · 设计依据保留（🛑 归档）

以下设计稿对应特性均已落地；正文与终态能力以检索 [docs/语法手册.md](../docs/语法手册.md) 及 [docs/标准库API参考.md](../docs/标准库API参考.md) 为准，本目录仅作设计依据与决策追溯：

| 设计稿 | 对应特性（落地） |
|--------|------------------|
| [archive/对象模型设计.md](archive/对象模型设计.md) | System.Object 基类 / 全类型成员方法 / System.Type / native vtable（6e-M19，2026-08-24） |
| [archive/OOP设计.md](archive/OOP设计.md) | 继承/多态/静态/readonly/属性（M5 + 6e-M10） |
| [archive/out与ref参数设计.md](archive/out与ref参数设计.md) | out/ref 参数 + 明确赋值（6e-M23，R1-R9，2026-08-26） |
| [archive/内部调用与互操作设计.md](archive/内部调用与互操作设计.md) | syscall / import 块 / extern 元数据（6e-M17，2026-08-22） |
| [archive/数值类型扩展设计.md](archive/数值类型扩展设计.md) | i8-u64/f32/f64 数值全集（6e-M21，2026-08-23） |
| [archive/委托与Lambda设计.md](archive/委托与Lambda设计.md) | 函数类型/Lambda/闭包/事件（C1-C8）+ delegate 真实类型化决策（Q1-Q4） |
| [archive/泛型设计.md](archive/泛型设计.md) | 泛型类/接口/方法/约束 + 编译期单态化（G0-G7） |
| [archive/标准库设计.md](archive/标准库设计.md) | 功能层/逻辑层体系 + 类库交付形态 + BCL 对齐（吸收本目录另两份） |
| [archive/类库设计.md](archive/类库设计.md) | class 库构建/消费（-r + using）— 已并入标准库设计 |
| [archive/SDK标准库增强方案.md](archive/SDK标准库增强方案.md) | 泛型集合 BCL 对齐— 已并入标准库设计 |
| [archive/输出格式.md](archive/输出格式.md) | exe/library/.coa 输出（2026-08-20 起逐一落地） |
| [archive/文档注释设计.md](archive/文档注释设计.md) | `///` 文档注释 → XML + `.coa` 内嵌（6e-M24，2026-09-12） |
| [archive/代码结构.md](archive/代码结构.md) | 后端分层与命名约定（结构治理 Phase 1/2 依据，现行见 CODING.md） |

## 4. ADR — 架构决策记录索引

关键决策（Q/A-style）在归档稿头部或专项稿中留存，此处登记：

| 决策 | 决策方/日期 | 落点 |
|------|-------------|------|
| 目标更新：脱离 C# 工具链（档 A 硬目标：编译器/CLI/SDK/测试/native 不再依赖 `Cocoa.Cs`；档 B 远期：仓库零 C#） | 用户，2026-12-17 | [plan/CSharp独立实施计划.md](plan/CSharp独立实施计划.md) |
| delegate 真类型化（真 CLR 委托/多播/列表相等/泛型 in/out 型变）Q1-Q4 | 用户，2026-09-05 | [archive/委托与Lambda设计.md](archive/委托与Lambda设计.md) 头部 |
| 标准库 API 形态 = 补齐 C# 形态；数字解析 Parse 抛异常 + TryParse(s,out) | — | [plan/自举缺口分析.md](plan/自举缺口分析.md) §4 |
| 文件 IO 走 Runtime syscall 路线 | — | [plan/自举缺口分析.md](plan/自举缺口分析.md) §4.1 |
| `.coa` 存结构化 HIR（非 goto-only）；MIR 不落盘；LIR native 私有 | S-7，2026-10-11 | [plan/IR分层与格式设计.md](plan/IR分层与格式设计.md) 头部 |
| 6e 里程碑（M14 标准库 / M15 双前端 / M17 互操作 / M19 对象模型 / M20 泛型 / M21 数值 / M22 委托 / M23 out-ref） | 用户+实施 | [开发计划.md](开发计划.md) |
| UI 范式 = 立即模式（XAML 式标记不采用；声明式走宿主语言语法糖远期对齐仓颉 eDSL） | 用户，2026-09-08 | [plan/UI库规划.md](plan/UI库规划.md) §2/§12 A1-A2 |
| Handle 类型置 System.Core（通用资源原语；UI 专用句柄归 System.UI，依赖单向） | 用户，2026-09-08 | [plan/UI库规划.md](plan/UI库规划.md) §4/§12 A3 |
| System.UI 分发方案 B：Reference 显式引入，不进 libs/（避免 SystemLibrary 自动枚举） | 用户，2026-09-08 | [plan/UI库规划.md](plan/UI库规划.md) §7/§12 A4 |
| UI 无回调轮询架构（DefWindowProc 地址 + PeekMessage + GetAsyncKeyState，规避 WNDPROC） | 用户，2026-09-08 | [plan/UI库规划.md](plan/UI库规划.md) §6/§12 A5 |
| UI 前置编译器增强：native extern 参数上限 7→12+；`.coa` 序列化门禁扩展（带属性实例类/含 body 静态类） | 用户，2026-09-08 | [plan/UI库规划.md](plan/UI库规划.md) §8/§12 A6 |
| 去 C# 方言：仅保留 .co（删除 Cocoa.Dialects.CSharp，104 文件 ~920KB 整前端双份/漂移测试；Language 中间层后续塌缩） | 用户，2026-09-13 | [plan/自举实施计划.md](plan/自举实施计划.md) §5 |
| `.coproj` 目标属性设计定稿：Backend 三分（native/managed-fx/managed-net）、`Arch`（anycpu/x86/x64）、四维 IlTarget、TFM 必填/组内校验、target-aware SDK、ARM 抽象层预留 | 用户评审，2026-10-15 | [plan/coproj目标属性设计.md](plan/coproj目标属性设计.md) |
| Linux native 后端：ELF ET_EXEC（非 PIE）+ SysV ABI + 裸 syscall 运行时；外部 `.so` 走动态导入（DT_NEEDED + GLOB_DAT，等价 Windows IAT）；extern 编组 UTF-8 string / f64 xmm（SysV 与 Win64 共用同一 xmm ABI 修复） | 用户+实施，2026-10-16 | [plan/N4-linux-extern互操作面.md](plan/N4-linux-extern互操作面.md)、[plan/N3-glibc动态链接诊断.md](plan/N3-glibc动态链接诊断.md) |

## 5. 维护约定

- **特性落地当天**：归档对应设计稿 + 同步 [docs/README.md](../docs/README.md) 状态列 + ADR 表登记。
- **新增档案**：设计稿完成且实现落地 → `git mv` 至 `archive/`，头部状态行改 `🛑 已归档`。
- 纯过程进度 / 专项流水（S5/S7/项目结构重组等）不归档，决策吸收进保留文档后删除（git 保留历史）。