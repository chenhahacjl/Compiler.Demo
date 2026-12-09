# Cocoa System.UI 手册（立即模式 UI 库，阶段 5）

> 状态：✅ 阶段 5（2026-09-13）——完整控件集 + 输入/滚动 + 主题/样式栈 + WinForms 命名 + **声明式语法糖（UIView/Body + VStack/HStack 组合子）**；IL 与 native 双后端可用；控件实现按 WinForms 惯例**一控件一文件**（`Widgets/*.co`，`partial class ImGui`）。
> 设计依据：[`docs-dev/plan/UI库规划.md`](../docs-dev/plan/UI库规划.md)；相关：[`docs/互操作手册.md`](互操作手册.md)。

## 1. 定位与分发

`System.UI` 是独立 `.coa` 库（**方案 B**：不复制进 `src/Cocoa.Cs/libs/`，用户项目显式引用），位于 `src/Cocoa.UI/`，与 `src/Cocoa.Cs`、`src/Cocoa.SDK` 平级。产物：`src/Cocoa.UI/bin/<配置>/System.UI.coa`（`bin/` 不入库；推荐直接引用 `.coproj` 由构建系统解析）。

```xml
<!-- 用户项目 .coproj -->
<ItemGroup>
  <Source Include="*.co" />
  <Reference Include="../../../../src/Cocoa.UI/System.UI.coproj" />
</ItemGroup>
```

构建顺序：先 `cocoa build -p src/Cocoa.UI/System.UI.coproj`，再构建应用（参见 `samples/Samples/UI/BasicUI/build.cmd` 与 `samples/Samples/UI/AdvancedUI/build.cmd`）。

## 2. 快速上手

### 2.1 一行启动（推荐，WinForms 风格）

`ImGui.Run` 把建窗、消息泵、双缓冲、退出清理都收进库里，只需描述界面：

```cocoa
using System
using System.UI

class DemoForm extends UIView
{
    public override function Body(gui: ImGui): void
    {
        gui.Label("Hello")
        if gui.Button("Click Me") { Console.WriteLine("clicked") }
        gui.SameLine()
        gui.CheckBox("Enable", 1)          // 第二参 = 持久状态 id
        gui.TrackBarFloat("Value", 2, f32(0.0), f32(100.0))
        gui.ProgressBar(f32(0.35))
    }
}

function Main(): i32
{
    return ImGui.Run("Demo", 640, 420, new DemoForm())   // 等价 WinForms Application.Run(new Form())
}
```

返回码：`0` 正常退出（ESC/窗口消失）、`1` 建窗失败、`2` 渲染后端初始化失败。
需要自定义容量/后端时用 `DesktopHost.RunWith(title, w, h, view, options, capacity, storageCapacity)`。

### 2.2 低层循环（兼容路径）

需要自己控制窗口/输入/呈现时，可直接用原语（与历史样例一致）：

```cocoa
using System
using System.UI
using System.UI.Backends

function Main(): i32
{
    var gui = new ImGui(4096, 64)          // 顶点/索引容量, 状态存储容量
    var io = new ImGuiIO()
    let hwnd = Win32Window.Create("Demo", 640, 420)
    if hwnd == 0 { return 1 }

    let memDC = Win32GDIBackend.CreateBuffer(hwnd, 640, 420)
    var running = true
    while running
    {
        running = Win32Window.Pump(io, hwnd)   // 采样输入；ESC/窗口消失 → false
        io.NewFrame(f32(0.016))

        gui.NewFrame(io)
        if gui.Begin("Demo", f32(10.0), f32(10.0), f32(620.0), f32(400.0))
        {
            gui.Label("Hello")
            if gui.Button("Click Me") { Console.WriteLine("clicked") }
            gui.SameLine()
            gui.CheckBox("Enable", 1)          // 第二参 = 持久状态 id
            gui.TrackBarFloat("Value", 2, f32(0.0), f32(100.0))
            gui.ProgressBar(f32(0.35))
        }
        gui.End()

        let dl = gui.Render()
        Win32GDIBackend.Present(hwnd, memDC, dl, 640, 420, ImGuiStyle.Abgr(30, 30, 30, 255))
        Win32Window.Sleep(16)
    }

    Win32GDIBackend.DestroyBuffer(memDC)
    Win32Window.Destroy(hwnd)
    return 0
}
```

退出：轮询架构无 `DispatchMessage`，窗口关闭按钮不触发；**按 ESC 退出**。

控件/输入/子区域补充示例（**控件命名参照 WinForms**）：

```cocoa
gui.TrackBar("Count", 3, 0, 20)                 // WinForms TrackBar（整型滑动）
gui.GroupBox("Advanced", 10)                    // WinForms GroupBox（可折叠，状态持久）
if gui.TreeView("Options", 11) { gui.Label("child item"); gui.EndTreeView() }  // WinForms TreeView

var name = gui.TextBox("Name", 20, 32)          // WinForms TextBox：点击聚焦、输入、返回文本
gui.Label("Hello, " + name)

if gui.BeginPanel(30, f32(300.0), f32(80.0))    // WinForms Panel：可滚动子区（滚轮）
{
    gui.Label("line 1")
    gui.Label("line 2")
}
gui.EndPanel()

gui.PushStyleColor(0, ImGuiStyle.Abgr(230, 120, 60, 255))  // 临时文本色
gui.Label("highlighted")
gui.PopStyleColor()
gui.PushStyleVar(ImGuiStyleVar.ItemSpacingY, f32(12.0))
gui.Label("loose spacing")
gui.PopStyleVar()
```

### 控件命名对照（WinForms）

| System.UI（现行） | WinForms 对应 | 说明 |
|-------------------|---------------|------|
| `Button` | Button | 同 |
| `Label` / `LabelColored` | Label（ForeColor） | 带色变体对应 ForeColor |
| `TextBox` | TextBox | 单行输入 |
| `CheckBox` | CheckBox | 同 |
| `TrackBar` / `TrackBarFloat` | TrackBar | WinForms TrackBar 为整型；`TrackBarFloat` 为浮点扩展 |
| `ProgressBar` | ProgressBar | 同 |
| `GroupBox` | GroupBox | 可折叠分组 |
| `TreeView` / `EndTreeView` | TreeView / TreeNode | 节点区域 |
| `BeginPanel` / `EndPanel` | Panel | 子区域（裁剪 + 滚动） |
| `Separator` | —（无对应控件） | 分隔线，保留 |
| `SameLine` / `Indent` / `Spacing` / `Dummy` | FlowLayoutPanel 等布局能力 | 布局辅助，保留 |

## 3. 组件

| 组件 | 说明 |
|------|------|
| `ImGui` | 立即模式门面：`NewFrame`/`Begin`/`End`/`Render` + 控件（`Label`/`LabelColored`/`Button`/`CheckBox`/`TrackBar`/`TrackBarFloat`/`ProgressBar`/`Separator`/`SameLine`/`Dummy`/`Spacing`/`Indent`/`Unindent`/`GroupBox`/`TreeView`/`EndTreeView`/`TextBox`/`IsItemHovered`）+ 子区（`BeginPanel`/`EndPanel`）+ 样式栈（`PushStyleColor`/`PopStyleColor`/`PushStyleVar`/`PopStyleVar`） |
| `ImGuiIO` | 每帧输入：`MouseX/Y`、`SetMouseButton`/`IsMouseDown`、`SetKeyDown`/`IsKeyDown`、`MouseWheel`、字符队列（`AddInputCharacter`/`CharAt`/`CharCount`/`ClearChars`）、`DisplayWidth/Height`、`DeltaTime` |
| `ImGuiStorage` | id→i32/bool/f32 持久状态（`GetInt/SetInt` 等；控件第二参为 id） |
| `ImGuiStyle` | 颜色（`ImGuiCol` + `Abgr` 打包）+ 间距/圆角；预设 `MakeDark()`/`MakeLight()`/`MakeClassic()`（可运行期切换） |
| `ImGuiStyleVar` | 可临时覆盖的样式变量枚举（`FramePaddingX/Y`、`ItemSpacingX/Y`、`FrameRounding`、`Alpha`） |
| `ImGuiDrawList` | 顶点/索引 + 文本命令缓冲；`SetClipRect`/`ClearClip` 轴对齐裁剪 |
| `ImTypes` | `ImVec2`/`ImVec4` 值类型 |
| `ImGuiID` | FNV-1a 标签哈希（32 位，i32 承载） |
| `ImGuiWindow`/`ImGuiLayout` | 窗口状态 + cursor 推进 |

> 可见性约定（对齐 C#）：引用类型（`ImGuiIO`/`ImGuiWindow`/`ImGuiStyle` 等）的对外状态以 **属性** 暴露，字段仅内部使用；纯静态载体声明为 `static class`；值类型 `ImVec2`/`ImVec4` 按 C#/Dear ImGui 惯例保留公开字段。

## 4. 后端（Win32，GDI 轮询）

| 类 | 职责 |
|----|------|
| `Win32Window` | 低层工具：`Create`（内建 `STATIC` 类）/`Pump`（PeekMessage + 光标/按键/字符/滚轮采样）/`Destroy`/`Now`/`Sleep` |
| `Win32GDIBackend` | 低层工具：`CreateBuffer`/`Present`（memDC 双缓冲 + Polygon/TextOutW + BitBlt）/`DestroyBuffer` |
| `Win32Imports` | user32/kernel32/gdi32 extern 声明（句柄统一 `nint`） |

### 4.1 渲染抽象（`System.UI.Rendering`）

分层对齐 Avalonia 的"渲染接口 ↔ 平台实现"，自研实现、无外部运行时依赖：

| 类型 | 职责 |
|------|------|
| `IRenderBackend` | 后端生命周期：`Initialize` / `Resize` / `BeginFrame` / `Submit(drawList)` / `EndFrame` / `Dispose` |
| `IRenderTarget` | 呈现目标（窗口句柄/尺寸/刷新），后端只依赖此接口 |
| `RenderOptions` | 后端选择（`Backend`）、清屏色等初始化参数 |
| `RenderBackendKind` | `Gdi` / `Skia` 后端标识 |
| `GdiRenderBackend` | `IRenderBackend` 的 GDI 参考实现（复用 `Win32GDIBackend`） |
| `Win32RenderTarget` | `IRenderTarget` 的 Win32 窗口实现 |

> S1 阶段：抽象已落地、GDI 后端可用；Skia 后端（S3）后续接入。
> `Win32GDIBackend` 保持原签名作为兼容入口与低层工具，`GdiRenderBackend` 在其上做接口适配。

### 4.2 平台窗口与宿主（`System.UI.Platform` / `System.UI.Backends`）

| 类型 | 职责 |
|------|------|
| `IPlatformWindow` | 平台窗口抽象：`Create`/`Pump`/`Width`/`Height`/`NativeHandle`/`Sleep`/`Destroy` |
| `Win32PlatformWindow` | `IPlatformWindow` 的 Win32 实现（包装 `Win32Window`，每帧刷新客户区尺寸） |
| `UiHost` | 应用宿主：Pump → NewFrame → 视图 → 呈现 → Sleep；负责 Resize 与清理，暴露 `Gui`/`IO` 属性 |
| `DesktopHost` | 桌面默认组合（Win32 窗口 + GDI 后端 + `UiHost`）：`Run` / `RunWith` |
| `ImGui.Run` | 一行入口，等价 `DesktopHost.Run`（WinForms `Application.Run` 风格） |

> `UiHost` 只依赖 `IPlatformWindow`/`IRenderBackend` 抽象；Win32/GDI 的具体组装在 `DesktopHost`，
> 保证核心 `ImGui`/`Widgets` 不引用 Win32。

**双后端**：同一份 `System.UI`（`.coa`）同时供 `-b dotnet`（IL, `net48`）与 `-b native --platform x64` 使用。native 侧由代码生成器自动编组 extern 实参：`string → LPCWSTR`、值类型数组 → 元素区指针（无需后端专属 import 层）。示例见 `samples/Samples/UI/{BasicUI,AdvancedUI,NativeUI}`。

## 5. 已知限制

- 文本宽度按 **8px/字符** 近似；无字库度量、无自动换行。
- 裁剪为**整图元轴对齐**（矩形精确；文本按行 y 越界剔除，非逐像素）。
- 滚轮仅在 `BeginPanel` 内生效（每帧一次，`Render` 清零）；无窗口缩放。
- 样式栈为 LIFO 覆盖（`PushStyleColor`/`PushStyleVar` 不跨帧）；`ImGuiStyleVar.Alpha` 已登记但当前扁平渲染后端未应用全局透明度。
- 无 `PushID/PopID` 的 ID 栈；`Begin` 仅单根窗口，无多窗口浮动/停靠。
- 无消息 `DispatchMessage`：窗口关闭按钮无效，用 ESC 退出。
- native extern 编组覆盖 `string` 与值类型数组；`string[]`/引用类型数组、结构体按值尚未编组。
- native 共享库模式下，库内对「库自身未实例化的类型」做虚调用（如 `UIView.Body`）依赖 vtable
  追加槽；跨模块虚槽表统一前，仅建议在单模块/合并构建中使用，S3 前补齐。
- 值表达式约束：不使用 `^`/`~` 运算符与参数赋值（当前实现以等价写法规避）。

## 6. 综合示例

- `samples/Samples/UI/BasicUI/`：最小示例，已迁移到 `ImGui.Run` 一行入口（`DemoForm` + 一行 `Main`）。
- `samples/Samples/UI/AdvancedUI/`：工具栏（计数/重置/主题三态切换 Dark→Light→Classic）+ 左右双 `BeginPanel` 面板（导航 `TreeView`/`GroupBox` + 内容区控件）+ 进度条/滑块/`TextBox` + 12 行可滚动日志列表；计数为正时以 `PushStyleColor` 高亮。
- `samples/Samples/UI/NativeUI/`：`-b native --platform x64` 最小示例（Label/Button/CheckBox/TrackBar/TrackBarFloat/ProgressBar/GroupBox/Panel）。
- `samples/Samples/UI/DeclarativeUI/`：声明式示例（见 §7）。

构建见各目录 `build.cmd`。

## 7. 声明式语法糖（阶段 5）

**组件约定**：`UIView` 基类，子类重写 `Body(gui)` 描述界面，框架每帧调用；`Ui` 静态组合子以 lambda（`() => { ... }` / `(x: T) => ...`，Cocoa 函数类型 `() -> void`）组织层级（Elm/Flutter 风格）。

```cocoa
class CounterForm extends UIView
{
    public override function Body(gui: ImGui): void
    {
        Ui.VStack(gui, () => {
            gui.Label("title")
            Ui.HStack(gui, () => {
                if gui.Button("Add") { gui.Storage.SetInt(99, gui.Storage.GetInt(99, 0) + 1) }
                gui.Label("clicks = " + gui.Storage.GetInt(99, 0).ToString())
            })
            Ui.Group(gui, "Details", 2, () => {
                Ui.Panel(gui, 3, f32(300.0), f32(70.0), () => {
                    gui.Label("line 1")
                    gui.Label("line 2")
                })
            })
        })
    }
}

// 宿主循环内：form.Render(gui) 或 Ui.Render(gui, form)
```

| 组合子 | 说明 |
|--------|------|
| `Ui.VStack(gui, body)` | 垂直堆叠（默认逐行） |
| `Ui.HStack(gui, body)` | 水平堆叠（body 内控件持续同行，经 `ImGui.BeginHorizontal/EndHorizontal`） |
| `Ui.Group(gui, label, id, body)` | GroupBox 展开时缩进渲染 body |
| `Ui.Panel(gui, id, w, h, body)` | 可滚动 Panel 包裹 body |
| `Ui.Render(gui, view)` | 调用 `view.Body(gui)` |

> 状态一致性：lambda 捕获的是 `gui`；跨帧状态用 `gui.Storage`（或视图字段——注意当前编译器不支持在 lambda 内访问 `this` 字段，需经局部/Storage）。

## 8. 代码组织（一控件一文件）

`ImGui` 为 `partial class`，核心（生命周期/内部辅助）在 `ImGui.co`，各控件独立成文件（`System.UI.coproj` 已含 `Widgets/*.co`）：

```
src/Cocoa.UI/
├── ImGui.co                 # 核心：私有字段/属性/ctor/NewFrame/Render/Begin/End/Panel/样式栈/内部辅助
├── Declarative.co           # UIView + Ui 组合子
└── Widgets/
    ├── Label.co             # Label / LabelColored
    ├── Button.co            # Button
    ├── CheckBox.co          # CheckBox
    ├── TrackBar.co          # TrackBar / TrackBarFloat
    ├── ProgressBar.co       # ProgressBar
    ├── Separator.co         # Separator
    ├── TextBox.co           # TextBox
    ├── GroupBox.co          # GroupBox
    ├── TreeView.co          # TreeView / EndTreeView
    └── Layout.co            # SameLine/Spacing/Dummy/Indent/Unindent
```
