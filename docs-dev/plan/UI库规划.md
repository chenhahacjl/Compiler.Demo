# UI 生态系统规划（Handle + System.UI，6e-M25 规划）

> 规划标记：🔄 实施中（2026-09-13；**阶段 1 已完成**：Handle 0a/0b 前置 + System.UI 核心 + Win32 GDI 轮询后端 + BasicUI）
> 状态：📋 设计定稿（2026-09-08，经范式调研 + 仓颉 eDSL 调研 + 双轮审查修正）；实施记录见 §13
> 目标：为 Cocoa 建立 **UI 生态系统**两块基石——① `Handle` 通用资源句柄类型（System.Core，对接 Win32/POSIX 句柄语义，修复 64 位指针截断隐患）；② `System.UI` 独立立即模式 UI 库（ImGui 风格，双后端 IL + Native，先 Windows 后 Linux），远期叠加**声明式语法糖**（函数调用风格，仓颉 eDSL 方向）。
> 核心决策（ADR 登记 docs-dev/README §4）：
> ① **UI 范式 = 立即模式**（microui 1.1k 行下限 / Nuklear 18k 行参照；Cocoa 现有特性 100% 覆盖，保留模式与 XAML 声明式不采用）；
> ② **Handle 置 System.Core**（通用资源原语，IO/Net 复用；UI 专用句柄 WindowHandle/DCHandle 归 System.UI）；
> ③ **分发模型方案 B**：System.UI.coa 不进 `libs/`，用户项目显式 `<Reference>` 引入（真独立库，.NET+WPF 同构）；
> ④ **无回调轮询架构**：WNDPROC 填 `DefWindowProcW` 地址（`GetProcAddress` 获取），`PeekMessage` 自取消息 + `GetAsyncKeyState`/`GetCursorPos` 轮询，双后端统一，完全回避原生函数指针回调；
> ⑤ **编译器前置增强**：native extern 参数上限 7→12+（CreateWindowExW 12 参硬需求）；
> ⑥ **`.coa` 序列化门禁前置扩展**：带属性实例类 / 含 body 静态类入库（Handle/System.UI 类的硬前置，与「流式库」前置项同源，见 CHANGELOG 2026-09-06 已知边界）。
> 相关文档：`docs-dev/plan/Cocoa.IDE设计.md`（IDE 为 UI 库远期消费方）、`docs/互操作手册.md`（import 机制）、`docs-dev/标准库设计.md`（System.Core 布局约定）、`docs/项目格式规范.md`（Reference 机制）
> 最后更新：2026-09-08

---

## 目录

1. [目标与范围](#1-目标与范围)
2. [范式调研结论（为何立即模式）](#2-范式调研结论为何立即模式)
3. [总体架构](#3-总体架构)
4. [Handle 类型系统（System.Core）](#4-handle-类型系统systemcore)
5. [System.UI 库设计](#5-systemui-库设计)
6. [Win32 后端：轮询架构](#6-win32-后端轮询架构)
7. [分发模型（方案 B）](#7-分发模型方案-b)
8. [实现阶段](#8-实现阶段)
9. [示例项目](#9-示例项目)
10. [测试与文档计划](#10-测试与文档计划)
11. [风险与边界](#11-风险与边界)
12. [决策记录（ADR）](#12-决策记录adr)

---

## 1. 目标与范围

### 1.1 纳入本规划

| 项 | 说明 |
|----|------|
| Handle 类型（System.Core） | `Handle` 基类（`Raw: long`）+ FileHandle/ProcessHandle；修复现有 `GetModuleHandleW(moduleName: i32): i32` 式 64 位截断隐患 |
| System.UI 库（`src/Cocoa.UI/`） | 立即模式核心（ImGui/IO/DrawList/ID/Storage/Style）+ GDI 轮询后端 + Win32 import 声明 |
| 编译器增强 ×2 | native extern 参数上限 7→12+；`.coa` 序列化门禁扩展（带属性实例类/含 body 静态类） |
| 示例 ×3 | BasicUI（IL）/ AdvancedUI（主题+多窗口）/ NativeUI（`-b native` 零依赖 PE） |
| 声明式语法糖（阶段 5） | UIView 基类 + VStack/HStack 工厂函数 + `Body()` 组件约定（Elm/Flutter 风格函数调用） |

### 1.2 后置（不在本规划）

- XAML 类独立标记语言（用户明确不要；声明式走宿主语言语法糖）
- 保留模式 Widget 框架（Qt/GTK 类，复杂度 100k+ 行不成比例）
- Linux 后端（依赖 ELF 输出，阶段 9 后评估）
- trailing lambda / 类型扩展（`50.vp`）/ `@State` 宏（仓颉式 eDSL 完整体验，编译器远期增强）
- 多视口 / docking / 表格 / 动画系统（参照 ImGui 分期，v2 议题）

### 1.3 动机

- **编译器能力展示**：UI 是用户可见产出，比自举更能直观验证 import/类库/泛型/委托全链路；
- **精准暴露短板**：UI 开发过程反推编译器需补什么（本轮已定位参数上限、序列化门禁两项）；
- **生态位**：Cocoa 定位系统级语言，工具/调试器/仪表盘类 UI 是其主要场景，立即模式恰好最优。

---

## 2. 范式调研结论（为何立即模式）

### 2.1 三范式实现复杂度（行业数据）

| 范式 | 参照实现 | 代码量 | 需要的编译器特性 | Cocoa 覆盖 |
|------|---------|--------|----------------|-----------|
| **立即模式** | microui（C89）≈1.1k 行；Nuklear ≈18k 行；Dear ImGui ≈30k+ 行 | 最小 | 函数/数组/基本类型即可 | ✅ 100% |
| 保留模式 | Qt ≈5M 行；Fyne ≈200k 行 | 极大 | struct/泛型/闭包/OOP 全家桶 | ⚠️ 部分（无 struct） |
| 声明式 DSL | Slint ≈200k 行（自含 DSL 编译器） | 极大 | 宏/元编程/绑定引擎 | ❌ |

### 2.2 新系统语言趋势

Rust→egui（立即）、Go→Gio（立即）、Zig→DVUI（立即）、C→Nuklear（立即）。新语言首个成熟 GUI 库几乎清一色立即模式。

### 2.3 仓颉 eDSL 调研（声明式远期方向）

仓颉声明式 UI 的干净语法依赖：**trailing lambda**（层级描述，官方口径省 70% 代码）、命名参数（Cocoa ✅ 已有）、类型扩展（`50.vp`）、省略 `new`、`@State` 宏 + property 代理。Cocoa 短期用**函数调用 + getter/setter lambda** 达到 Elm/Flutter 级体验（阶段 5），trailing lambda 等列为编译器远期增强。

---

## 3. 总体架构

```
┌──────────────────────────────────────────────┐
│ 声明式语法糖（阶段 5，函数调用风格）           │
│   VStack / HStack / Body() 组件约定           │
├──────────────────────────────────────────────┤
│ System.UI（立即模式核心）— 独立 .coa 库       │
│   ImGui / ImGuiIO / DrawList / ID / Storage  │
│   Widgets / Style / UI 句柄(WindowHandle…)   │
├──────────────────────────────────────────────┤
│ 渲染后端（GDI 轮询架构，IL/Native 双后端统一） │
├──────────────────────────────────────────────┤
│ Handle 类型（System.Core）+ 编译器互操作增强  │
└──────────────────────────────────────────────┘

依赖方向：声明式 → System.UI → System.Core（单向，禁止反向）
```

## 4. Handle 类型系统（System.Core）

### 4.1 归属依据

Handle 是**通用资源原语**非 UI 专属：System.IO FileStream 内部存 FD、未来 System.Net Socket 同需；.NET 对齐 `System.IntPtr` 位于 `System.Runtime`；System.Core 随 `SystemLibrary` 自动加载零配置。UI 专用句柄（WindowHandle/DCHandle/GdiObjectHandle）**不放 Core**（方案 B 下 UI 类型归 UI 库，依赖单向）。

### 4.2 目录

```
src/Cocoa.SDK/System.Core/Handle/
├── Handle.co              # 基类
├── FileHandle.co          # 文件句柄
└── ProcessHandle.co       # 进程句柄
```

### 4.3 API 定义

```cocoa
namespace System
{
    class Handle
    {
        public var Raw: long

        constructor(value: long) { this.Raw = value }

        static function FromPtr(ptr: long): Handle { return new Handle(ptr) }
        static function Null(): Handle { return new Handle(0) }

        function IsNull(): bool { return this.Raw == 0 }
        function IsNotNull(): bool { return this.Raw != 0 }
        function ToLong(): long { return this.Raw }
        function ToInt(): i32 { return this.Raw as i32 }
        function Equals(other: Handle): bool { return this.Raw == other.Raw }
        function GetHashCode(): i32 { return this.Raw as i32 }
        // ToString 保守实现：Int64ToString 拼 "Handle(0x" + hex + ")"（不依赖未验证的 {x:X} 格式符）
    }
}
```

类型化句柄（FileHandle 增 `Path: string`/`IsOpen()`；ProcessHandle 增 `ProcessId: i32`/`IsValid()`；UI 句柄在 System.UI 中同样继承 Handle）。

### 4.4 `ToInt()` 适用范围（API 文档必须注明）

- USER/GDI 句柄（HWND/HDC/HBRUSH）：x64 上是**符号扩展的 32 位值**，ToInt 截断往返安全；
- kernel 句柄（HANDLE/文件 FD）：完整 64 位指针，**禁止 ToInt 截断**，一律 ToLong。

### 4.5 既有 import 的修正方向

所有 Win32 指针/句柄参数与返回值统一 `long`（`GetModuleHandleW(name: i32): long` 等）；阶段 0a 落地时顺带修正 samples/Interop 既有 `i32` 句柄声明并补双后端 e2e。

---

## 5. System.UI 库设计

### 5.1 定位

| 属性 | 决策 |
|------|------|
| 位置 | `src/Cocoa.UI/`（与 Cocoa.Cs/Cocoa.SDK 平级，独立仓库候选体） |
| 产物 | `System.UI.coa`（OutputType=Cocoa），**不进 libs/**（方案 B，§7） |
| 命名空间 | `System.UI`（核心）/ `System.UI.Backends`（Win32 import） |
| 依赖 | `<Reference Include="../Cocoa.SDK/out/System.Core.coa" />` |
| 后端 | IL 完整功能（CLR 编组 string/float）；Native 简化版（int/long，无 float/string） |

### 5.2 目录结构

```
src/Cocoa.UI/
├── System.UI.coproj
├── ImGui.co                    # 核心入口：NewFrame/Begin/End/Render + Widget 静态门面
├── ImGuiIO.co                  # 输入状态（鼠标/键盘/显示尺寸/字符流）
├── ImGuiStyle.co               # 主题 + ImGuiCol 枚举（Dark/Light/Classic 预设）
├── ImGuiWindow.co              # 窗口状态（pos/size/scroll/cursor/StateStorage）
├── ImGuiLayout.co              # 布局引擎（cursor 推进/ItemSize/ItemAdd/SameLine/Group）
├── ImGuiID.co                  # FNV-1a 哈希 + ID 栈（PushID/PopID/##id 约定）
├── ImGuiDrawList.co            # 顶点/索引/命令列表（平行数组模拟 vector）
├── ImGuiStorage.co             # 开放寻址 hash map（int/bool/float 三视图）
├── Handles.co                  # WindowHandle/DCHandle/GdiObjectHandle extends System.Handle
├── Widgets/                    # Text/Button/Checkbox/SliderFloat/SliderInt/InputText/
│                               # ProgressBar/Separator/SameLine/CollapsingHeader/TreeNode/ScrollBar
├── Backends/
│   ├── Win32Imports.co         # IL 版 import 声明（string/float 可用，句柄统一 long）
│   ├── Win32NativeImports.co   # Native 版 import 声明（全 int/long，阶段 4 依赖参数上限增强）
│   ├── Win32Window.co          # RegisterClass/PeekMessage 轮询循环/输入采集
│   └── Win32GDIBackend.co      # 双缓冲渲染（CreateCompatibleDC + BitBlt）+ DrawList→GDI 翻译
└── Syscall/
    └── UISyscall.co            # 字体测量等底层声明
```

### 5.3 核心 API（节选）

```cocoa
namespace System.UI
{
    class ImGui
    {
        static function NewFrame(io: ImGuiIO): void
        static function Render(): ImGuiDrawData

        static function Begin(name: string): bool
        static function End(): void

        static function Text(text: string): void
        static function Button(label: string): bool
        static function Checkbox(label: string, storage: ImGuiStorage, id: i32): bool
        static function SliderFloat(label: string, storage: ImGuiStorage, id: i32,
                                     min: f32, max: f32): f32
        static function SliderInt(label: string, storage: ImGuiStorage, id: i32,
                                   min: i32, max: i32): i32
        static function ProgressBar(fraction: f32): void
        static function Separator(): void
        static function SameLine(): void
        static function CollapsingHeader(label: string): bool
        static function TreeNode(label: string): bool
        static function TreePop(): void

        static function IsItemHovered(): bool
        static function BeginChild(id: string, w: f32, h: f32, flags: i32): bool
        static function EndChild(): void

        static function PushStyleColor(idx: i32, r: f32, g: f32, b: f32, a: f32): void
        static function PopStyleColor(count: i32): void

        static function CalcTextSize(text: string): f32
        static function GetFrameCount(): i32
    }
}
```

ID 系统：`ID = FNV1a(label, seed=ID栈顶)`；支持 `"Label##hidden"`（同文案多实例）与 ID 栈（PushID/PopID）。状态存储：per-window `ImGuiStorage`（id→int/bool/float），Checkbox/Slider/TreeNode 等持久状态经此读写（ImGui 同构）。

### 5.4 import 声明规范

- **所有指针/句柄参数一律 `long`**（修正审查发现的 i32/long 混用）；
- IL 后端：`charset = unicode`，`string` 参数直传（CLR 编组 LPWSTR）；
- Native 后端：文本走 `i32` 传 UTF-16 缓冲指针（`StringToBytes` 系原语 + HeapAlloc 缓冲）；
- MSG/POINT 等可写结构：`HeapAlloc` 分配、`long` 传址、完成后 `HeapFree`。

### 5.5 示例语法约束（保守写法）

- 插值格式符仅使用已验证集（`{x,10}`/`{x:F2}` 等）；hex 用字符串拼接；
- lambda 用显式参数 `{ x => ... }`，不使用 `_` 占位符（未验证语法）；
- 方法组→delegate（`Button("OK", OnClick)`）已验证可用。

---

## 6. Win32 后端：轮询架构

### 6.1 为何无回调

WNDPROC 需要原生函数指针回调；Cocoa 双后端均无可靠路径（IL 的 delegate→函数指针编组未经 emitter 支持，native 无回调机制）。立即模式 UI 本就适合轮询架构（输入每帧采样）。

### 6.2 架构

```
窗口创建：
  wndprocAddr = GetProcAddress(GetModuleHandleW("user32.dll"), "DefWindowProcW")
  RegisterClassExW(... lpfnWndProc = wndprocAddr ...)   // 消息全交 DefWindowProc
  CreateWindowExW(...) + ShowWindow

每帧循环：
  while PeekMessageW(msgBuf, 0, 0, 0, PM_REMOVE):        // 自取消息并派发（标题栏系统按钮可用）
      if msg == WM_QUIT → 退出
      if msg == WM_CLOSE → 退出（宿主先释放后端）
      TranslateMessage(msgBuf)                            // WM_CHAR 进队供 ImGuiIO 消费
      DispatchMessageW(msgBuf)                            // 最小化/最大化/关闭/拖动交 DefWindowProc
  GetCursorPos + ScreenToClient → io.MouseX/Y
  GetAsyncKeyState(VK_LBUTTON...) → io.MouseButtonDown[]
  WM_CHAR 队列 → io.AddInputCharacter
  QueryPerformanceCounter → DeltaTime

  ImGui.NewFrame(io) → 用户 UI 代码 → ImGui.Render()
  GDI 双缓冲：CreateCompatibleDC/Bitmap → 遍历 DrawCmd
    （FillRect/Rectangle/TextOutW/SetTextColor/SetBkMode）→ BitBlt 到屏幕
```

### 6.3 后端能力矩阵

| 功能 | IL 后端 | Native 后端 |
|------|---------|------------|
| 窗口/消息/输入 | 完整 Win32 API（string/long/float） | 同 API，全 int/long 参数 |
| 文本 | string 参数（CLR 编组） | i32 传 UTF-16 缓冲指针 |
| 滑块 | SliderFloat | SliderInt |
| 布局精度 | f32 亚像素 | int 像素级 |
| 主题 | RGBA f32 → packed ABGR | packed ABGR 直传 |
| 依赖 | .NET Framework 4.x 运行时 | 零依赖原生 PE |

---

## 7. 分发模型（方案 B）

**决策**：System.UI.coa **不复制进** `src/Cocoa.Cs/libs/`（否则会被 `SystemLibrary.LoadCore()` 的 `System*.coa` 枚举自动加载，与「显式 Reference」语义冲突）。

```xml
<!-- 用户项目 .coproj -->
<ItemGroup>
  <Source Include="*.co" />
  <Reference Include="../../../src/Cocoa.UI/System.UI.coproj" />
</ItemGroup>
```

- 构建链已有支撑：`.coa` 引用 → 语义合并（native 静态链接）/ 动态链接托管包装（IL）；CopyLocal 复制到输出目录；
- 需验证点（阶段 1 spike）：多库拓扑（refcod）+ 同名检测在 samples 相对路径下正常；
- 未来独立仓库：`git mv` `src/Cocoa.UI` 即可，`.coproj` 结构不变（.NET+WPF 同构模型）。
- 实现现状（2026-12）：构建产物在 `bin/<配置>/System.UI.coa`（`bin/` 不入库）；示例工程已改为 `<Reference Include="../../../../src/Cocoa.UI/System.UI.coproj" />` 项目引用。

---

## 8. 实现阶段

| 阶段 | 内容 | 前置 | 工作量 |
|------|------|------|--------|
| **0a** | Handle 类型（System.Core/Handle/）+ spike：① `extends` 继承链经 `.coa` 静态链接在 native 下验证（M19 理论支持无 UI 实例）；② long 参数/返回值 import 双后端 e2e | **`.coa` 序列化门禁扩展**（带属性实例类/含 body 静态类入库，见 §11 R1） | 1-2 天（门禁另计） |
| **0b** | 编译器增强：native extern 参数上限 7→12+（x64 寄存器 4+栈；x86 栈压入，扩 PushSysCallArg 路径）+ 12 参 stdcall e2e（x86/x64） | — | 1-2 天 |
| **1** | System.UI 基础框架 + GDI 轮询后端 + BasicUI 最小 demo（里程碑：窗口/双缓冲/Begin-End/Text/Button/点击动作）—— ✅ 已完成（§13） | 0a/0b | 1-2 周 |
| **2** | 完整控件集（Checkbox/Slider/InputText/ProgressBar/Separator/SameLine/CollapsingHeader/TreeNode/Child 滚动）—— ✅ 已完成（§14） | 1 | 1-2 周 |
| **3** | 主题系统（Dark/Light/Classic + PushStyleColor/Var）+ AdvancedUI demo—— ✅ 已完成（§15） | 2 | 1 周 |
| **4** | Native 后端适配（Win32NativeImports + SliderInt + 手动 UTF-16）+ NativeUI demo—— ✅ 已完成（§16；改以编译器自动编组替代 Win32NativeImports） | 0b + 3 | 3-5 天 |
| **5** | 声明式语法糖（UIView/VStack/HStack/Body() 约定/getter-setter lambda 双向绑定）—— ✅ 已完成（§17；UIView/Body + VStack/HStack/Group/Panel 组合子；双向绑定以 `gui.Storage` 承载） | 3 | 1-2 周 |
| **6** | Linux 跨平台（ELF 输出后：SDL2/OpenGL 后端） | 编译器 ELF | 远期 |

执行纪律沿用仓库惯例：每步独立提交 + 全量测试绿 + 文档回填（§10）。

---

## 9. 示例项目

```
samples/Samples/UI/
├── BasicUI/      # IL 后端：窗口+文本+按钮+复选框+滑块；.coproj 显式 Reference System.UI.coa
├── AdvancedUI/   # 多窗口 + 主题切换 + 折叠标题 + 树 + 滚动区 + 进度条
└── NativeUI/     # -b native --platform x64；简化控件集（Text/Button/Checkbox/SliderInt/Separator）
```

BasicUI 骨架（保守语法）：

```cocoa
using System
using System.UI

function Main(): i32
{
    var io = new ImGuiIO()
    var storage = new ImGuiStorage(64)
    // Win32 窗口 + PeekMessage 轮询循环（Backends.Win32Window）
    while Win32Window.Pump(io)
    {
        ImGui.NewFrame(io)
        if ImGui.Begin("Cocoa.UI Demo")
        {
            ImGui.Text("Welcome to Cocoa.UI!")
            ImGui.Separator()
            if ImGui.Button("Click Me")
            {
                Console.WriteLine("Button clicked!")
            }
            ImGui.SameLine()
            ImGui.Checkbox("Enable", storage, 1)
            ImGui.SliderFloat("Value", storage, 2, 0.0, 100.0)
        }
        ImGui.End()

        var drawData = ImGui.Render()
        Win32GDIBackend.Present(drawData)
    }
    return 0
}
```

---

## 10. 测试与文档计划

| 类别 | 内容 |
|------|------|
| e2e（阶段 0a） | long 参数/返回值 import ×IL/Native ×x86/x64；Handle 基础行为 |
| e2e（阶段 0b） | 12 参数 stdcall extern ×x86/x64（栈传参正确性） |
| 序列化 | 门禁扩展后：带属性实例类 / 含 body 静态类 `.coa` 往返 |
| UI 冒烟 | 离屏 DC（CreateCompatibleDC）headless 渲染 DrawList 比对（CI 无窗口可跑） |
| 单元 | FNV-1a 哈希 / ImGuiStorage 往返 / 布局 cursor 推进 |
| 文档 | `docs/UI库手册.md`（新）；`docs/标准库API参考.md`（Handle）；`samples/README.md`（3 示例）；`docs/互操作手册.md`（long 句柄规范 + 参数上限变更）；`CHANGELOG.md` |

---

## 11. 风险与边界

| # | 风险 | 等级 | 缓解 |
|---|------|------|------|
| R1 | **`.coa` 序列化门禁**：带属性实例类/含 body 静态类暂不可入库（2026-09-06 已知边界，System.IO 库曾因此撤回）——Handle/System.UI 类直接命中 | 🔴 阶段 0a 硬前置 | 与「流式库」前置项同源，优先扩门禁（属性实例类 + 构造器 body 序列化）；门禁未扩前 Handle 只能以源文件形式进编译测试，不入 `.coa` |
| R2 | native extern 7 参数上限阻塞 CreateWindowExW(12 参) | 🔴 阶段 4 硬前置 | 阶段 0b 编译器增强（已拍板） |
| R3 | WNDPROC 无回调路径 | 🟡 已消解 | 轮询架构（§6），双后端统一 |
| R4 | `extends` 经 `.coa` 在 native 静态链接下未实测 | 🟡 | 阶段 0a spike 先行；不通过则 Handle 族降级为「每后端伴生声明」 |
| R5 | 无 struct → API 参数冗长（x1,y1,x2,y2） | 🟡 | 接受（struct 明确不做，类替代）；阶段 5 声明式缓解 |
| R6 | GDI 性能（CPU 绘制，无硬件加速） | 🟡 | 双缓冲 + 脏区域；工具类 UI 规模够用；远期 OpenGL 后端 |
| R7 | native 无 float/string 参数 | 🟢 | SliderInt + UTF-16 手动缓冲（既有原语） |
| R8 | 语法细节未验证（`{x:X}` 格式符、`_` lambda） | 🟢 | 示例保守写法（§5.5）；spike 顺带确认 |

---

## 12. 决策记录（ADR）

| # | 决策 | 依据 | 日期 |
|---|------|------|------|
| A1 | UI 范式 = **立即模式**；XAML 式标记语言不采用；保留模式不采用 | 实现复杂度 1.1k vs 100k+ 行；Cocoa 特性覆盖度 100%；新系统语言趋势（egui/Gio/DVUI/Nuklear） | 2026-09-08 |
| A2 | 声明式走**宿主语言语法糖**（函数调用 + 组件约定），远期对齐仓颉 eDSL（trailing lambda/类型扩展为编译器增强项） | 仓颉白皮书：eDSL 优于独立 DSL；Cocoa 无宏/resultBuilder，但函数调用已达 Elm/Flutter 级体验 | 2026-09-08 |
| A3 | **Handle 置 System.Core**；UI 专用句柄归 System.UI | 通用资源原语（IO/Net 复用）；.NET IntPtr 同构；依赖单向 | 2026-09-08 |
| A4 | **分发方案 B**：Reference 显式引入，不进 libs/（避免 SystemLibrary 自动枚举吞并） | 真独立库语义；.NET+WPF 同构；`git mv` 即可分仓 | 2026-09-08 |
| A5 | **无回调轮询架构**（DefWindowProc 地址 + PeekMessage + GetAsyncKeyState） | 双后端无可靠函数指针回调路径；立即模式输入本就每帧采样 | 2026-09-08 |
| A6 | 编译器前置增强两项：**native extern 参数上限 7→12+**；**`.coa` 序列化门禁扩展** | CreateWindowExW 12 参硬需求；Handle/实体类入库硬前置（与流式库前置项同源） | 2026-09-08 |
| A7 | UI 库位置 **`src/Cocoa.UI/`**（与 Cocoa.Cs/SDK 平级），开发期同仓库，成熟后可分仓 | 编译器快速迭代期分仓同步成本高；发布 v1.0 后再评估 | 2026-09-08 |

---

## 13. 实施记录（阶段 1，2026-09-13）

**已完成**：`src/Cocoa.UI/`（`System.UI.coproj`，OutputType=Cocoa，产物 `out/System.UI.coa`，方案 B 不进 libs/）——ImTypes/ImGuiID/ImGuiStorage/ImGuiStyle/ImGuiIO/ImGuiWindow+Layout/ImGuiDrawList + ImGui 门面 + `Backends/`（Win32Imports/Win32Window/Win32GDIBackend）+ `samples/Samples/UI/BasicUI`。

**实施偏离（与 §5/§6 设计的差异，均有客观约束）**：

1. **窗口用内建 `STATIC` 类，未走 `RegisterClassExW`**：`WNDCLASSEX` 需要结构体指针，而语言暂无可寻址/内存写原语，且无 string→指针；`CreateWindowExW(lpClassName: string, ...)` 可直建顶层窗口（probe 验证 hwnd/DC/GetClientRect 正常），故采用。
   ~~副作用：无 `DispatchMessage`，关闭按钮不触发 → **ESC 退出**（`PeekMessage` 仅检 WM_QUIT）。~~
   **2026-12-09 修复**：`STATIC` 的 `WM_NCHITTEST` 返回 `HTTRANSPARENT`，标题栏按钮收不到点击；改用内建 `BUTTON` 类（WndProc 不接管非客户区）+ 补 `DispatchMessageW`，最小化/最大化/关闭/拖动与 Alt+F4 生效；`WM_CLOSE` 由宿主先释放后端再销毁。ESC 仍可退出。
2. **ImGui 为实例上下文（`new ImGui(cap, storageCap)`），非静态门面**：规避静态字段不确定性；API 形态与 §5.3 基本一致（`gui.Begin/Text/Button/...`）。
3. **值表达**：无 `^`/`~` 运算符依赖——XOR 用 `a|b-a&b`，清位用减法；无参数赋值（IL 发射器限制）→ 构造器改用局部。
4. **文本**：DrawList 增文本命令缓冲；GDI `TextOutW` 渲染；宽度用 8px/字符近似（无字库度量）。
5. **三角形**：GDI 无单色三角原语 → `Polygon` + 生成期单色画刷（矩形同色故无失真）。
6. **构建/分发**：BasicUI `build.cmd` 先建 System.UI 再建应用；`.coa` 未提交（`*.coa` 忽略），依赖现建。

**为支撑本阶段落的编译器修复**（各自独立提交）：
- `.coa` 门禁放行跨库 cod 基类；IL 跨库 `.ctor` 链解析；派生类不重列基类已实现接口（1a）。
- `.coa` 值编解码补 u32/f32 常量；求值器值类型数组默认零值；`.coa` 读侧字段/属性类型**延后解析**（前向引用）；体读侧成员赋值支持变量目标；**IL 支持 `f32[]`**（1b/1c 前置）。

**已知限制 / 后置**：
- 仅 IL 后端（`net48`）；Native 后端为阶段 4。
- 控件为最小集（Text/Button/Checkbox/SliderFloat/ProgressBar/Separator/SameLine）；完整控件集/主题切换/声明式语法糖属阶段 2/3/5。
- 输入仅鼠标位置/按键/三键；键盘字符流/滚动/窗口缩放未接。

---

## 14. 实施记录（阶段 2，2026-09-13）

**目标**：完整控件集 + 子区域滚动 + 键盘输入 + 综合示例。

**已完成（三个独立提交）**：

1. **2a 控件扩充** — `ImGui` 增 `Indent/Unindent`（`_indent` + `ItemX/ItemY` 辅助）、`Spacing`、`Dummy`、`TextColored`、`SliderInt`、`CollapsingHeader`（状态持久）、`TreeNode/TreePop`（展开自动缩进）；抽出 `Clicked/Fraction/DrawTrack` 复用。`UiCoreTests.ImGui_Widgets_Evaluator`。
2. **2b InputText + 键盘** — `ImGuiIO` 增字符队列（`AddInputCharacter/CharAt/CharCount/ClearChars`）；`ImGui.InputText`：点击聚焦、消费本帧字符、退格、`maxLen` 限制、聚焦高亮；内部扁平 `char[]` 缓冲经 `System.Syscall.StringSyscall.StringFromChars` 构造显示串。`Win32Window.Pump`：`MSG` 缓冲扩至 48 字节、`TranslateMessage`、`WM_CHAR → io`。`UiCoreTests.ImGui_InputText_Evaluator`。
3. **2c Child 滚动 + 裁剪** — `ImGuiDrawList` 增 `SetClipRect/ClearClip`（`AddRectFilled` 轴对齐裁剪、`AddText` 越界剔除）；`ImGui.BeginChild/EndChild`（子窗口独立游标/裁剪、滚轮滚动、滚动量经 storage 持久、`Render` 清零滚轮）；暴露 `Storage`。`Win32Window.Pump`：`WM_MOUSEWHEEL(0x020A) → io.MouseWheel`（wParam 高字）。`UiCoreTests.ImGui_ChildScrollClip_Evaluator`。

**2d 综合示例** — `samples/Samples/UI/AdvancedUI/`（`AdvancedUI.coproj`/`main.co`/`build.cmd`）：左右双 Child 面板布局（导航树 + 内容区）、运行期深/浅主题切换（`Style.MakeDark/MakeLight`）、计数器 + 进度条 + 滑块 + InputText + 12 行可滚动列表。与 BasicUI 一样先建 System.UI 再建应用。

**（阶段 2 期间未新增编译器修复——阶段 1 前置修复已足够。）**

**已知限制（阶段 2 后）**：
- 文本宽度仍为 8px/字符近似；无字库度量/换行。
- 裁剪为整图元轴对齐裁剪（矩形精确；文本按行 y 越界剔除，非逐像素）。
- 滚轮仅在 Child 内生效一次/帧（`Render` 清零）；无窗口缩放、无 `PushStyleColor/Var`、无 `ID栈(PushID/PopID)`。
- 无多窗口浮动/停靠；`Begin` 仅单根窗口。

---

## 15. 实施记录（阶段 3，2026-09-13）

**目标**：主题系统（Dark/Light/Classic + PushStyleColor/PushStyleVar）+ AdvancedUI。

**已完成（单次提交）**：

- `ImGuiStyle`：新增 `MakeClassic()`（Dear ImGui Classic 风：黑底灰阶控件）+ `ImGuiStyleVar` 枚举（`Alpha`/`FramePaddingX/Y`/`ItemSpacingX/Y`/`FrameRounding`）。
- `ImGui`：样式栈 `PushStyleColor/PopStyleColor`（颜色 LIFO 覆盖，`ColorOf` 自栈顶向下查找）、`PushStyleVar/PopStyleVar`（`VarOf` 同理，`ImGuiStyleVar` 参数）。全部 `ColorOf`/`VarOf` 替换了原先对 `_style` 的直接读取，控件即时响应覆盖。
- `AdvancedUI`：主题按钮三态循环 Dark→Light→Classic；计数为正时 `PushStyleColor` 高亮计数文本。
- 测试 +1：`ImGui_PushStyle_Evaluator`（推入红文本色/加宽 ItemSpacing，校验 DrawList 文本色取覆盖值、弹出后回落；Classic WindowBg=黑）；全量 **53484** 通过 / 1 跳过。
- 文档：`docs/UI库手册.md`（组件表/示例/限制）、本 §15、CHANGELOG。

**已知限制（阶段 3 后）**：
- `Alpha` 变量已登记但后端未应用全局透明度（需在 GDI 输出叠加 alpha，后续）。
- 颜色覆盖按 `ImGuiCol` 索引；`PushStyleColor` 无「按枚举重载」——传 i32 颜色槽位。
- 无 `PushID/PopID` ID 栈；无多窗口。

---

## 16. 实施记录（阶段 4，2026-09-13）

**目标**：System.UI 在 native 后端可用 + NativeUI demo。

**关键决策偏离**：原计划新增 `Win32NativeImports` 并在库内手动做 UTF-16 转换。实际改为**在 native 代码生成器统一编组 extern 实参**，从而**同一份 `System.UI` 源码/`.coa` 同时供 IL 与 native 后端消费**，无需后端专属 import 层或简化控件集。

**编译器改动（提交 42321f9）**：
- `MirToLir` `EmitExternCall`：先求值并编组全部实参，再统一 `SetArg`——修复中途运行时调用覆盖已就位 extern 参数的问题（12 参 `CreateWindowExW` 曾因此失败）。
- `string` 实参 → null 结尾 `LPCWSTR`：新增运行时 `ExternWidePtr0..3`（4 个独立 32KB 编组缓冲，同一次调用多个 string 参数互不覆盖）。
- 值类型数组实参 → 元素区指针（`base+8`，跳过 4 字节长度 + 8 字节对齐头）。
- e2e：`GetModuleHandleW(string)`、`CreateWindowExW`（12 参 / 2 string）原生通过。

**命名对齐 WinForms（提交 b6f3543）**：`Text→Label`、`TextColored→LabelColored`、`InputText→TextBox`、`Checkbox→CheckBox`、`SliderInt→TrackBar`、`SliderFloat→TrackBarFloat`、`CollapsingHeader→GroupBox`、`TreeNode/TreePop→TreeView/EndTreeView`、`BeginChild/EndChild→BeginPanel/EndPanel`；`Button`/`ProgressBar`/`Separator`/布局辅助不变。

**示例（2d）**：`samples/Samples/UI/NativeUI/`（`NativeUI.coproj`/`main.co`/`build.cmd`，`-b native --platform x64`）：Label/Button/CheckBox/TrackBar/TrackBarFloat/ProgressBar/GroupBox/Panel 最小集；与 BasicUI 同类项并额外演示原生窗口 + 渲染循环。

**验证**：BasicUI 与 NativeUI 均原生构建成功且进入「窗口 + GDI 渲染循环」（轮询存活、无异常）；`UiCoreTests` 5 例绿；编译器全量 **53486** 通过 / 1 跳过。

**已知限制（阶段 4 后）**：
- extern 编组目前覆盖 `string` 与值类型数组；`string[]`/引用类型数组、结构体按值尚未编组。
- native 与 IL 共用同一控件集（未做简化子集）；`Alpha` 仍未由后台应用。
- 原生 exe 为无签名构建，部分杀软环境会拦截（本地测试目录运行正常）。

---

## 17. 实施记录（阶段 5，2026-09-13）

**目标**：声明式语法糖（`UIView` + `Body()` 约定 + `VStack`/`HStack` 组合子）；顺带把控件实现拆为一控件一文件。

**新增编译器前提（提交 A）**——阶段 5 用 lambda 在**库外**组合界面，暴露并修复三处编译器缺口：
1. `.coa` 函数类型零参数反解：写侧零参写作 `fnty{;void}`，读侧误把空首段当类型解析 → 跳过空段（`CoaSerializer.Resolve.cs`）。
2. `.coa` 方法虚/抽象/重写/密封位缺失 → 跨库派生 `override` 解析失败。`fn` 段新增 `virt:/abs:/ovr:/seal:`（旧文件缺省 false 兼容；`CoaSerializer.Symbols.cs`/`Read.cs`）。
3. 闭包环境类两处：同一宿主函数多个 lambda 捕获同名变量 → 环境类重复字段（`AddField` 去重）；lambda 体入 `functionBodies` 时未 Lower（结构化 `if` 使 IL/native 抛错）→ 补 `Lowerer.Lower`。（`CocoaBinder.Expressions.cs`/`CocoaBinder.cs`；注：原"漂移护栏同步 CSharpBinder.*"随 2026-09-13 去 C# 方言已撤销。）

**声明式层（提交 B）**：`Declarative.co`（`UIView.Body(gui)` 虚方法 + `Ui.VStack/HStack/Group/Panel/Render`）；`ImGui.BeginHorizontal/EndHorizontal` 与 `ImGuiWindow.Horizontal`（水平布局：`ImGuiLayout.ItemSize` 水平分支）；`UiCoreTests.ImGui_Declarative_Evaluator`（UIView 子类 + 嵌套 lambda：文本计数与同行断言）。示例 `samples/Samples/UI/DeclarativeUI`。

**一控件一文件（提交 B）**：`ImGui` 改 `partial class`，核心留 `ImGui.co`，控件移至 `Widgets/`（Label/Button/CheckBox/TrackBar/ProgressBar/Separator/TextBox/GroupBox/TreeView/Layout）；`.coa` 与求值器（测试 `CoreSources` 目录发现）均验证通过。

**验证**：System.UI（IL `.coa`）构建；BasicUI/AdvancedUI/DeclarativeUI（IL）与 NativeUI（native）构建并进入窗口渲染循环；`UiCoreTests` 7 例、漂移护栏绿；编译器全量见 CHANGELOG。

**已知限制（阶段 5 后）**：
- lambda 内不支持访问 `this` 字段（捕获 `this` 尚未支持）→ 跨帧状态经 `gui.Storage` 或宿主局部。
- `override` 依赖 `.coa` 新增虚位字段；**旧 `.coa` 需重建**方能跨库 override（`libs/*.coa` 已随构建重建）。
- 双向绑定经 `Storage`（非 getter/setter lambda 属性代理）；`@State`/trailing lambda 仍为编译器远期项。
- 组合子为保序立即模式（无保留树/差异更新）。

## 18. 实施记录（S1 渲染抽象，2026-12-09）

**目标**：引入 Avalonia 式渲染分层（渲染抽象 / 显示列表 / 平台窗口 / 后端回退），自研实现，
不引入 Avalonia/WPF 运行时依赖；先落地「渲染抽象 + GDI 参考实现」，行为零变化。

**新增**（`src/Cocoa.UI/`）：
- `Rendering/RenderBackendKind.co`、`Rendering/RenderOptions.co`、`Rendering/IRenderTarget.co`、`Rendering/IRenderBackend.co`；
- `Backends/GdiRenderBackend.co`（`IRenderBackend` → `Win32GDIBackend` 适配）、`Backends/Win32RenderTarget.co`；
- `Win32GDIBackend` 保留低层 API（兼容入口），行为不变。

**编译器前提（Cs 发射器补齐自定义接口跨 `.coa` 消费）**：
1. `IlEmitter.ToIlType`：库接口仅 BCL 同名者重定向 TypeRef，用户自定义接口落本程序集 TypeDef；
2. `InterfaceImpl`：用户接口指向 TypeDef（BCL 接口仍指向 TypeRef）；
3. `CoaLibraryCompiler`：库内 abstract/接口方法补发 MethodDef（abstract virtual newslot）；
4. 成员调用对 `.coa` 重建符号做「宿主类型全名 → 程序集」兜底，合成库 MemberRef。

**渲染修复**：GDI `Polygon` 缺省 `BLACK_PEN` 会给每个三角形描边，矩形（两三角形）共享对角边显形；
`Present` 选入 `NULL_PEN`（库存对象 8）关闭描边。

**验证**：System.UI 重建 0 error/warning；四样例（IL net48 ×3 + native x64 ×1）重建启动、
窗口截图确认无斜线；`UiCoreTests` 7/7（新增 `RenderBackend_Contract_Evaluator`）；
CodeAnalysis 2016/2016、Integration 291/291、CodeGen 1146/1146。

**后续**：S2 `IPlatformWindow`/`UiHost`；S3 `System.UI.Skia`（x64 + x86）。native 后端
「库接口实现」vtable 需在 S2 前评估（详见渲染计划 §9.7）。

## 19. 实施记录（S2 平台窗口 + UiHost，2026-12-09）

**目标**：把样例里的「建窗 / 消息泵 / 双缓冲 / 退出清理」收进库，提供 WinForms 风格的
`Application.Run(new Form())` 等价入口；同时保留低层循环作为兼容路径。

**新增**（`src/Cocoa.UI/`）：
- `Platform/IPlatformWindow.co`：`Create/Pump/Width/Height/NativeHandle/Sleep/Destroy`；
- `Platform/UiHost.co`：主循环（Pump → NewFrame → 视图 → 呈现 → Sleep）+ Resize 检测 + 清理，
  持有 `ImGui`/`ImGuiIO` 并暴露 `Gui`/`IO` 属性；
- `Backends/Win32PlatformWindow.co`：包装 `Win32Window`，每帧刷新客户区尺寸；
- `Backends/DesktopHost.co`：`Run` / `RunWith`（Win32 + GDI + 默认深色清屏）；
- `Backends/ImGuiHosting.co`：`ImGui.Run(title, w, h, view)` 一行入口（委托 `DesktopHost`）。

**示例**：

```cocoa
class Form extends UIView
{
    public override function Body(gui: ImGui): void { gui.Label("Hello") }
}

function Main(): i32 { return ImGui.Run("Demo", 640, 420, new Form()) }
```

**native 修复**：库内对未在本模块实例化的类型做虚调用时（`UiHost` → `view.Render` → 虚 `Body`），
`_virtualSlots` 缺根导致 `System.UI.Native.dll` 生成失败；`EmitLoadVirtualFunctionPointer`
改为追加槽（既有槽号不变）。遗留：跨模块虚槽表统一（S3 前置）。

**验证**：BasicUI 迁移后行数 ~80 → ~55，窗口/控件/ESC 一致；AdvancedUI/DeclarativeUI/NativeUI
旧路径正常；`UiCoreTests` 8/8（新增 UiHost 循环契约）；CodeAnalysis 2017/2017、
CodeGen 1146/1146、Integration 292/292、SelfHosting 295/295（9 跳过）。

## 20. 实施记录（S3 Skia 软件后端 + 真实文本度量，2026-12-09）

**目标**：在 S1/S2 分层上接入第一个真实光栅后端 Skia（软件 raster）；IL 样例默认 Skia、
缺 DLL/初始化失败回退 GDI；同时把文本从 8px/字符近似升级为真实字库度量。

**新增库 `src/Cocoa.UI.Skia/`**：
- `SkiaImports.co`：`libCocoaUISkia.dll` stdcall 声明（create/resize/begin/draw_vertices/draw_text/present/measure/set_font_size）；
- `SkiaRenderBackend.co`：`IRenderBackend` 实现（DIB 32bpp BGRA top-down + `sk_surface_new_raster_direct`；
  `sk_canvas_draw_vertices` / text blob；`TryCreate` 失败回退 GDI）；
- `SkiaTextEngine.co`：`ITextEngine`（`sk_font_measure_text`，与绘制同字体）；
- `SkiaHost.co`：`Run` / `RunWith`（Win32 + Skia 默认 + GDI 回退 + `UiHost`）。

**文本层（System.UI）**：`Text/ITextEngine.co`、`Text/ApproximateTextEngine.co`、
`Backends/GdiTextEngine.co`；`ImGui.TextEngine` 属性 + `MeasureText` 分派；`IRenderBackend.TextEngine()`；
`UiHost` 在 `Initialize` 成功后注入。`ImGuiDrawList` 增加 `U(i)/V(i)` 与
`CopyVertexData`/`CopyIndexData` 批量访问器，Skia 后端一帧一次跨界取数。

**原生资产（方案 A 入库）**：`native/skia_shim.c` + `native/skia_shim.def`；
SkiaSharp **2.88.9** 的 `win-x64/win-x86/libSkiaSharp.dll`；两套 `libCocoaUISkia.dll`；
`LICENSE-SkiaSharp.txt` / `THIRD-PARTY-NOTICES-SkiaSharp.txt` / `SHA256SUMS.txt` / `README.md`；
`tools/build-ui-shim.cmd`（x64 MinGW；x86 zig / `python -m ziglang` / i686 MinGW）。
x86 链接 `.def` 以输出无 stdcall `@N` 修饰的导出名（Cocoa `import`/`GetProcAddress` 按裸名查找）。

**S3 暴露并补齐的跨库消费编译器缺口**：
1. `.coa` 写侧不复制引用库的类/函数（`ContainingLibrary` 过滤，空串兼容）——修双库同引用
   时的 `Ambiguous owner-class method`；
2. 读侧接口成员以 fn 条目符号替换 `methods:` 签名占位符——修方法翻倍与跨库调用键前缀漂移；
3. 库校验/发射仅统计本库源码类（注入类不参与可序列化校验/容器集）；
4. `InterfaceImpl` 对「依赖库用户接口」指向 `[X.Managed]` TypeRef——否则 CLR 不认实现，
   接口调用 `EntryPointNotFoundException`；
5. 跨库 coa 实例/接口调用改 `callvirt`（原 `call` 对接口非法 → `BadImageFormatException`）；
6. 消费方为跨库 extern 宿主类补 P/Invoke TypeDef 时补 `Extends`（Object/ValueType）——
   否则 `TypeLoadException: parent does not exist`；
7. `<Content Include="...">` 支持项目目录外的字面文件（样例共享原生资产）。

**样例**：BasicUI / AdvancedUI / DeclarativeUI 改用 `SkiaHost.Run`（默认 Skia，缺 DLL/初始化失败
回退 GDI）；AdvancedUI 状态收进 `UIView` 字段；NativeUI 保持 native + GDI（跨模块虚槽表未统一，
Skia native 后置）。

**验证**：System.UI / System.UI.Skia 0/0；四样例构建启动，IL 三例截图与 GDI 基线一致
（抗锯齿/圆角/渐变）；x64/x86 shim 冒烟（measure=37.6 + present/resize）；`UiCoreTests` 9/9
（新增 `TextEngine_And_DrawList_Bulk_Evaluator`）；CodeAnalysis 2018/2018、CodeGen 1146/1146、
Integration 292/292、SelfHosting 304 项 295 通过 / 9 跳过。

**后续**：S4 离屏渲染/MemoryRenderTarget；native 侧跨模块虚槽表统一后再启用 Skia。
