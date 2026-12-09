# Cocoa System.UI 手册（立即模式 UI 库，阶段 5）

> ⚠️ **R5c（2026-12-09）起即时控件 API 已删除**：`Widgets/*.co`（Label/Button/TextBox/CheckBox/
> TrackBar/ProgressBar/GroupBox/TreeView/Separator）、`Declarative.co`（UIView/Ui）、`UiHost`、
> `SkiaHost` 不再存在。**控件请使用保留式 `RetainedUI手册.md`**；本手册保留的
> `ImGui`/`ImGuiDrawList`/样式/输入/后端章节仅作为底层渲染设施参考。

> 状态：✅ 阶段 5（2026-09-13）——完整控件集 + 输入/滚动 + 主题/样式栈 + WinForms 命名 + **声明式语法糖（UIView/Body + VStack/HStack 组合子）**；IL 与 native 双后端可用；控件实现按 WinForms 惯例**一控件一文件**（`Widgets/*.co`，`partial class ImGui`）。后续切片：U1 焦点/键盘/文本编辑、U2 自动布局容器（VBox/HBox/ScrollView）、U3 golden/输入回放测试、U1c 剪贴板/水平滚动、U1d IME 组合输入。**保留式（WPF 风格）新架构见 `RetainedUI手册.md`（R1 已落地，将全量替换本手册的即时控件 API）。**
> 渲染分层：S1 抽象 + GDI、S2 平台宿主 + 一行入口、**S3 Skia 软件后端 + 真实文本度量**（2026-12-09）。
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

S3 起推荐 `SkiaHost.Run`：一行完成建窗、消息泵、双缓冲、退出清理，默认 **Skia 软件光栅**；
`cocoa_ui_skia.dll` / `libSkiaSharp.dll` 缺失或初始化失败时自动回退 GDI。只需描述界面：

```cocoa
using System
using System.UI
using System.UI.Skia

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
    return SkiaHost.Run("Demo", 640, 420, new DemoForm())   // 等价 WinForms Application.Run(new Form())
}
```

返回码：`0` 正常退出（ESC/窗口消失）、`1` 建窗失败、`2` 渲染后端初始化失败。
需要自定义容量/后端时用 `SkiaHost.RunWith`（Skia 默认）或
`DesktopHost.RunWith(title, w, h, view, options, capacity, storageCapacity)`（GDI）。

**部署**：`SkiaHost` 需要 exe 同目录有 `cocoa_ui_skia.dll` 与 `libSkiaSharp.dll`（见 §4.3）。
GDI-only 用户继续用 `ImGui.Run`（`DesktopHost`），无需任何原生资产。

**无控制台窗口**：在 `.coproj` 的 Output 组加 `<Subsystem>Windows</Subsystem>`（默认为 `Console`）。
native exe 与托管 exe/apphost 都会写入 PE 子系统 2；不设置时双击启动会先弹黑色控制台窗口。

```xml
<!-- 引用 System.UI.Skia + 部署 x64 原生资产 -->
<ItemGroup>
  <Reference Include="../../src/Cocoa.UI/System.UI.coproj" />
  <Reference Include="../../src/Cocoa.UI.Skia/System.UI.Skia.coproj" />
</ItemGroup>
<ItemGroup>
  <Content Include="../../src/Cocoa.UI.Skia/native/win-x64/cocoa_ui_skia.dll" CopyToOutput="true" />
  <Content Include="../../src/Cocoa.UI.Skia/native/win-x64/libSkiaSharp.dll" CopyToOutput="true" />
</ItemGroup>
```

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

退出：**ESC** 退出；消息经 `DispatchMessageW` 派发后，标题栏关闭按钮 / Alt+F4 也可正常退出。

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

布局为逐项自动换行：每个控件在绘制前落位（未声明 `SameLine` 则从新行开始），因此行尾控件不会溢到上一行；
多行网格可在行末调用 `gui.NewLine()` 显式换行。

### 布局容器

```cocoa
// 垂直容器：固定宽、高度 <= 0 时按内容自适应（带 ContainerPadding）
gui.BeginVBox(40, f32(300.0), f32(0.0))
gui.Label("first")
gui.Label("second")
gui.EndVBox()

// 水平容器：固定宽高，ContainerSpacing 为列距，子项自左向右
gui.BeginHBox(41, f32(360.0), f32(40.0))
gui.Button("OK")
gui.Button("Cancel")
gui.EndHBox()

// 滚动容器 = BeginPanel 语义别名（裁剪 + 滚轮，id 持久滚动位置）
if gui.BeginScrollView(42, f32(300.0), f32(90.0))
{
    gui.Label("line 1")
    gui.Label("line 2")
}
gui.EndScrollView()
```

- 容器可任意嵌套（内部用窗口栈保存父窗口，最多 16 层）；`End*` 后把容器整体尺寸回报给父布局，后续控件自然换到下一行。
- 裁剪改用 `ImGuiDrawList.PushClipRect/PopClipRect` 保存/恢复栈（最多 16 层），嵌套 Panel/容器互不覆盖。
- 容器内边距/列距见 `ImGuiStyleVar.ContainerPadding`（默认 8）与 `ImGuiStyleVar.ContainerSpacing`（默认 8）。
- 声明式封装：`Ui.VBox(gui, w, body)`、`Ui.HBox(gui, w, h, body)`、`Ui.ScrollView(gui, id, w, h, body)`。

### 焦点与键盘

```cocoa
if gui.KeyPressed(13) { /* Enter 边沿 */ }
if gui.KeyDown(16) { /* Shift 按住 */ }

gui.Button("OK")                      // 鼠标点击 / 获得焦点后 Enter·Space 均返回 true
gui.ButtonID(1001, "OK")              // 显式 id（跨帧稳定、同名按钮不冲突）
gui.PushID(7)                         // 给嵌套控件加作用域，GetID(label) 叠加栈顶
gui.Label("scoped")
gui.PopID()

if gui.IsFocused(1001) { /* 焦点环由控件自动绘制 */ }
gui.SetFocus(0)                       // 清除焦点
```

- Tab / Shift+Tab 按控件登记顺序移动焦点；焦点 id 不在本帧列表时自动回退。
- 可聚焦控件：`Button/ButtonSized/CheckBox/TrackBar/TrackBarFloat/TextBox`；`Focus` 颜色见 `ImGuiCol.Focus`。
- `TextBox`：点击聚焦并按点击位置落光标；Left/Right/Home/End、Shift 选择、Backspace/Delete、Ctrl+A；Enter/Esc 结束编辑。
- 剪贴板：`Ctrl+C/Ctrl+X/Ctrl+V`（由宿主注入 `IClipboard`；桌面宿主自动用 `Win32Clipboard`，未注入时静默降级）。
- IME：Win32 后端把组合串写入 `ImGuiIO.CompositionText/CompositionCaret`，TextBox 在光标处绘制组合预览（下划线）
  并显示组合内光标；结果串逐字符进入输入流。候选框定位（COMPOSITIONFORM/CANDIDATEFORM）暂不支持。
- 长文本超出输入框宽度时自动水平滚动，光标保持可见，文本/选区/光标/组合预览按输入框裁剪。
- 未接任何 `TextBox` 的字符帧末自动丢弃，不跨帧累积。

### 控件命名对照（WinForms）

| System.UI（现行） | WinForms 对应 | 说明 |
|-------------------|---------------|------|
| `Button` / `ButtonSized` | Button | `ButtonSized` 为固定尺寸按钮（网格/工具栏）；`ButtonID`/`ButtonSizedID` 用显式 id |
| `Label` / `LabelColored` | Label（ForeColor） | 带色变体对应 ForeColor |
| `TextBox` | TextBox | 单行输入（点击聚焦/光标/选区/剪贴板/水平滚动） |
| `CheckBox` | CheckBox | 同 |
| `TrackBar` / `TrackBarFloat` | TrackBar | WinForms TrackBar 为整型；`TrackBarFloat` 为浮点扩展 |
| `ProgressBar` | ProgressBar | 同 |
| `GroupBox` | GroupBox | 可折叠分组 |
| `TreeView` / `EndTreeView` | TreeView / TreeNode | 节点区域 |
| `BeginPanel` / `EndPanel` | Panel | 子区域（裁剪 + 滚动） |
| `Separator` | —（无对应控件） | 分隔线，保留 |
| `SameLine` / `NewLine` / `Indent` / `Spacing` / `Dummy` | FlowLayoutPanel 等布局能力 | 布局辅助，保留（`NewLine` 显式换行） |
| `BeginVBox` / `EndVBox` | FlowLayoutPanel（纵向） | 垂直布局容器（padding/自动高度） |
| `BeginHBox` / `EndHBox` | FlowLayoutPanel（横向） | 水平布局容器（列距 + 裁剪） |
| `BeginScrollView` / `EndScrollView` | ScrollableControl | 滚动容器（`BeginPanel` 别名） |

## 3. 组件

| 组件 | 说明 |
|------|------|
| `ImGui` | 立即模式门面：`NewFrame`/`Begin`/`End`/`Render` + 控件（`Label`/`LabelColored`/`Button`/`ButtonID`/`ButtonSized`/`CheckBox`/`TrackBar`/`TrackBarFloat`/`ProgressBar`/`Separator`/`SameLine`/`NewLine`/`Dummy`/`Spacing`/`Indent`/`Unindent`/`GroupBox`/`TreeView`/`EndTreeView`/`TextBox`/`IsItemHovered`）+ 焦点/键盘（`KeyDown`/`KeyPressed`/`IsFocused`/`SetFocus`/`FocusID`/`PushID`/`PopID`/`GetID`）+ 布局容器（`BeginHorizontal`/`EndHorizontal`、`BeginVBox`/`EndVBox`、`BeginHBox`/`EndHBox`、`BeginScrollView`/`EndScrollView`）+ 子区（`BeginPanel`/`EndPanel`）+ 样式栈（`PushStyleColor`/`PopStyleColor`/`PushStyleVar`/`PopStyleVar`）；`Clipboard` 属性注入 `IClipboard` |
| `ImGuiIO` | 每帧输入：`MouseX/Y`、`SetMouseButton`/`IsMouseDown`、`SetKeyDown`/`IsKeyDown`、`MouseWheel`、字符队列（`AddInputCharacter`/`CharAt`/`CharCount`/`ClearChars`）、IME 组合（`CompositionText`/`CompositionCaret`/`SetComposition`/`ClearComposition`）、`DisplayWidth/Height`、`DeltaTime` |
| `ImGuiStorage` | id→i32/bool/f32 持久状态（`GetInt/SetInt` 等；控件第二参为 id） |
| `IClipboard` / `Win32Clipboard` | 剪贴板抽象与 Win32 实现（CF_UNICODETEXT，UTF-8 转换）；桌面宿主自动注入 |
| `ImGuiStyle` | 颜色（`ImGuiCol` + `Abgr` 打包，含 `Focus` 焦点色）+ 间距/圆角；预设 `MakeDark()`/`MakeLight()`/`MakeClassic()`（可运行期切换） |
| `ImGuiStyleVar` | 可临时覆盖的样式变量枚举（`FramePaddingX/Y`、`ItemSpacingX/Y`、`FrameRounding`、`Alpha`、`ContainerPadding`、`ContainerSpacing`） |
| `ImGuiDrawList` | 顶点/索引 + 文本命令缓冲；`SetClipRect`/`ClearClip` 轴对齐裁剪，`PushClipRect`/`PopClipRect` 嵌套裁剪栈（16 层）；`Snapshot()` 确定性摘要 |
| `ImTypes` | `ImVec2`/`ImVec4` 值类型 |
| `ImGuiID` | FNV-1a 标签哈希（32 位，i32 承载） |
| `ImGuiWindow`/`ImGuiLayout` | 窗口状态 + cursor 推进 |

> 可见性约定（对齐 C#）：引用类型（`ImGuiIO`/`ImGuiWindow`/`ImGuiStyle` 等）的对外状态以 **属性** 暴露，字段仅内部使用；纯静态载体声明为 `static class`；值类型 `ImVec2`/`ImVec4` 按 C#/Dear ImGui 惯例保留公开字段。

## 4. 后端（Win32，GDI 轮询）

| 类 | 职责 |
|----|------|
| `Win32Window` | 低层工具：`Create`（内建 `BUTTON` 类，非客户区交给系统）/`Pump`（PeekMessage + TranslateMessage + DispatchMessageW + 光标/按键/字符/滚轮采样）/`Destroy`/`Now`/`Sleep` |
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
| `ITextEngine` | 文本度量抽象（`Measure(text)`）；GDI/Skia 后端各自提供实现 |
| `SkiaRenderBackend` | `System.UI.Skia` 的软件光栅实现（经 `cocoa_ui_skia.dll` → `libSkiaSharp`） |

> S1 抽象 + GDI 后端，S3 接入 Skia 软件后端；`RenderBackendKind.Skia` 已启用。
> `Win32GDIBackend` 保持原签名作为兼容入口与低层工具，`GdiRenderBackend` 在其上做接口适配。
> `UiHost` 在 `Initialize` 成功后把后端的 `TextEngine()` 注入 `ImGui`，控件/文本按真实字库度量。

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

### 4.3 Skia 软件后端（`System.UI.Skia`）

独立 `.coa` 库（`src/Cocoa.UI.Skia/`），依赖 `System.UI`，不污染 GDI-only 用户：

| 文件 | 职责 |
|------|------|
| `SkiaImports.co` | `cocoa_ui_skia.dll` 的 stdcall extern 声明（创建/尺寸/清屏/顶点/文本/呈现/度量） |
| `SkiaRenderBackend.co` | `IRenderBackend` 实现：DIB surface + `sk_canvas_draw_vertices` / text blob；`TryCreate` 失败回退 GDI |
| `SkiaTextEngine.co` | `ITextEngine`：`sk_font_measure_text`（与绘制同字体） |
| `SkiaHost.co` | 桌面便捷入口 `Run` / `RunWith`：Win32 窗口 + Skia（失败回退 GDI）+ `UiHost` |

**原生布局**（方案 A，二进制入库）：

```
src/Cocoa.UI.Skia/native/
├── skia_shim.c                 # 自研 C shim：LoadLibraryW("libSkiaSharp.dll") + GetProcAddress
├── skia_shim.def               # x86 导出名（去掉 stdcall @N 修饰）
├── win-x64/{cocoa_ui_skia.dll, libSkiaSharp.dll}
├── win-x86/{cocoa_ui_skia.dll, libSkiaSharp.dll}
├── LICENSE-SkiaSharp.txt / THIRD-PARTY-NOTICES-SkiaSharp.txt
├── SHA256SUMS.txt
└── README.md
```

- SkiaSharp 固定 **2.88.9**；shim 只按该版本 C ABI 取符号（无 Skia 头/SDK/导入库）。
- 管线：`CreateDIBSection`（32bpp BGRA，top-down）→ `sk_surface_new_raster_direct` →
  `canvas_clear` / `draw_vertices` / `draw_text` → `SetDIBitsToDevice`。
- 颜色：Cocoa `0xAABBGGRR` → Skia `0xAARRGGBB`。
- 构建：`tools\build-ui-shim.cmd`（x64 = MinGW gcc；x86 = `zig cc -target x86-windows-gnu`
  或 i686 MinGW，经 `MINGW32_BIN`）。x64/x86 各自部署对应 `win-*` 目录。
- 缺 DLL：`TryCreate` 用 `LoadLibraryW` 探测，失败直接返回 GDI（不抛异常）。

## 5. 已知限制

- 文本度量：经后端注入的 `ITextEngine` 取真实字库宽度（GDI `GetTextExtentPoint32W` /
  Skia `sk_font_measure_text`）；裸 `ImGui`（未接后端的求值器/单测）仍用
  `ApproximateTextEngine`（8px/字符）。无自动换行。
- 裁剪为**整图元轴对齐**（矩形精确；文本按行 y 越界剔除，非逐像素；Skia 后端沿用记录期剔除）。
- Skia 为**软件光栅**（无 GPU/VSync）；单批次索引上限 65535（`ImGuiDrawList` 默认容量安全）。
- native 后端启用 `System.UI.Skia` 仍受「跨模块虚槽表统一」约束（IL 后端已可用）；
  NativeUI 本轮保持 native + GDI，待虚槽表落地后再切 Skia。
- 滚轮仅在 `BeginPanel` 内生效（每帧一次，`Render` 清零）；窗口可缩放/最大化，客户区尺寸变化时后端重建缓冲。
- 样式栈为 LIFO 覆盖（`PushStyleColor`/`PushStyleVar` 不跨帧）；`ImGuiStyleVar.Alpha` 已登记但当前扁平渲染后端未应用全局透明度。
- `PushID/PopID` 提供嵌套作用域；`Begin` 仅单根窗口，无多窗口浮动/停靠。
- 文本输入暂未实现：IME 候选框定位（组合预览与结果串已支持，需真实 IME 环境验证）；剪贴板与长文本水平滚动已可用。
- 键盘操作按“本帧可见控件”登记：动态增删控件后焦点可能回退到 0；方向键调整滑块需重复按键（暂无按住连发）。
- 消息经 `PeekMessage → TranslateMessage → DispatchMessageW` 派发：标题栏最小化/最大化/关闭、非客户区拖动与 Alt+F4 生效；
  顶层窗口借用内建 `BUTTON` 类（其 WndProc 不接管非客户区，规避 WNDCLASSEX 指针），关闭按钮触发 `WM_CLOSE` 后由宿主先释放后端再销毁窗口；ESC 仍可退出。
- native extern 编组覆盖 `string` 与值类型数组；`string[]`/引用类型数组、结构体按值尚未编组。
- native 共享库模式下，库内对「库自身未实例化的类型」做虚调用（如 `UIView.Body`）依赖 vtable
  追加槽；跨模块虚槽表统一前，仅建议在单模块/合并构建中使用（Skia native 启用前置）。
- 值表达式约束：不使用 `^`/`~` 运算符与参数赋值（当前实现以等价写法规避）。

## 6. 综合示例

- `samples/Samples/UI/BasicUI/`：最小示例，`SkiaHost.Run` 一行入口（`DemoForm` + 一行 `Main`）。
- `samples/Samples/UI/AdvancedUI/`：工具栏（计数/重置/主题三态切换 Dark→Light→Classic）+ 左右双 `BeginPanel` 面板（导航 `TreeView`/`GroupBox` + 内容区控件）+ 进度条/滑块/`TextBox` + 12 行可滚动日志列表；计数为正时以 `PushStyleColor` 高亮；状态收进 `UIView` 字段，`SkiaHost.Run` 启动。
- `samples/Samples/UI/DeclarativeUI/`：声明式示例（见 §7，VBox/HBox/ScrollView 嵌套），`SkiaHost.Run` 启动。
- `samples/Samples/UI/Calculator/`：计算器示例，`ButtonSized` 组成 4×5 按钮网格，状态收进 `UIView` 字段；
  支持四则运算、百分比、正负号、退格、清除（`SkiaHost.Run` 启动，Skia 默认 / GDI 回退）。
  键盘：`0-9` / `.` / `+ - × ÷` / `Enter`（无焦点时等价 `=`）/ `Backspace` / `C` / `Shift+5`（%），`Tab` 在按钮间移动焦点。
  采用 WinForms 式三文件结构：`Program.co`（入口）+ `CalcForm.co`（状态/事件处理）+ `CalcForm.Design.co`
  （`BuildUI(gui)` 布局；立即模式下每帧调用，不是持久控件树）。
- `samples/Samples/UI/NativeUI/`：`-b native --platform x64` 最小示例（Label/Button/CheckBox/TrackBar/TrackBarFloat/ProgressBar/GroupBox/Panel）；保持 native + GDI。

构建见各目录 `build.cmd`。

## 7. 声明式语法糖（阶段 5）

**组件约定**：`UIView` 基类，子类重写 `Body(gui)` 描述界面，框架每帧调用；`Ui` 静态组合子以 lambda（`() => { ... }` / `(x: T) => ...`，Cocoa 函数类型 `() -> void`）组织层级（Elm/Flutter 风格）。

```cocoa
class CounterForm extends UIView
{
    public override function Body(gui: ImGui): void
    {
        Ui.VBox(gui, f32(560.0), () => {
            gui.Label("title")
            Ui.HBox(gui, f32(420.0), f32(44.0), () => {
                if gui.Button("Add") { gui.Storage.SetInt(99, gui.Storage.GetInt(99, 0) + 1) }
                gui.Label("clicks = " + gui.Storage.GetInt(99, 0).ToString())
            })
            Ui.Group(gui, "Details", 2, () => {
                Ui.ScrollView(gui, 3, f32(300.0), f32(110.0), () => {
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
| `Ui.VBox(gui, w, body)` | 垂直布局容器（padding，高度自适应） |
| `Ui.HBox(gui, w, h, body)` | 水平布局容器（ContainerSpacing 列距） |
| `Ui.ScrollView(gui, id, w, h, body)` | 滚动容器（裁剪 + 滚轮，id 持久滚动位置） |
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
├── Rendering/               # IRenderBackend/IRenderTarget/RenderOptions/RenderBackendKind
├── Platform/                # IPlatformWindow/UiHost
├── Text/                    # ITextEngine/ApproximateTextEngine
├── Backends/                # Win32/GDI 平台与后端、DesktopHost/ImGui.Run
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

src/Cocoa.UI.Skia/           # Skia 软件后端（独立库）
├── SkiaImports.co / SkiaRenderBackend.co / SkiaTextEngine.co / SkiaHost.co
└── native/                  # skia_shim.c + win-x64/win-x86 DLL + 许可/SHA256
```

## 9. 测试与 golden

`Cocoa.Tests.CodeAnalysis/UiCoreTests.cs` 以解释器直接运行 `src/Cocoa.UI` 源码 + 内联 `.co` 场景，
对比控制台输出（控件状态、布局、焦点、文本编辑等）。

- `ImGuiDrawList.Snapshot()`：确定性渲染摘要（顶点/索引/文本计数 + 坐标和 + 逐条文本），用于回归渲染结果。
- `ImGui_GoldenScene_Evaluator`：整屏控件场景的 golden（`Golden/ui-golden-scene.txt`）。
- `ImGui_InputReplay_Evaluator`：固定输入序列逐帧重放（Tab/Space/Enter/方向键/退格/Delete/字符），
  对比整条交互轨迹（`Golden/ui-input-replay.txt`）。
- `ImGui_Clipboard_Evaluator`：伪 `IClipboard` + Ctrl+A/C/X/V 组合，验证复制/剪切/粘贴与替换选区。
- `ImGui_TextBoxHorizontalScroll_Evaluator`：超宽文本滚动后首字符 x 偏移与裁剪。
- `ImGui_ImeComposition_Evaluator`：IME 组合预览位置（随光标偏移）与结果串插入。
- 更新 golden：`$env:COCOA_UI_UPDATE_GOLDEN="1"; dotnet test ... --filter "FullyQualifiedName~Golden|FullyQualifiedName~Replay"`；
  运行后检查 diff 再提交。
- 快照使用整数截断，避免浮点格式化差异；`DeltaTime` 默认 0，光标闪烁相位稳定。
