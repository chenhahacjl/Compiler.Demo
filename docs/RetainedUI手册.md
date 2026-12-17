# Retained UI 手册（WPF 风格，R7）

> 状态：R7 + **P2 渲染调度** + **P1 WinForms 类层次**（2026-12-10）——保留式控件树 +
> 输入控件 + 滚动容器（滚动条）+ 悬停提示 + 窗体设计器 + 布局（Grid / DockPanel /
> Margin / 对齐 / Min-Max）+ **Application/Dispatcher + 失效驱动渲染（OnDemand/Continuous）** +
> **ScrollableControl/ContainerControl 类层次、ActiveControl 焦点链、CreateParams/边框样式/窗口状态**。
> `ImGui`/`ImGuiDrawList`/平台/渲染后端保留为底层渲染与输入设施。

## 1. 架构

```
UIElement
 └─ Control
     └─ ScrollableControl（AutoScroll/AutoScrollMinSize/AutoScrollPosition）
         └─ ContainerControl（ActiveControl/SetActiveControl/ClearActiveControl）
             └─ Window（根，可挂 KeyHandler）

Window（根，可挂 KeyHandler）
  └─ Border（背景/边框/内边距）
       └─ StackPanel / Grid（纵向/横向/网格）
            ├─ TextBlock / Separator
            ├─ Button（Command）
            ├─ Slider / ProgressBar
            ├─ GroupBox（可折叠）
            └─ TreeView（树形导航）
```

- **保留对象树**：控件是长期存在的类实例，状态在字段里，不再靠 id + Storage。
  `Window` 本身也是 `Control`（WinForms/WPF 一致）：窗口尺寸复用 `UIElement.Width/Height`（f32，
  建窗时转 i32），`Window.Content` 作为视觉树唯一子元素挂到 `Children`。
- **布局**：`Measure(availableW, availableH)` 计算 `DesiredSize`；`Arrange(x, y, w, h)` 设置 `Bounds`
  并排列子元素；`Window` 在布局失效时统一触发。容器统一调用 `MeasureIn/ArrangeIn`
  以应用 `Margin` 与 `HorizontalAlignment/VerticalAlignment`（R5a）。
- **渲染**：`RenderTo(drawList)` 是宿主入口（构造 `RenderContext` 后走统一 `Render(ctx)`）；
  子类覆盖 `RenderCore` 绘制。`Render(ctx)` 按控件 `Bounds` 自动收窄**文本裁剪**：
  文字不会画出控件边界（WinForms 风格），边框/焦点框等装饰不受影响；
  `PushClip`（ScrollViewer/TextBox）与文本裁剪在 `AddText` 处求交后由 Skia 后端真正裁剪。
- **输入**：`Window.HandleInput(ImGuiIO)` 做命中测试、焦点、指针捕获、按键边沿；
  `Control` 提供 `OnPointerDown/Up`、`OnKeyPressed` 钩子。
- **宿主**：`System.UI.Application.Run(window, host)` 驱动消息循环（WPF/Avalonia 风格）：
  `Pump → Dispatcher.ProcessTimers/ProcessQueue → HandleInput → 仅在需要时 Render`；
  `IWindowHost` 抽象平台窗口 + 后端组合（`RetainedHost` 为其 Win32 实现），
  `System.UI.Skia.RetainedSkiaHost`（Skia 唯一渲染器）的 `Run(window)`
  只是 `Application.Run` 的便捷入口；缺失 Skia DLL 时明确报错退出，不再回退 GDI。
  默认 `RenderMode.OnDemand`：空闲不出帧，输入变化/失效/布局脏/系统重绘（WM_PAINT/WM_SIZE）
  才渲染；动画或实时缩放可切 `Continuous`。

## 2. 最小示例

```cocoa
using System
using System.UI
using System.UI.Controls
using System.UI.Skia

class Counter
{
    public field Value: i32
    public constructor() { Value = 0 }
}

class IncCommand extends ICommand
{
    private field _state: Counter
    private field _status: TextBlock

    public constructor(state: Counter, status: TextBlock)
    {
        _state = state
        _status = status
    }

    public function Execute(): void
    {
        _state.Value = _state.Value + 1
        _status.Text = "clicks = " + _state.Value.ToString()
    }
}

class MainWindow extends Window
{
    public constructor()
    {
        Title = "Retained UI"
        Width = 560
        Height = 360

        var root = new Border()
        root.Padding = f32(12.0)

        var panel = new StackPanel()
        panel.Orientation = Orientation.Vertical
        panel.Spacing = f32(8.0)

        var status = new TextBlock()
        status.Text = "clicks = 0"

        var state = new Counter()
        var button = new Button()
        button.Content = "Click Me"
        button.Command = new IncCommand(state, status)
        panel.Children.Add(button)
        panel.Children.Add(status)

        root.Content = panel
        Content = root
    }
}

function Main(): i32
{
    return RetainedSkiaHost.Run(new MainWindow())
}
```

## 3. 控件与 API

| 类型 | 说明 |
|------|------|
| `Window` | 根窗口：`Title/Width/Height`、`Content`、`Padding`、`Background`（继承自 `UIElement`）、`Style`、`ActiveControl/Focused/Hovered`、`CreateParams/FormBorderStyle/FormWindowState`、`KeyHandler`、`HandleInput`/`RenderTo`；`DpiScale`（只读 `DpiScale`）/`DpiChanged` 事件；渲染调度 `RenderMode`/`Invalidate`/`Update`/`Refresh`/`NeedsRender`/`MarkRendered`；对话框：`ShowDialog()`/`ShowDialog(owner)`、`DialogResult`、`Owner`、`AcceptButton`/`CancelButton`、`Close()`/`IsClosed()`；`SetFocused/ClearFocus` 为 `ActiveControl` 兼容别名 |
| `UIElement` | 视觉树基类：`Parent/Children/Bounds/DesiredSize/Name/Visible`、`Left/Top/Width/Height`（Canvas 布局用）、`Foreground/Background`（ABGR `i32`，`0` = 主题默认/透明）、`FontSize`（像素，`0` = 默认）、`TextColor/FontHeight/DrawText`（外观绘制辅助）、`Margin/HorizontalAlignment/VerticalAlignment`、`GridRow/GridColumn/GridRowSpan/GridColumnSpan`、`Measure/Arrange/MeasureIn/ArrangeIn/Render/HitTest/CollectFocus` |
| `Control` | 可交互：`Focusable/IsFocused/IsHovered/IsEnabled/Focus()`、`TabIndex`（Tab 键焦点顺序，0 起）、`FindForm()`/`FindContainerControl()`（沿 Parent 链）、指针/键盘钩子 |
| `ScrollableControl` | `Control` 派生：`AutoScroll`/`AutoScrollMinSize`/`AutoScrollPosition`（状态与失效语义，滚动执行由后续布局引擎/`ScrollViewer` 承担） |
| `ContainerControl` | `ScrollableControl` 派生：`ActiveControl`（唯一焦点源）、`SetActiveControl`/`ClearActiveControl`、`OnActiveControlChanged` 扩展点 |
| `Panel` | 默认容器：`DockStyle`/`Anchor` 布局（可实例化） |
| `StackPanel` | `Orientation`（纵向/横向）、`Spacing` |
| `Grid` | `RowDefinitions/ColumnDefinitions`（`GridLength`：Auto/Pixel/Star）、`AddRow/AddColumn`；子元素用 `GridRow/GridColumn/GridRowSpan/GridColumnSpan` 挂靠 |
| `DockPanel` | `LastChildFill`；子元素用 `Dock`（Left/Top/Right/Bottom）停靠 |
| `Thickness` | 四边外边距（`new Thickness(l,t,r,b)` / `Thickness.Uniform(v)`） |
| `Point` | 二维坐标（`X/Y`、`Point.Zero()`；`AutoScrollPosition` 等使用） |
| `CreateParams` | 建窗参数：`Caption/ClassName/Style/ExStyle/X/Y/Width/Height/ShowCmd`（均为属性） |
| `FormBorderStyle` | `None/FixedSingle/Fixed3D/FixedDialog/Sizable/FixedToolWindow/SizableToolWindow` |
| `FormWindowState` | `Normal/Minimized/Maximized`（映射 `ShowWindow` 的 1/2/3） |
| `Min/Max` | `UIElement.MinWidth/MinHeight/MaxWidth/MaxHeight`（0 = 不限制） |
| `ToolTip` | 任意 `UIElement.ToolTip`；悬停 0.5s 后在鼠标附近绘制 |
| `Border` | `Content`、`Padding`、`BorderColor`；`Background` 继承自 `UIElement` |
| `Viewbox` | 单子元素缩放容器：`Child`、`Stretch`（`None`/`Fill`/`Uniform`/`UniformToFill`，默认 `Uniform`）、`StretchDirection`（`Both`/`UpOnly`/`DownOnly`）；渲染/命中/输入按变换缩放并居中，超出边界裁剪 |
| `TextBlock` | `Text`；`Foreground/FontSize` 继承自 `UIElement` |
| `Button` | `Content`、`Click` 事件 `(Object, EventArgs)`、`PerformClick()`、`DialogResult`；点击/Enter/Space 触发；`Command` 仅旧文件兼容 |
| `DialogResult` | `None/OK/Cancel/Abort/Retry/Ignore/Yes/No`（数值与 WinForms 一致） |
| `TextBox` | `Text`/`MaxLength`/`TextChanged`；点击落位、拖选、方向键/Home/End、Shift 选择、Backspace/Delete、Ctrl+A/C/X/V、IME 组合预览、水平滚动 |
| `CheckBox` | `Content`/`IsChecked`/`CheckedChanged`；点击整行（含标签文字）或 Enter/Space 切换 |
| `RadioButton` + `RadioGroup` | `Content`/`Group`/`IsChecked`/`CheckedChanged`；同组互斥，点击整行或 Enter/Space 选中 |
| `ComboBox` | `Items`/`SelectedIndex`/`SelectedIndexChanged`/`IsDropDownOpen`/`TopIndex`；点击/Enter/Space 展开，弹层固定 6 行，滚轮/拖动滚动条/Up/Down 自动滚动，Esc 或点击外部关闭，弹层点击选择 |
| `ListBox` | `Items/Add/Clear/RemoveAt/Item/Count`、`SelectedIndex/SelectedItem`、`ItemHeight`、`ScrollOffset`、`SelectedIndexChanged`；点击选中、滚轮、↑↓/Home/End/PageUp/PageDown、滚动条点击/拖动 |
| `ScrollViewer` | `Content`/`ViewportHeight`/`VerticalOffset`；裁剪绘制 + 滚轮 + 竖向滚动条（点击/拖动） |
| `Canvas` | 绝对定位容器：子元素按 `Left/Top` 排列，`Width/Height > 0` 用显式尺寸（设计器画布） |
| `Separator` | 水平分隔线 |
| `ProgressBar` | `Value`（0..1） |
| `Slider` | `Minimum/Maximum/Value`、`Label`、`IsInteger/IntValue`、`Command`；点击/拖动、←→/Home/End |
| `GroupBox` | `Header`/`Content`/`IsExpanded`；点击标题栏展开/收起 |
| `TreeView` + `TreeViewItem` | `Items/Add(header)`/`Selected`；节点 `Header/IsExpanded/Children/Add`；点击行选择/切换，↑↓←→/Enter/Space |
| `NumericUpDown` | `Minimum/Maximum/Value/Command/IsEditing`；-/+ 按钮、↑→/↓←、Home/End、滚轮；聚焦后可直接键入整数（Enter/Tab/失焦提交并钳制，Esc 取消，Backspace/Delete） |
| `TabControl` + `TabItem` | `Items/Add(header, content)`/`SelectedIndex`；点击标签或 ←→ 切换 |
| `ICommand` | 旧文件兼容（`Button.Command` 等）；新代码用 `控件.事件 += 处理器`（见 §4.1） |
| `IKeyHandler` | 应用级按键接口（`Window.KeyHandler`；Co 暂不支持函数字段） |
| `Application` | `Run(window, host)` / `DoEvents()` / `Exit()` / `IsRunning()` / `CurrentDispatcher()` |
| `IWindowHost` | 宿主抽象：`Start/Pump/Width/Height/NowMillis/NeedsRepaint/Render/Sleep/Stop` |
| `RenderMode` | `OnDemand`（默认，失效驱动）/ `Continuous`（每帧） |
| `Dispatcher` / `DispatcherTimer` | UI 线程优先级队列（`Post/ProcessQueue`）与计时器（`Interval/Start/Stop`，错过的周期合并） |

集合：`UIElement.Children` 为 `UIElementCollection`（`Add/Remove/Clear/Count` + `this[i]`）。

### 3.1 外观属性（继承自 `UIElement`）

- `Foreground` / `Background`：ABGR `i32`，用 `ImGuiStyle.Abgr(r, g, b, a)` 打包；`0` 表示该控件的主题默认
  （`TextBlock`/`Border` 的背景为透明）。
- `FontSize`：像素；`0` = 运行时默认 15（行高 18）；正值最小 6，行高按 `size * 1.2`。
- 已消费这些属性的控件：`TextBlock`、`Button`、`TextBox`、`CheckBox`、`RadioButton`、`ComboBox`、
  `ListBox`（行高随字号扩展）、`Border`、`Window`。文字裁剪始终按控件 `Bounds`。
- `ScrollViewer` 本身不绘制文字：给 `ScrollViewer` 设置前景/字号时，请设到其内容上
  （`scroll.Content.Foreground` / `scroll.Content.FontSize`），设计器会自动这样生成。
- 程序化修改颜色/字号会调用 `InvalidateVisual()`，无需手工 `Invalidate()`。

```cocoa
var label = new TextBlock()
label.Text = "Hello"
label.Foreground = ImGuiStyle.Abgr(120, 200, 255, 255)
label.FontSize = f32(22.0)
```

## 4. 输入与焦点

- 鼠标按下：命中测试 → 获得焦点（`Focusable`）→ 捕获；抬起时派发给捕获控件。
- 焦点源：`Window.ActiveControl`（继承自 `ContainerControl`）是唯一焦点。`Control.Focus()`
  沿 Parent 链找所属 Window（`FindForm()`）或最近 `ContainerControl`，再调 `SetActiveControl`，
  双方 `IsFocused` 同步更新；`Window.Focused/SetFocused/ClearFocus` 保留为兼容别名。
- Button：按下并在内部抬起触发；聚焦后 `Enter/Space` 触发。
- CheckBox / RadioButton：点击**整行（框 + 标签文字）**切换（WinForms 习惯）；聚焦后 `Enter/Space` 同样生效。
- ComboBox：点击/`Enter/Space` 展开；弹层由 `Window.Popup` 在整棵树之后绘制，保证覆盖；
  弹层固定 6 行高（`VisibleCount()` 上限 6，超出时绘制滚动条）：滚轮在弹层内只滚动列表
  （不穿透到底层 ScrollViewer），可按住滚动条拖动，`Up/Down` 改选并自动保持可见，
  `Enter` 确认、`Esc` 关闭，弹层内点击选择；点击弹层外部关闭并消费该次点击（不会立即重开）。
- NumericUpDown：聚焦后直接输入整数（数字与前导 `-`，最多 16 字符缓冲），`Enter`/`Tab`/失焦
  提交并按 `Minimum..Maximum` 钳制、`Esc` 取消、`Backspace` 删字符、`Delete` 清空输入；
  步进按钮/方向键/滚轮仍有效（先以当前键入文本为基准再步进），外部赋值 `Value` 会退出编辑态。
- TextBox：点击落位并按拖动选区、方向键/Home/End、Shift 选择、Backspace/Delete、Ctrl+A/C/X/V、
  IME 组合预览（下划线）与组合内光标、超宽水平滚动；`Enter/Esc` 取消焦点。
- ScrollViewer：滚轮在视口内滚动，内容裁剪绘制；竖向滚动条可点击/拖动。
- ListView / DataGridView：表头分隔线（命中范围 ±4px）可按住左右拖动调整相邻两列宽度
  （左列变化、右列补偿，单列最小 20px），渲染与命中测试均使用调整后的列宽；`Columns`
  或数据源变化时重置为等宽，`GetColumnWidth(index)` 可查询当前列宽。
- 文本裁剪：所有控件文字按自身 `Bounds` 裁剪（窗口变窄/TextBox 变小时不再画到控件外），
  由 Skia canvas clip 实现；见 `RetainedTextClipTests`。
- ToolTip：`UIElement.ToolTip` 非空且悬停 0.5s 后显示（弹层打开时不显示）。
- `Tab` / `Shift+Tab`：循环焦点（`Window.FocusNext`）。先收集可见、启用且 `Focusable` 的控件
  （隐藏/禁用控件及其子树跳过），再按 `TabIndex` 稳定升序排列
  （相同值保持视觉树顺序，与 WinForms 一致）；未显式设置时默认 0，等同于原来的视觉树顺序。
- 应用级快捷键：设置 `Window.KeyHandler`（`IKeyHandler.OnKey(vk)`，在 Tab 处理之后、
  焦点控件之前调用；计算器用它接管数字/运算符键）。
- 焦点视觉：Button 绘制 `ImGuiCol.Focus` 外框；TextBox/ComboBox 使用焦点边框。
- 悬停：每帧按鼠标位置更新，Button/ComboBox 使用 Hover 填充色。

### 4.1 事件（WinForms 风格）

所有控件事件的处理器签名统一为：

```cocoa
public function OnCalcClick(sender: Object, e: EventArgs): void
```

`EventArgs` 定义在 `System.UI`。订阅语法与 WinForms 一致，事件值只写**函数名**：

```cocoa
// MainWindow.Design.co（InitializeComponent 内）
_btnC.Click += OnCalcClick
_btnBack.Click += OnCalcClick
Load += OnMainWindowLoad

// MainWindow.co
public function OnCalcClick(sender: Object, e: EventArgs): void
{
    var text = ((Button)sender).Content
    // ...
}
```

有事件的控件/类型：

| 类型 | 事件 |
|------|------|
| `Window` | `Load`、`Shown`、`FormClosing`、`FormClosed` |
| `Control` | `MouseEnter`、`MouseLeave`、`GotFocus`、`LostFocus` |
| `Button` | `Click` |
| `TextBox` | `TextChanged` |
| `CheckBox` / `RadioButton` | `CheckedChanged` |
| `ComboBox` / `ListBox` | `SelectedIndexChanged` |

- 同一个事件可绑定多个处理器（多播），`-=` 退订。
- `Command`/`ICommand`、`ChangeCommand` 仅用于兼容旧文件；新代码优先事件。
- IDE 设计器：双击控件（或事件页中的空事件行）自动生成默认处理器
  `BtnBack_Click`、`Text1_TextChanged` 并跳转到代码；已有绑定时再双击只跳转。
  双击窗体标题栏/空白处生成 `窗体类名_Load`。

## 5. 构建与测试

```powershell
dotnet src\Cocoa.Cs\Tools\Cli\Cocoa.Cli\bin\Debug\net9.0\cocoa.dll build -p src\Cocoa.UI\System.UI.coproj --no-incremental
dotnet src\Cocoa.Cs\Tools\Cli\Cocoa.Cli\bin\Debug\net9.0\cocoa.dll build -p src\Cocoa.UI.Skia\System.UI.Skia.coproj --no-incremental
dotnet src\Cocoa.Cs\Tools\Cli\Cocoa.Cli\bin\Debug\net9.0\cocoa.dll build -p samples\Samples\UI\RetainedUI\RetainedUI.coproj --no-incremental
dotnet src\Cocoa.Cs\Tools\Cli\Cocoa.Cli\bin\Debug\net9.0\cocoa.dll build -p samples\Samples\UI\GridUI\GridUI.coproj --no-incremental
dotnet src\Cocoa.Cs\Tools\Cli\Cocoa.Cli\bin\Debug\net9.0\cocoa.dll build -p samples\Samples\UI\DockUI\DockUI.coproj --no-incremental
dotnet src\Cocoa.Cs\Tools\Cli\Cocoa.Cli\bin\Debug\net9.0\cocoa.dll build -p samples\Samples\UI\Designer\Designer.coproj --no-incremental
dotnet src\Cocoa.Cs\Tools\Cli\Cocoa.Cli\bin\Debug\net9.0\cocoa.dll build -p samples\Samples\UI\NativeUI\NativeUI.coproj -b native --platform x64 --no-incremental
```

- 样例：`samples/Samples/UI/RetainedUI/`（Window → Border → StackPanel → TextBlock/TextBox/Button/CheckBox/RadioButton/ComboBox/ScrollViewer；
  命令更新计数/文本，Tab/Enter/Space/鼠标/文本编辑/剪贴板/组合框弹层/滚动均已验证）。
- 样例：`samples/Samples/UI/GridUI/`（R5a：Auto/Star 行 + 4 列 Star、按钮区 Margin、左右对齐状态栏；点击更新计数）。
- 样例：`samples/Samples/UI/DockUI/`（R6：DockPanel + TabControl + NumericUpDown + TreeView；
  顶/底/左停靠 + 标签页填充，数字步进与 Add 更新总进度）。
- 样例：`samples/Samples/UI/Calculator/`（R5b：保留式计算器；Grid 5×4 按钮 + TextBlock 显示，
  鼠标点击 `1+2=3`、键盘 `1 + 2 Enter`、`C`/Backspace/`%`/除零错误均已验证）。
- 样例：`samples/Samples/UI/BasicUI/`（保留式控件总览：Button/CheckBox/Slider/ProgressBar/TextBox/GroupBox/TreeView/ScrollViewer）。
- 样例：`samples/Samples/UI/AdvancedUI/`（两栏 Grid + TreeView 导航 + GroupBox + 滑块/进度 + 可滚动日志 + 主题切换）。
- 样例：`samples/Samples/UI/DeclarativeUI/`（原声明式示例迁移为保留式；按钮/CheckBox/GroupBox+ScrollViewer）。
- 样例：`samples/Samples/UI/ControlsGallery/`（R9.24：可滚动控件画廊——6 行 ComboBox 弹层滚动/拖动/键入
  NumericUpDown/ListView 与 DataGridView 拖动表头改列宽，顶部按钮切换 Dark/Light 主题）。
- 样例：`samples/Samples/UI/Designer/`（R3 窗体设计器：工具箱、画布选择/拖动/缩放、Delete、Save/Load）。
- 样例：`samples/Samples/UI/NativeUI/`（native 后端低层 ImGui/DrawList；保留式控件跨库虚表暂不支持 native 链接）。
- 测试：`RetainedCoreTests`（布局顺序/渲染文本/命中/Tab/键盘/鼠标/焦点）、
  `RetainedControlsTests`（TextBox 编辑/选区/剪贴板/IME、CheckBox/RadioButton 含**标签点击**、ComboBox 弹层、ScrollViewer 滚轮）、
  `RetainedLayoutTests`（Grid 固定像素/Star 比例/跨格、Margin、六向对齐、StackPanel 回归、Window KeyHandler）、
  `RetainedNewControlsTests`（Slider 拖动、TreeView 展开、GroupBox 折叠、TextBox.ChangeCommand）、
  `RetainedDockTabTests`（DockPanel 停靠/填充、NumericUpDown 点击与键盘、TabControl 切换、Min/Max）、
  `RetainedScrollToolTipTests`（滚动条拖动偏移、ToolTip 悬停延迟绘制）、
  `RetainedSchedulingTests`（OnDemand 失效状态机、程序化外观失效、Dispatcher 优先级/计时器）、
  `RetainedArchitectureTests`（类层次、ActiveControl/Focus 父链、CreateParams 边框/窗口状态）、
  `RetainedDesignTests`（设计模型 round-trip、生成代码编译运行、画布选择/拖动/删除）。
- 回归：跨库基类 IL 发射（`CoaInheritanceThreeBackendTests.Il_E2e_CrossLibrary_Derived_BaseCtor`）。

## 6. 窗体设计器（R3）

保存方式采用 **B 方案：代码即模型**（最接近 WinForms）：

- 设计器直接读写 `Form.Design.co`（设计器独占生成文件），用户业务代码放在另一个 partial 文件。
- 没有 sidecar 模型文件；打开时由 `DesignCodeReader` 解析 `Form.Design.co`，保存时由
  `DesignCodeWriter` 整体重写（`partial class` + `InitializeComponent()`）。

`System.UI.Design`：

| 类型 | 说明 |
|------|------|
| `DesignDocument` | 设计期文档：`Namespace/ClassName/Title/Width/Height/Background` + 控件列表、`AddItem(kind)`/`RemoveAt`、`HasExplicitTabOrder`/`NextTabIndex()` |
| `DesignItem` | 控件快照：`Name/Kind/Left/Top/Width/Height/Text/SelectedIndex/Foreground/Background/FontSize`、`TabIndex/TabIndexSet`（`Kind`：Button/TextBlock/TextBox/CheckBox/RadioButton/ComboBox/ScrollViewer/ListBox） |
| `DesignCodeWriter` | 生成 `Form.Design.co`（`partial class` + 控件字段 + `InitializeComponent()`；不含基类/构造函数/事件） |
| `DesignCodeWriter.ToUserCode` | 生成用户 partial 骨架（基类 + 构造函数调用 `InitializeComponent()`），仅在文件不存在时写入 |
| `DesignCodeReader` | 行级受限解析回读（兼容新分层格式与旧 `extends Window`/`var` 格式） |
| `DesignSurface` | 设计画布（`Control`）：网格、**多选/框选**、拖动移动、右下角缩放、**网格吸附**、**对齐**、Delete/方向键、`AddItem`、`MoveItem`、`Undo/Redo`、`NudgeSelected/ResizeSelected` |
| `DesignHistory` | 文档快照撤销/重做栈（`Record/Undo/Redo`，新编辑清空 redo） |
| `HierarchyView` | 层级列表（`Control`）：按文档顺序列出控件，点击选中（Ctrl 多选）、**上下拖动重排** |
| `PropertyView` | 属性只读面板（`Control`）：每帧显示主选中控件的字段；多选时显示 `Selected: N` |

外观属性（设计期）：

- 属性面板的 `Background`（窗体根节点也有一项）/ `FontSize` / `Foreground` 可编辑；
  留空 = 主题默认。颜色支持 `#RRGGBB`（alpha=255）、`#AARRGGBB`、`ImGuiStyle.Abgr(...)`
  和 ABGR 十进制；右侧色块实时预览，无效输入会在状态栏提示且不写入文档。
- 字号单位为像素；设计器画布默认按 13px 预览未设置字号的控件，自定义字号按实际值绘制。
- 画布预览与 `.Design.co` 往返保持一致；生成的代码只写非默认值，例如：

```cocoa
Background = ImGuiStyle.Abgr(32, 40, 48, 255)          // 窗体
button1.Foreground = ImGuiStyle.Abgr(255, 209, 102, 255)
button1.Background = ImGuiStyle.Abgr(58, 95, 138, 255)
button1.FontSize = f32(18.0)
scroll1.Content.Foreground = ImGuiStyle.Abgr(224, 224, 224, 255)  // ScrollViewer 写到内容
scroll1.Content.FontSize = f32(16.0)
```

- 设计器内 `Ctrl+S`（标签页或 `--designer` 独立窗口）会先提交当前属性文本框里的输入，再保存。

Tab 顺序（设计期）：

- 工具栏「Tab 顺序」进入点击模式：画布为每个可参与控件显示 `0..N-1` 编号；
  按期望的 Tab 键顺序依次点击控件，点击顺序即最终 `TabIndex`。全部点完自动退出，`Esc` 可提前退出。
- 只对非 `TextBlock`、`Focusable = true` 的控件编号；不参与控件保持原有值。
  `Visible = false` / `Enabled = false` 的控件仍可在设计器里设置顺序，运行时按当前可见/启用状态跳过。
- 一次模式会话的首次点击记录一次撤销（`Ctrl+Z` 整体回退）；撤销/重做会先退出该模式，模式内禁用 `Delete`。
- 属性面板的 `TabIndex` 行可直接编辑（非负整数）；`.Design.co` 只在显式设置时生成
  `.TabIndex = n`，默认 0 不写入；新增/粘贴控件在已有显式顺序时自动续号。
- 运行时 `Tab/Shift+Tab` 使用同一规则，例如：

```cocoa
txtName.TabIndex = 0
txtEmail.TabIndex = 1
btnOK.TabIndex = 2
```

生成代码形态（P5 分层：设计器文件与用户文件分离）：

```cocoa
// Form1.Design.co（设计器生成，勿手改）
namespace DesignerDemo
{
    public partial class Form1
    {
        private field button1: Button

        private function InitializeComponent(): void
        {
            SuspendLayout()
            Title = "Form1"
            Width = 640
            Height = 480
            Padding = f32(0.0)
            var canvas = new Canvas()
            Content = canvas
            button1 = new Button()
            button1.Left = f32(20.0)
            ...
            button1.Click += OnButton1Click
            canvas.Children.Add(button1)
            ResumeLayout()
        }
    }
}
```

```cocoa
// Form1.co（用户代码，设计器不改写）
namespace DesignerDemo
{
    public partial class Form1 extends Window
    {
        public constructor()
        {
            InitializeComponent()
        }

        public function OnButton1Click(sender: Object, e: EventArgs): void
        {
        }
    }
}
```

- 基类 `extends Window`、构造函数、事件处理都只在用户 partial 中；`.Design.co` 不含这些内容。
- 首次 Save 时若 `Form1.co` 不存在，设计器写入 `ToUserCode` 骨架；已存在则不改动。
- 因此 `.Design.co` 单独不构成可编译类（设计使然），需与用户 partial 配对。

- 样例：`samples/Samples/UI/Designer/`（工具箱 Button/Label/TextBox/CheckBox/Radio、Delete、Undo/Redo、Save、Load；
  画布选择/拖动/缩放/框选/Ctrl 多选/网格吸附；对齐（L/T/R/B/CH/CV）；层级列表点击选中与拖动重排；
  属性面板实时显示；微调/Apply 编辑属性；Save→`Form1.Design.co`，Load 回读重建）。
- 测试：`RetainedDesignTests`（模型→代码→回读 round-trip、生成代码可编译运行且坐标正确、
  设计画布选择/拖动/删除、撤销/重做与文档深拷贝、多选/对齐/层级重排）。
- 生成的 `Form.Design.co` + 用户 partial（`Form.co`）+ `main.co`（`new Form1()` + `RetainedSkiaHost.Run`）可直接编译成独立窗体程序。
- `Calculator` 已迁移为同一分层命名：用户 `CalcForm.co`（基类/构造函数/逻辑）+ `CalcForm.Design.co`（`InitializeComponent`）。

## 7. 已知限制（R5c）

- 控件集：尚无 `ListView/DataGrid` 等（后续切片）。
- 无样式/属性继承/数据绑定/路由事件冒泡；事件为 WinForms 风格多播（`控件.事件 += 处理器`，`(Object, EventArgs)`）。
- Grid 支持 Auto/Pixel/Star 与 Span；暂无 `SharedSizeGroup/GridSplitter/自动换行`。
- 布局支持 `Margin` 与 `HorizontalAlignment/VerticalAlignment`；暂无 `Min/MaxWidth/Height`。
- ComboBox 弹层暂无滚动条（最多 6 行）。
- ComboBox 弹层最多 6 行；无虚拟化；`Window.Popup` 一次仅一个弹层。
- NumericUpDown 通过按钮/键盘/滚轮步进，暂无直接键入数字。
- 无 XAML。
- 即时控件 API（`Widgets/*.co`、`Declarative.co`、`UiHost`、`SkiaHost`）已删除；保留 `ImGui`/
  `ImGuiDrawList`/平台/渲染后端。
- native 后端：保留式控件跨库虚表尚未支持 native 链接；`NativeUI` 改为低层 ImGui/DrawList 样例，
  保留式样例使用 IL/managed 后端。
- 设计器控件：Button/TextBlock/TextBox/CheckBox/RadioButton/ComboBox/ListBox/ScrollViewer；
  ComboBox/ListBox 用 `';'` 分隔 Items、ScrollViewer 生成单个 TextBlock 内容（代码回读为行级受限子集）。
- 已有：多选/框选、网格吸附、六向对齐、层级拖拽重排、属性面板、撤销/重做、微调/Apply。
- Avalonia IDE（`src/Cocoa.IDE`）内置设计器（VS WinForms 风格）：
  - 新建项目向导包含 **UI（UI Cocoa 界面应用）** 模板：生成 `Program.co`（`RetainedSkiaHost.Run(new MainWindow())`）、`MainWindow.co`、`MainWindow.Design.co` 与 `.coproj`，自动引用 `System.UI`/`System.UI.Skia` 并复制 `libCocoaUISkia.dll`/`libSkiaSharp.dll` 到项目目录；IDE 输出随带 `System.UI.coa`/`System.UI.Skia.coa` 与 `libCocoaUISkia.dll`。
  - 菜单「视图 > 窗体设计器…」或 `--designer` 启动；设计器以 IDE 标签页打开。
  - 设计器工具栏在画布列顶部（对齐/尺寸/间距/吸附/Tab 顺序），缩放与状态在画布列底部。
  - 右侧为属性/事件（下划线页签）+ 文档大纲；A-Z 排序/刷新在属性头右侧。
  - 双击 `X.co`（窗体节点）进设计器；双击 `X.Design.co` 打开其生成代码文本；设计器内 F7 打开 `X.co`。
  - 解决方案资源管理器图标区分：窗体节点为橙色窗口图标，UserControl（`extends UserControl`）为蓝色复合控件图标，`.Design.co` 为紫色文件，普通源码为橙色文件。
  - 双击控件生成/跳转默认事件处理器（`BtnBack_Click`），事件页双击同样有效。
  - 右键控件：置于顶层/底层（Z 顺序）、剪切/复制/粘贴/删除、属性；右键画布空白可粘贴。
  - 属性除 Name/Left/Top/Width/Height/Text/Items/SelectedIndex/Focusable 外，还有
    Background/FontSize/Foreground（窗体另有 Background）、
    Visible/Enabled/ToolTip、TabIndex、CheckBox/RadioButton 的 Checked、TextBox 的 MaxLength、
    Button 的 DialogResult；只写非默认值。
  - 颜色输入 `#RRGGBB` / `#AARRGGBB`（留空 = 默认），字号单位像素（留空 = 默认 15）；
    画布按实际颜色/字号预览，Ctrl+S 先提交当前字段再保存。
  - 工具栏「Tab 顺序」/ 菜单「视图 > Tab 顺序」：点击式设置 `TabIndex`（0 起编号徽标，
    点完自动退出，Esc 退出；首次点击可 Ctrl+Z 整体撤销），Ctrl+S 写回 `.TabIndex`；
    设计器未打开时菜单项禁用，自动退出时菜单勾选同步清除。
  - 容器：工具箱 `Panel`（面板，背景可透明）与 `GroupBox`（分组框，`Header` 为标题）。
    选中容器后从工具箱添加控件或粘贴会加入容器内容区；文档大纲缩进显示嵌套层级；
    拖动/方向键微调/删除/复制粘贴会连同子树一起处理；属性面板 `Left/Top` 显示相对父容器
    内容区的坐标。`.Design.co` 生成 `panel.Children.Add(child)`；GroupBox 自动生成内部
    `Canvas` 内容变量（`groupBox.Content = groupBoxContent`），读取时还原绝对坐标与父子关系。
    容器不参与 Tab 顺序与焦点属性；容器背景在画布预览与运行时都生效。
  - 布局属性：属性面板提供 `Anchor`（锚定边预设，默认 `Top, Left`）与 `Dock`
    （`None/Top/Bottom/Left/Right/Fill`）。生成 `.DockStyle = DockStyle.Top` /
    `.Anchor = AnchorStyles.Top | AnchorStyles.Right`（仅写非默认值），读写往返。
    设计画布按 Dock 预览停靠后的位置与尺寸（边条显示停靠方向），选中非默认 Anchor
    时显示锚定图示；Dock 控件由布局定位（拖动提示先设为 None）。运行时根 `Canvas`
    与 `Panel` 采用相同的 Dock/Anchor 布局规则，窗体缩放时锚定控件跟随/拉伸。
  - 父容器：属性面板 `Parent` 下拉列出 `(窗体)` 与可用的 `Panel`/`GroupBox`；更改父容器
    保持控件屏幕位置（模型绝对坐标不变），`.Design.co` 自动改写对应的 `Children.Add`
    关系与相对坐标，并拒绝移入自身/后代形成环。画布或文档大纲右键提供「选择父容器」与
    「父容器 > 移出到窗体 / 移入 容器名」；拖动控件或容器到另一容器内容区时按中心点
    自动改父级并保持屏幕位置；删除/复制粘贴/撤销重做与子树一起处理。
  - 布局属性：属性面板支持 `Margin`（`L,T,R,B`、单值或 `水平,垂直`，生成
    `new Thickness(f32(...), ...)`）、`MinWidth/MaxWidth/MinHeight/MaxHeight`
    （0/留空 = 不限制）以及窗体/UserControl 根 `Padding`（生成 `Padding = f32(n)`）。
    设计画布按 Canvas 运行时规则预览外边距偏移、Min/Max 尺寸钳制与根 Padding 内缩参考线；
    `.Design.co` 往返保存所有非默认布局属性。运行时 `Canvas` 默认绝对定位分支在显式宽高
    基础上应用 `MinWidth/MinHeight`（带外边距槽位）与 `MaxWidth/MaxHeight`。
  - TabControl 多页签容器：工具箱 `TabControl` 的页签标题用 `;` 分隔（`Pages`，至少 1 页），
    `SelectedIndex` 为当前页；设计画布只显示选中页的控件，文档大纲/右键选中隐藏页的控件时
    自动切到对应页。每页生成独立 `Canvas`（`tabControl.Add("标题", tabControlPageN)`），
    子控件按所属页生成到对应页 `Children.Add`；支持嵌套容器、工具箱添加、拖动改父级、
    复制粘贴/删除子树与属性面板父容器切换；`.Design.co` 往返保留页标题、选中页和各页
    子控件（相对坐标按顶部 28px 页签条换算）。运行时新增 `SelectedIndexChanged` 事件与
    背景色支持。
  - R9.12 数据与条带控件：工具箱新增 `ListView`（`Columns` 列标题 `;` 分隔；
    `Items` 行 `;` 分隔、行内单元格 `|` 分隔；`SelectedIndex/SelectedItem`、
    `SelectedIndexChanged`）、`DataGridView`（`Columns`、`Rows` 同行格式；
    `SelectedIndex` 选中行 / `SelectedColumn` 选中列 / `SelectedItem`、`SelectionChanged`）、
    `MenuStrip` / `ToolStrip` / `StatusStrip`（`Items` `;` 分隔条目；
    `SelectedIndex/SelectedItem`、`ItemClicked` 与 `SelectedIndexChanged`；
    菜单栏/状态栏默认不参与 Tab 顺序）。运行时支持鼠标点击、方向键导航、
    滚轮/滚动条（列表与表格）；设计器支持工具箱图标、`Columns/Items/Rows/SelectedIndex`
    属性与事件生成、暗色画布预览及 `.Design.co` 往返（生成 `SplitItems(...)`
    与事件绑定）；单元格读取用 `ListView.Item(row, col)` / `DataGridView.CellText(row, col)`。
  - 控件补全：工具箱新增 `NumericUpDown`（Minimum/Maximum/Value，`ValueChanged`）、
    `ProgressBar`（Value 0..1）、`Slider`（Minimum/Maximum/Value/IsInteger/Label，`ValueChanged`）、
    `TreeView`（Nodes 文本用 `;` 分隔、前导 `>` 表示层级，`SelectedChanged`）与 `Separator`；
    画布按主题暗色风格预览并支持自定义背景/文字颜色/字号；`.Design.co` 生成对应字段、
    构造、属性、事件与 `TreeView.Add(...)` 节点（有子节点的节点自动展开）；只写非默认属性。
  - UserControl：解决方案树右键「添加 > 新建用户控件…」生成 `Name.co`（`extends UserControl`）
    + `Name.Design.co`。运行时 `System.UI.Controls.UserControl` 提供 `Content/Padding/Background`、
    命中测试、子控件布局与焦点遍历（默认不抢焦点，可显式开启）。设计器通过配对 `Name.co`
    识别基类：根节点不生成 `Title`，根事件为 `MouseEnter/MouseLeave/GotFocus/LostFocus`；
    项目内所有 `extends UserControl` 的控件自动出现在其他窗体的工具箱中，放置后生成
    `字段名: ClassName` + `new ClassName()`，`Focusable/TabIndex/Background/Visible/Enabled/ToolTip`
    与通用事件可按窗体控件方式设置；`Name.Design.co` 可重新打开往返，不写 `Title`。
  - UserControl 合成预览：宿主窗体设计器中的 UserControl 实例不再只是占位框，
    而是按实例当前尺寸读取并递归渲染对应 `.Design.co` 的子控件（支持嵌套 UserControl、
    背景、Padding、Dock/Anchor、Margin/Min-Max 与 TabControl 当前选中页；循环引用回退占位框、
    不递归卡死）。预览为只读合成绘制，实例选中、拖动、缩放手柄与属性/事件编辑不受影响；
    `.Design.co` 文件变化后（切换回设计器标签或下次重绘）会按时间戳自动重读并刷新预览。
  - IDE 工程体验（R9.13）：解决方案资源管理器右键「新建窗体…」生成 `Name.co`
    （`extends Window` + `InitializeComponent()`）与 `Name.Design.co`（800×600）并打开设计器；
    「新建用户控件…」同样支持自动补后缀与合法 Co 标识符校验。
    源文件右键/F2 可「重命名…」（窗体节点成对移动 `.co` + `.Design.co`，同步 `partial class`、
    设计文档 `Title` 与文件头注释、重写 `.coproj` 显式 `<Source Include>`；普通 `.co` 同步
    `partial class`；若有未保存修改先询问保存），Delete/右键「删除」弹出确认框后从磁盘删除
    窗体配对文件、从 `.coproj` 同步移除、关闭相关标签并清理诊断；打开的项目属性页在保存/
    文件变更后自动重读。启动窗口显示最近项目数量/失效路径统计与「清理失效项」按钮；
    错误列表支持消息/文件文本筛选、按严重级别/位置排序与同位置诊断去重；
    调试开始时所有已打开文本标签的未保存内容参与编译，暂停自动切到「局部变量」页并在
    状态栏显示当前函数，异常/返回值同步到输出面板。
  - R9.14 控件与通用对话框：`MessageBox.Show`（按钮/图标/默认按钮 → `DialogResult`）；
    `OpenFileDialog`/`SaveFileDialog`/`FolderBrowserDialog`/`ColorDialog`（WinForms 风格属性，
    Win32 通用对话框经 `INativeDialogs` + libCocoaUISkia shim 实现，取消返回 `Cancel`）；
    `ContextMenuStrip`（`-` 分隔线、`\t` 快捷键提示，绑定到 `Control.ContextMenuStrip` 后
    右键自动弹出，由 `Window.Popup` 覆盖绘制并接管方向键/Enter/Esc 与点击）；
    `MenuStrip` 支持 `"-"` 分隔线、`"Text>子项1|子项2|-|子项3"` 二级子菜单、
    `\t` 快捷键提示与 `&` 助记符显示（`SelectedSubIndex/SelectedSubItem/IsPopupOpen`）。
    `TextBox` 新增 `Multiline`（Enter 换行、上下行移动、纵向滚动）、`PasswordChar`、
    `ReadOnly`、`SelectionStart/SelectionLength/SelectedText/SelectAll()`；
    `FlowLayoutPanel`（四向流式排列与自动换行/换列）；
    `SplitContainer`（`Panel1/Panel2`、Orientation、SplitterDistance/Width、MinSize、可拖动分隔条）；
    `DataGridView` 增加单元格编辑（F2/Enter/双击/直接键入、Enter 提交、Esc 取消、Backspace/Delete、
    `ReadOnly/IsEditing/BeginEdit/CommitEdit/CancelEdit/SetCellText/CellValueChanged`）；
    `ListView` 增加 `CheckBoxes`（点击切换 + `ItemChecked`/`IsItemChecked`/`SetItemChecked`）
    与列头点击排序（`SortColumn`/`SortOrder` + `Sort()`）。
    R9.15 设计器体验升级（IDE 侧）：工具箱按「常用 / 数据 / 菜单与工具栏 / 容器 / 其他 / 用户控件」
    分组显示，点击分组标题折叠/展开，搜索框按英文名/中文名/分类过滤并忽略折叠状态；
    `FlowLayoutPanel`、`SplitContainer`、`ContextMenuStrip` 与 R9.14 的 TextBox
    `Multiline/ReadOnly/PasswordChar`、ListView `CheckBoxes`、DataGridView `ReadOnly`
    全部接入设计器工具箱、属性编辑、图标、画布预览、`.Design.co` 编解码与代码生成；
    `ContextMenuStrip` 作为非可视组件生成（不加入画布 `Children`），控件属性页新增
    `ContextMenu` 下拉绑定，绑定语句统一生成在所有控件创建之后。拖动支持边/中线对齐
    参考线以及等间距吸附（两控件之间居中、匹配已有相邻间距），并绘制间距段与数值徽标；
    TabControl 属性页新增 `TabPages` 管理列表（切换当前页、添加、删除、上移/下移/重命名，
    子控件页号自动重映射，至少保留 1 页），画布上单击页签条也可切换当前页；
    撤销/重做覆盖属性与窗体编辑、拖动/父容器变更、缩放手柄、页签切换与样式调整，
    且只在文档内容真正变化时入栈；事件页为已绑定处理器显示代码同步状态（✓/缺失），
    校验处理器名合法性，Ctrl+S 会先提交聚焦中的事件框，双击缺失处理器可自动补桩并跳转，
    补桩定位类体时跳过注释/字符串中的大括号并避免 `Form1` 误匹配 `Form12`。
    回归：`RetainedR915DesignerTests`（工具箱分组/搜索、TabPages 管理、智能参考线与等间距、
    新控件编解码往返与生成代码编译运行、事件同步/历史快照）。
  - R9.16 IDE 日常开发体验（IDE 侧）：底部面板新增「断点 / 监视 / 书签 / 查找结果」页签。
    断点支持列表管理、启用/禁用（编辑器边距禁用为空心圆）、条件断点（调试菜单或断点页编辑，
    调试会话用当前帧局部变量求值，条件为 false 时不暂停）、跳转/删除/清空，调试中修改实时同步会话；
    监视窗口可添加表达式（局部变量、字面量、算术/比较/逻辑、`.Length`/`.Count`）并在暂停时显示值或错误。
    工具栏新增 Debug/Release 配置选择（构建/重新生成/清理/运行/调试共用并持久化）；项目属性页与
    「项目 → 启动参数…」编辑 `.coproj.user` 中的 `<StartArguments>`，Ctrl+F5/F5 传递真实命令行参数
    （支持带引号参数解析）。项目引用直接以 `.coproj` 相对路径写入，构建/诊断按当前配置解析被引用项目
    产物，支持循环引用检查、解决方案项目选择对话框与项目属性页引用增删；多项目调试递归并入被引用项目
    源码；启动项目支持右键设为启动项目并持久化，多可执行项目时按显式启动项目、活动文档所属项目或提示选择。
    编辑菜单新增「在文件中查找/替换」（Ctrl+Shift+F/H，范围当前文件/当前项目/解决方案，支持大小写、
    全词与正则，结果双击跳转；替换全部先确认，打开文档更新内存内容并保留未保存标记，未打开文件写盘）、
    书签（Ctrl+F2 切换，编辑区 F2/Shift+F2 跳转，边距蓝色标记，底部书签列表，随文件重命名/删除同步）
    与「快速打开」（Ctrl+P，文件名/路径子序列模糊匹配并按文件名命中优先排序）。
    回归：`RetainedR916IdeTests`（调试表达式与条件断点、断点服务、全局查找替换、命令行解析、书签、
    快速打开、启动参数与项目引用解析/循环检测、启动项目选择）。
  - R9.17 IDE 日常体验打磨（IDE 侧）：编辑器右键菜单（撤销/重做/剪切/复制/粘贴/全选、查找、转到定义、
    切换断点、切换书签，按撤销与剪贴板状态动态启用）；监视列表双击或右键「编辑表达式…」可修改监视项，
    断点/书签/查找结果列表支持右键菜单并自动选中命中项；查找结果支持「替换选中 / 替换此项」单项替换
    （按匹配偏移校验，过期结果提示重新查找，正则替换支持分组引用），工具栏提供对应按钮；快速打开改为
    「快速打开 / 最近切换」（Ctrl+P 或 Ctrl+Shift+P），空查询优先展示最近打开的文件/解决方案/项目，
    输入查询时对最近项小幅加权，选中 `.cosln`/`.coproj` 可直接切换解决方案/项目；新增导航历史
    （错误、断点、书签、查找结果、转到定义、转到行均记录来源，Alt+Left / Alt+Right 后退/前进）；
    新增「转到行…」（Ctrl+G）；状态栏显示当前 Debug/Release 配置。
    回归：`RetainedR917IdeTests`（导航历史、搜索单项替换与过期校验、快速打开最近加权、监视表达式编辑）。
  - R9.18 设计器命中修复（IDE 侧）：Avalonia 默认按实际绘制像素命中自定义绘制控件，
    设计器预览中 TextBlock 空白区、CheckBox/RadioButton 文字右侧、GroupBox 内容区、
    Slider 下半部等未绘制区域会漏掉点击（表现为控件难选/点了不选中或误点到下层）。
    `DesignItemPreview` 实现 `ICustomHitTest`，整个预览矩形都参与命中；单击选中立即
    刷新属性面板；双击未选中控件也会先选中再打开事件；拖动加入 3px 阈值，避免点击
    抖动移动控件、触发吸附参考线或污染撤销栈。
    回归：`RetainedR918DesignerHitTests`（预览整块矩形命中边界与 ICustomHitTest 行为）。
  - R9.19 代码导航与重构（IDE 侧）：语义级「查找所有引用」（Shift+F12，按统一编译核对标识符
    符号，排除注释/字符串/同名不同符号，跨当前项目/解决方案文件，结果展示到底部查找结果页并
    支持双击跳转）；「重命名符号」（Ctrl+R 或右键/编辑菜单，校验空名/非法标识符/关键字/同名，
    按引用位置生成跨文件替换计划，过期或重叠引用拒绝执行；已打开文档更新内存内容保留未保存
    标记，未打开文件写盘）；「查看定义（Peek）」（Alt+F12 编辑器内浮窗显示目标源码行号与上下
    文，Esc 关闭）；新增 `Ctrl+K,C` / `Ctrl+K,U` 行注释/取消注释。语义解析补齐局部变量、形参、
    字段、属性、事件与类方法声明名的符号解析，并修复紧邻 `(` 的 token 边界定位。
    回归：`RetainedR919IdeTests`（跨文件语义引用、局部作用域区分、声明处解析、重命名校验与
    跨文件计划/过期拒绝、Peek 片段生成与边界）。
  - R9.20 调试器深化（IDE/解释器侧）：调用栈帧切换——底部「调用栈」列表选中任意帧后，局部变量
    窗口、监视表达式与立即窗口都改用该帧的局部变量快照求值，并在编辑器跳转到该帧位置；
    首次异常断点——断点面板勾选「异常时中断」（或调试菜单「首次异常时中断」），异常抛出且在
    调用栈展开前即暂停（即使随后被 `catch` 捕获），状态栏/输出面板显示异常信息，继续后按正常
    异常流程执行；新增「立即窗口」底部页签与调试菜单入口，支持输入表达式回车在当前选中帧上下
    文求值并保留历史。解释器钩子新增 `OnExceptionThrown`（按异常实例去重）并支持 `throw` 语句
    求值；全局变量在所有调用栈帧快照中可见，暂停事件先回调后放行等待者。
    回归：`RetainedR920IdeTests`（多帧局部变量与逐帧表达式求值、首次异常暂停于 catch 之前并
    继续进入 catch、未捕获异常、服务级立即窗口/帧切换边界）。
  - R9.21 编辑器效率包（IDE 侧）：自研代码格式化器（基于语法树花括号 token 重算 4 空格缩进，
    去除行尾空白、连续空行压缩为 1、保留 CRLF 行尾、多行注释/字符串内部行保持原样；幂等）；
    `Ctrl+K, D` / 编辑菜单 / 右键菜单「格式化文档」。Tab 代码片段展开：输入 `if`/`for`/
    `foreach`/`while`/`func`/`main`/`class`/`prop`/`try`/`cw` 后按 Tab 替换为模板，`$0`
    定位光标并沿用当前行缩进到后续行；输入缩写时自动关闭补全弹窗避免 Tab 被补全窗口截获。
    TODO 任务列表：只扫描注释（跳过字符串/字符字面量），识别 TODO/FIXME/HACK/XXX 整词标记
    （大小写不敏感），视图菜单打开底部「任务列表」页签、刷新、双击/右键跳转。导航栏：
    编辑器标签栏下方显示类型/成员两个下拉框（命名空间前缀、顶层函数归入「（全局）」伪项），
    随活动标签/内容刷新、随光标同步选中，手动选择跳转到声明行。
    回归：`RetainedR921IdeTests`（格式化幂等/CRLF/多行注释保护、片段展开缩进与光标换算、
    注释任务扫描与字符串排除、导航栏类型/成员/全局项构建与光标定位）。
  - R9.22 设计器进阶（IDE 侧）：对齐/分布工具条（左/上/右/下/水平居中/垂直居中、同宽/同高/
    同尺寸、水平/垂直等距）改走纯逻辑 `DesignLayoutTools`，自动跳过已锁定控件，未锁定项不足
    时提示且不修改文档。控件锁定：属性面板 `Locked` 复选框或右键「锁定/解锁控件」；锁定后
    画布拖动、缩放、删除、剪切、方向键移动、对齐/分布/统一尺寸、修改父容器均被禁止，几何
    输入框只读，大纲以金色名称和“（锁定）”标注；锁定以 `.Design.co` 内 `// designer-lock` 注释往返（不生成
    运行时属性），含锁定子项的容器不可删除/移动。属性面板新增搜索框按名称/说明/分类过滤
    属性与事件页，排序按钮循环「分类（设计/布局/外观/行为/数据/其他）/A-Z/原序」并显示分组
    标题。事件绑定向导（属性页「绑定向导…」/右键「事件绑定向导…」）：选择事件后新建处理器
    或绑定已有函数，实时预览生成绑定行与处理器签名，确定后写入事件表并在代码文件补空处理器
    桩；已有函数扫描跳过注释与字符串，`HasHandler` 同步精确化。
    回归：`RetainedR922DesignerTests`（对齐/分布/统一尺寸跳过锁定、子树锁定判断、锁定克隆与
    设计文件往返、属性分类/搜索/排序模式、事件处理器扫描与签名预览）。
  - R9.23 运行时质量/发布（运行时 + IDE 发布）：命中测试按父容器边界裁剪——`UIElement`/
    `Control.HitTest` 先校验自身 `Bounds`，`Window.HitTest` 再按客户区裁剪，`ScrollViewer`
    滚动到视口外的子控件不再拦截点击/悬停/右键；`Window.InvalidateMeasure` 覆写为直接
    `MarkLayoutDirty`（根节点自身属性失效生效）；`Control.IsEnabled=false` 触发重画、清除
    焦点与悬停状态；`ImGuiDrawList` 顶点/索引/文本缓冲不足时自动倍增扩容（小容量构造不再
    丢图元或越界，`Clear` 保留容量复用）。WPF 风格 DPI 缩放语义：布局/输入坐标统一为
    逻辑 DIP（1/96 英寸），`Win32Dpi` 在建窗前启用 `SetProcessDpiAwarenessContext`
    （PER_MONITOR_AWARE_V2，失败回退 `SetProcessDPIAware`），`Win32PlatformWindow` 用
    `GetDpiForWindow` 自动读取窗口 DPI 并按 DIP 创建/调整物理窗口；`WM_DPICHANGED` 时更新
    scale、保持逻辑客户区尺寸重设物理窗口并重绘；`RetainedHost` 返回逻辑客户区尺寸、把
    Win32 物理鼠标坐标换算为逻辑坐标，并随 DPI 变化同步 `IRenderBackend.SetScale`；
    `SkiaRenderBackend` 自动按 scale 缩放顶点/文本坐标、字号与文本裁剪。`Window.DpiScale`
    返回只读 `DpiScale`（`DpiScaleX/Y`、`PixelsPerInchX/Y`），DPI 变化触发
    `DpiChanged(Object, DpiChangedEventArgs)`（`OldDpi/NewDpi`）；`Application` 每帧从宿主
    同步 DPI。应用不需要也不能指定缩放开关（WPF 语义无 `RenderOptions.Scale`/`RunScaled`）。
    `SkiaRenderBackend.Initialize` 幂等清理旧 native 上下文避免重复创建泄漏，`Resize` 失败
    保留句柄，`RetainedHost` 每帧确认尺寸使后续帧可重试恢复。新增 `Viewbox` 缩放容器：
    `Child`、`Stretch`（None/Fill/Uniform/UniformToFill）、`StretchDirection`
    （Both/UpOnly/DownOnly），子元素按自然 DesiredSize 布局后视觉缩放并居中（默认 Uniform
    居中），通过 `RenderContext.PushTransform/PopTransform` 复合变换绘制几何/文字/裁剪，
    并按 Viewbox 边界裁剪；命中测试、滚轮与 `Window` 指针输入沿祖先链做逆变换，子控件
    点击/坐标保持正确。新增内置 `HeadlessWindowHost`（无 HWND/无 native 的确定性
    `IWindowHost`：虚拟时钟、按需渲染计数、`Scale` 模拟 DPI、`LastSnapshot`/`LastDrawList`、
    `CloseAfterFrames` 自动结束），可直接 `Application.Run(window, host)` 跑完整消息循环。
    IDE 移除未使用的 `Avalonia.Fonts.Inter` 包与 `.WithInterFont()`（发布目录更小，使用系统
    字体回退）。IDE 主窗口右侧改为共享检查器宿主：普通标签显示 IDE 只读属性/文档大纲，设计器
    标签在同一列切换为可编辑属性/事件 + 控件大纲（保留用户拖动的列宽和“视图 > 属性窗口”
    显隐状态）；独立设计器窗口复用同一 `DesignerInspectorView`，属性行/大纲/下划线页签统一
    使用主题资源（深/浅色）。IDE 全局统一视觉令牌：`IdeMetrics`/`ThemeBrushes` 统一正文 12、
    说明 11、分区标题 14 字号与 24–26 控件/行高、面板间距与对话框按钮宽度；所有面板页签
    （右侧属性/大纲、底部输出/调试、设计器属性/事件）统一为无底框、弱化非激活文字 +
    强调色下划线的样式；工具栏、输入框、下拉框、复选框、树/列表、编辑器文档标签、导航栏、
    项目属性页、全部对话框与设计器工具箱/工具栏/检查器统一使用深/浅色调色板与圆角规格，
    代码构建界面通过动态资源绑定随主题即时切换。可移植包同步重建的
    `System.UI.coa`/`System.UI.Skia.coa`。
    回归：`RetainedR923RuntimeTests`（滚动容器/窗口命中裁剪、布局与禁用失效/焦点清除、
    `HeadlessWindowHost` 消息循环与 DPI/`DpiChanged`、宿主逻辑↔物理↔输入换算与 DPI 切换、
    DrawList 自动扩容、`DpiScale`/`ViewScale` 换算、`Viewbox` 各 Stretch/Direction 模式
    渲染变换/命中/点击）。
  - R9.23 follow-up 视觉统一收尾（IDE）：`App.axaml` 通过 `FluentTheme.Palettes` 将深/浅主题的
    Fluent 强调色固定为 IDE 主色 `#007ACC`（复选框、单选框、开关、选中 ToggleButton、焦点等
    不再跟随 Windows 系统强调色）；全局 `ListBoxItem`/`TreeViewItem` 样式将悬停/选中/按下态
    绑定到 `InspectorRowHoverBrush`/`InspectorSelectedBrush`/`InspectorSelectedHoverBrush`/
    `SelectedTextBrush`（24px 行高、2px 圆角），解决方案树与面板/检查器列表在深/浅色下统一为
    IDE 蓝色高亮（`ThemeBrushes` 补齐选中/文字回退色）。顶部工具栏与资源管理器工具条改用
    `Icons.cs` 的 24×24 单色矢量 `PathIcon`（新建/打开文件/打开解决方案/撤销/重做/剪切/复制/
    粘贴/生成/运行/调试/停止，刷新/折叠全部/同步/显示所有文件/属性），随按钮前景色与
    选中/禁用态渲染，替代彩色 emoji；设计器大纲锁定项改为金色名称 +“（锁定）”标注。
  - R9.24 运行时控件深化（运行时 + 样例）：ComboBox 弹层固定 6 行高（`VisibleCount()` 上限 6），
    超出时在弹层右侧绘制滚动条；弹层内滚轮只滚动 `TopIndex` 且不穿透到底层 ScrollViewer，
    支持按住滚动条拖动（`Window` 新增弹层拖动路由，`Control` 新增 `PopupPointerMove/Up`、
    `PopupMouseWheel` 与聚焦状态钩子 `OnFocusStateChanged`），`Up/Down` 自动滚动保证选中项可见，
    点击弹层外关闭并消费该次点击避免立即重开；公开 `IsDropDownOpen`/`TopIndex`。
    NumericUpDown 聚焦后可直接键入整数：数字与前导 `-` 进入文本缓冲（`IsEditing`），
    `Enter`/`Tab`/失焦提交并按 `Minimum..Maximum` 钳制并触发 `ValueChanged`/`Command`，
    `Esc` 取消还原，`Backspace` 删除、`Delete` 清空，步进按钮/方向键/Home/End/滚轮先以当前
    编辑文本为基准再步进，外部赋值 `Value` 退出编辑态。ListView 与 DataGridView 支持拖动表头
    分隔线调整列宽：按列比例归一化分配可用宽度（`Columns` 变化或 ListView `Items`/DataGridView
    `Rows` 赋值时重置等宽），命中分隔线后左右相邻列联动并保证单列最小约 20px，渲染、表头
    点击、行/单元格命中测试统一使用调整后的累计列宽，公开 `GetColumnWidth(index)`。
    新增样例 `samples/Samples/UI/ControlsGallery/`：DockPanel 顶部标题/主题按钮/状态 + ScrollViewer
    纵向画廊（ComboBox 10 项、NumericUpDown -20..100、检查框/滑块/进度条、10 行 ListView、
    10 行 DataGridView 与页脚提示），按钮调用 `Style.MakeDark()/MakeLight()` 切换主题并同步根背景与文字。
    回归：`RetainedR924ControlsTests`（ComboBox 弹层高度/滚轮隔离/滚动条拖动/键盘自动滚动/点外关闭；
    NumericUpDown 键入/Enter/Tab/失焦/Esc/钳制/Backspace/按钮/方向键/滚轮/外部赋值；ListView 与
    DataGridView 列宽初始等分/拖动/最小宽度/列与数据重置/调整后命中测试；渲染冒烟）。
  - R9.25 自研停靠外壳与可停靠设计器（IDE 侧）：新增纯逻辑 `DockLayout`（`DockSide`/`DockItemDefinition`/
    `DockItemState`/`DockLayoutState`）与自研 `DockHost`（不依赖第三方停靠库）：中央文档区 `Pane` 固定
    不可停靠，左/上/右/下四侧工具窗口页签组按 `Order` 排序并维护唯一活动页签；支持页签点击/中键关闭/
    右键菜单（停靠到四侧/关闭/重置）、组菜单“▾”、拖动页签到目标边缘（高亮停靠提示，可停靠到四侧）、
    页签条滚轮横向滚动与四侧分隔条拖动（实时调整、释放时提交，左右 140–600、上下 100–480 并保证中央
    文档区最小尺寸）；工具窗口内容通过持久 `ContentControl` 宿主复用，停靠/换侧/隐藏不丢失内部状态。
    IDE 主窗口的解决方案资源管理器、工具箱、属性、输出/错误列表/局部变量/调用栈/断点/监视/书签/
    查找结果/立即窗口/任务列表全部注册为停靠工具窗口；视图菜单保留原有显隐项并新增“工具箱”与
    “重置窗口布局”，关闭/停靠/显隐/尺寸/活动页签写入 `settings.json`（`IdeSettings.DockLayout`）并在
    下次启动恢复（未知 id 忽略、标题以注册定义为准、非法尺寸/枚举安全回退）。设计器工具箱拆为
    `DesignerToolboxView`（搜索/分类折叠/标准控件与项目 UserControl 条目/双击或回车添加）由停靠外壳承载：
    主窗口右侧继续共享 `DesignerInspectorView`/`IdeInspector` 属性与大纲面板；进入设计器标签时若左侧
    活动页签为解决方案资源管理器则自动切到“工具箱”，离开时切回；独立 `DesignerWindow` 也改用 `DockHost`
    （中央画布固定，工具箱/属性左右停靠）。回归：`RetainedR925IdeTests`（默认布局、保存状态合并与
    标题/未知 id/尺寸校验、显隐/切换/激活不变量、跨侧/索引停靠与离开侧回退、尺寸钳制与重置、
    `DockLayoutState`/`IdeSettings` JSON 往返）。
  - R9.26 可扩展工具栏（IDE 侧）：新增纯逻辑 `ToolbarModel`（`ToolbarItemDefinition`/`ToolbarItemState`/
    `ToolbarCustomCommand`/`ToolbarEntry`/`ToolbarState`）与 `ToolbarDefaults` 内置定义，主窗口工具栏改为
    模型驱动动态构建（图标按钮/文字按钮/生成配置下拉，按分组自动插入分隔符）：支持显隐、上移/下移/
    重排、重置与 `IdeSettings.Toolbar` 持久化（显隐/顺序/外部工具），工具栏溢出时支持滚轮横向滚动；内置
    23 项（14 个默认项 + 可启用的保存/全部保存/重新生成/清理/书签/断点/设计器/查找/快速打开）。
    工具菜单新增“自定义工具栏…/重置工具栏”，工具栏“▾”与右键菜单提供快速显隐/重置/自定义入口；
    `ToolbarCustomizeDialog` 左侧勾选并上移/下移全部工具栏项，右侧增删改外部工具（标题/命令/参数/
    工作目录/提示，可浏览文件与目录），确定后一次性应用。运行期
    `MainWindow.RegisterToolbarCommand`/`UnregisterToolbarCommand` 可注册自定义工具栏项与命令
    （`IconKey` 支持内置键名或几何路径），外部工具通过 `ProcessStartInfo` 启动并展开环境变量；
    未注册扩展项的保存状态会暂存并在重新注册时恢复显隐/顺序，重置布局保留外部工具定义并恢复默认位置。
    回归：`RetainedR926ToolbarTests`（默认顺序/显隐/分组、显隐/切换/移动/重排/重置、外部工具 CRUD/
    校验/克隆隔离、非法状态合并与 JSON 往返/ApplyState、运行期扩展注册与未注册扩展状态暂存恢复）。
  - R9.25 follow-up 右侧检查器独立页签（IDE 侧）：属性与文档大纲不再嵌套在同一个工具窗口内，
    拆为“属性”（`properties`）与“大纲”（`outline`）两个独立停靠工具窗口页签（默认同组停靠右侧，
    视图菜单新增“文档大纲”显隐项）；普通标签分别显示 `IdPropertiesView`/`IdOutlineView`，
    设计器标签分别在两页签切换 `DesignerPropertyView`（属性/事件网格）与 `DesignerOutlineView`
    （仅文档大纲层级），独立 `DesignerWindow` 也注册为左右停靠的独立属性/大纲页签；同时移除
    解决方案资源管理器面板内重复的“解决方案资源管理器”标题头（标题统一由停靠页签显示）。
  - R9.27 可自定义键位（IDE 侧）：新增纯逻辑 `KeybindingModel`（`KeybindingDefinition`/`KeybindingEntry`/
    `KeybindingState`）与 `KeybindingDefaults` 内置 33 个命令（文件/编辑/导航/书签/生成/调试/视图），
    支持规范化读写快捷键（大小写、Control 别名、Esc/Del 等别名、单段组合键与 `Ctrl+K,C` 和弦键）、
    空值禁用、修改/单条恢复默认/全部重置、冲突检测（返回占用命令）与保存；仅将非默认覆盖写入
    `IdeSettings.Keybindings`（含禁用的空字符串）并随设置 JSON 持久化。主窗口移除静态
    `Window.KeyBindings`，改为按模型动态重建并同步菜单快捷键提示（命令绑定菜单与编辑器 Click 菜单），
    编辑器内 F12/Alt+F12/Shift+F12/Ctrl+R/Ctrl+Space/F9/F2/Ctrl+K 和弦等快捷键统一走同一键位模型
    （兼容第二段继承前缀 Ctrl 的录制/事件匹配）；工具菜单新增“键盘快捷方式…”，
    `KeybindingDialog` 左侧选择命令、右侧录制/手工编辑/应用/清除/恢复默认/全部重置并提示冲突与非法格式，
    确定后一次性应用并保存。`KeybindingRuntime.Current` 供浮窗等共享当前键位。
    回归：`RetainedR927KeybindingTests`（默认键位规范化/唯一/解析、修改/禁用/冲突/非法格式/事件、单条与
    全部重置、ToState 仅自定义覆盖、保存状态合并容错/ApplyState、IdeSettings JSON 往返/运行时共享、
    FormatGesture 修饰键过滤）。
  - R9.28 编辑器标签组/预览标签/会话恢复（IDE 侧）：`EditorTabsViewModel` 新增标签组模型
    `EditorTabGroupViewModel`（每组独立标签列表/活动标签/活动标志，`Tabs` 扁平镜像保持既有诊断/保存/
    快速打开兼容），支持拆分当前标签到新组（`SplitTabToNewGroup`/`SplitActiveTabToNewGroup`，源组保留）、
    新建/切换组（组切换条显示 `组 N (数量)` 与关闭按钮）、移动标签到其它组（源组为空自动关闭）、
    关闭组/关闭其它标签（脏标签逐个确认、取消保留）。预览标签 `EditorTabViewModel.IsPreview`：
    快速打开（`MainViewModel.OpenPreviewFile`）以斜体预览标签打开，当前组已有预览标签时原位替换，
    编辑内容/保存/双击标签/普通方式重新打开自动固定；标签右键菜单支持固定、关闭、关闭其它、
    拆分到新组、移动到其它组、关闭组；View 菜单新增“拆分到新标签组/下一个标签组”。
    会话恢复：`EditorSessionState`（`EditorSessionGroup`/`EditorSessionTab`）记录解决方案/项目路径、
    组 Id/标题/顺序、活动组/标签索引、预览状态与光标行列；关闭窗口写入 `IdeSettings.EditorSession`，
    启动时恢复（跳过缺失文件/虚拟属性标签并按组重建、重建诊断，有恢复内容时跳过启动窗口）。
    回归：`RetainedR928EditorTabsTests`（标签组拆分/移动/切换/关闭与扁平镜像、预览原位替换/固定/
    编辑保存自动固定/跨组隔离、关闭组/其它标签确认取消、会话捕获/JSON 往返/恢复与缺失跳过）。
  - R9.29 查找/输出/错误列表增强（IDE 侧）：查找面板新增查找/替换历史 `SearchHistory`
    （去重忽略大小写、去空白、最多 20 条，`IdeSettings.SearchHistory` 持久化，搜索面板“历史 ▾”
    选择最近查找立即重查/最近替换填入/清除历史），全局查找结果改为 `SearchResultRowViewModel` 显示行：
    默认按文件分组（文件头显示路径与匹配数）、双击文件头折叠/展开、`ResultFilter` 按文件/行文本/命中
    文本筛选（分组计数随筛选更新）、可切换“按文件分组”关闭；刷新引用结果/历史重查自动选中首个匹配行。
    输出面板新增 `OutputViewModel` 过滤：`FilterText` 文本筛选、错误/警告/常规类型过滤、错误/警告/可见行
    计数与 `CountsText` 汇总、`FilteredLines` 可见行镜像（自动滚动/列表绑定随之同步），复制命令复制
    当前可见行；`ClassifyLine` 识别 `error:`/`warning:` 行首与编译器诊断 `: error:`/`: warning:` 片段，
    5000 行裁剪同步维护统计与可见行。错误列表新增排序模式（严重性→文件/文件→位置/消息）、按文件分组
    `FilteredRows`（文件头显示路径与条数、双击头折叠/展开、组内保持当前排序）、筛选汇总 `SummaryText`，
    原 `FilteredItems` 保留并支持排序。回归：`RetainedR929FindOutputErrorTests`（历史去重/裁剪/JSON、
    查找分组/折叠/筛选/非分组排序、输出分类/过滤/复制/计数/裁剪、错误排序/筛选/分组折叠/汇总/去重清空）。
  - R9.30 设计器智能标记/工具箱拖放/属性重置（IDE 侧）：新增 `DesignSmartTagCatalog` 与画布选中控件右上角
    智能标记按钮（`▾`），菜单提供 Dock 预设（无/填满/上下左右，勾选当前值）、Anchor 预设（左上/右上/左下/
    右下/水平拉伸/垂直拉伸/四边拉伸，勾选当前值）、在父容器中居中（按内容区/内边距计算并清除 Dock）、
    重置布局属性、置于顶层/底层、锁定/解锁控件、重置外观/全部属性；操作统一走撤销历史并刷新。
    工具箱项支持拖放到设计器画布：`DesignToolboxDrag` 文本前缀负载编码 `(DesignItemKind, CustomType)`，
    `DesignToolboxDrop.FindDropParent` 按落点取最深的未锁定可见容器（锁定祖先/后继均跳过），
    `ResolvePlacement` 将新控件居中到落点并钳制在容器内容区/窗体客户区内（支持 TabControl 当前页），
    拖放添加同样维护 Tab 顺序并记录撤销/状态提示。属性面板每行新增 `↺` 重置按钮（`(Name)`/`Parent` 与
    事件页禁用）、头部新增“重置全部属性”；`DesignPropertyReset` 按控件类型恢复默认值（几何/边距/最小最大/
    Dock/Anchor/文本/外观/颜色/字号/数值范围/条目/列/页签/布局流/分隔条/事件/提示等），支持单属性、
    布局、外观、全部及窗体根属性重置，始终保留控件名称、父容器、自定义类型与事件绑定。
    回归：`RetainedR930DesignerTests`（智能标记预设/勾选/锁定文案/居中计算、属性重置逐项与类型默认值/
    保留项/窗体根、工具箱拖放编解码/父容器判定/落点钳制）。
  - R9.31 编辑器与调试器增强（IDE 侧 + 调试会话）：编辑器新增 `BracketMatcher`（按词法 token 匹配
    `()`/`[]`/`{}`，忽略字符串/注释，光标位于括号上或紧邻右侧时返回配对）与 `BracketHighlightRenderer`
    背景方框高亮；`CodeIndentation` 自动缩进（回车继承当前行缩进、`{`/`(`/`[` 后增一级、`{|}` 自动拆成
    三行并吞掉右括号前空白、选区回车替换保留缩进、保留 CRLF；行首空白处输入 `}` 自动退一级缩进）；
    `CodeFolding` 按跨行花括号块生成折叠区域并接入 `FoldingManager` 折叠边距（字符串/注释/单行块忽略），
    编辑器右键菜单新增“全部折叠/展开全部折叠”。调试器新增 `DebugDataTip`（悬停提取标识符/`.member`
    成员链并在暂停帧局部变量中求值显示“表达式 = 值”，暂停时优先于语义悬停）；`DebuggerExceptionSettings`
    异常设置（所有异常或按异常类型启用，匹配简单名/全名并沿基类链，异常设置对话框支持勾选常见类型、
    添加自定义类型、恢复默认，Debug 菜单“异常设置…”）；断点命中条件 `BreakpointHitCondition`
    （`>= N`、`== N`/`= N`、`% N`，纯数字等价 `>= N`）与命中次数计数（`BreakpointHit` 回传并在断点列表
    显示“已命中 N 次”，支持单断点/全部重置）；日志断点 `DebugLogFormatter` 支持 `{表达式}` 插值、
    `{{`/`}}` 转义与求值失败占位，命中时输出到输出面板且不暂停（可与条件/命中条件组合）；断点面板/
    右键菜单/调试菜单新增“命中条件…/日志消息…/重置命中/异常设置”入口。回归：
    `RetainedR931EditorDebuggerTests`（括号匹配配对与跳过字符串/注释、自动缩进回车/拆行/选区/CRLF/`}` 退级、
    折叠区域计算、DataTip 提取与求值、异常设置类型/基类/克隆、命中条件解析与判定、日志消息格式化、
    调试会话命中计数/重置/日志断点/按类型异常暂停、服务断点选项与列表显示）。
  - R9.32 语言后置件 `params` + `out var`（绑定层 + 三后端 + `.coa`）：
    `params` 形参校验（必须为末位形参且类型为数组，非法时报诊断）；调用支持展开形式
    （多余位置实参/命名元素逐个转换为元素类型并打包成数组）、正规形式（单个数组实参
    可隐式转换为形参数组类型时直接传递，位置与命名路径均支持）、零实参与可选参数
    组合；重载解析按元素类型评分并区分展开形式惩罚（非 params / 正规形式优先于展开
    形式），构造器/成员/静态/命名空间/类内调用统一走参数重排（默认值、params、byref）。
    `out var` 内联声明按形参类型推断局部变量，支持声明初始化器、条件、返回、成员调用、
    字符串等任意表达式位置，修正 `out var` 传给 ref 形参的修饰符校验；IL 发射器
    递归收集表达式内 out var 局部槽（含变量初始化器/对象创建/数组/成员/元素/转换/
    条件访问/lambda 等），解释器 copy-in/out 缺省初始化与 native 变量槽按需分配三端
    一致。`.coa` 函数参数记录与类/接口签名携带 params 位，跨库消费保留可变参数语义。
    回归：`RetainedR932ParamsOutVarTests`（解释器三端一致输出：展开/正规数组/零实参/
    命名/重载择优/类成员/构造器；非法 params 末位/数组校验、out var 传 ref 诊断；
    IL E2E、Native windows-x64/x86 E2E、`.coa` 跨库 params 往返）。
  - R9.33 COCOA 品牌标识（C#/Co 双轨 + 产物/模板/IDE）：新增 C# `Cocoa.CodeAnalysis.CocoaBranding`
    与 Co `Cocoa.Compiler/CodeGen/CocoaBranding.co`、`Cocoa.CoaFormat/CoaBranding.co` 作为单一事实源，
    固定 6 行 ASCII Logo（414 字节）与版本 `1.0.0`（无时间戳固定字节）；CLI `--version`/`-V` 与 IDE
    关于对话框显示 Logo，CLI `new` 模板、IDE 模板、C#/Co 设计器生成的窗体/用户控件与 `.Design.co`
    头部写入 Logo 注释头。产物静默嵌入且不打印运行时 banner：托管 PE 元数据根追加 `#CocoaLogo`
    流（流数 6），native PE/ELF `.cocoa` 元数据根追加 `#CocoaLogo` 流，`.coa` 根写入
    `(branding "...")` 节点（C#/Co 双写，C# 读侧校验并忽略，checksum 覆盖）；`EmitArtifactCache`
    升级 `v2` 避免复用旧产物。回归：`CocoaBrandingArtifactTests`（Logo 格式/托管 PE/native PE/ELF/`.coa`）、
    `BrandingParityProbe`（C#/Co 字节一致）、`CoaWriterTests`/`ManagedPeWriterDifferentialTests`、
    CLI `--version`/`new` 模板头、设计器生成头回归。
  - R9.34 IDE 新建项目新增界面项目模板：`Templates/ui`（`Program.co` + `MainWindow.co` + `MainWindow.Design.co` + `Project.coproj`，引用 `System.UI`/`System.UI.Skia`，`Subsystem=Windows`、`Platform=anycpu`），向导类别顺序加入 `UI`（`UI Cocoa`，窗体图标）；`NewProjectService` 含内嵌兜底并在创建时复制 `libCocoaUISkia.dll`/`libSkiaSharp.dll`，同时修复默认 `Managed` 后端不应写入无效 `<Backend>Managed</Backend>`。IDE Debug/Release 随带 UI `.coa` 库与 `libCocoaUISkia.dll`，发布到 `Z:\Cocoa.Demos\ide`。回归：`RetainedR934IdeUiTemplateTests`（模板列表、创建文件/头注释/项目字段/引用/后端校验与项目解析）。
  - C# 侧编解码与 Co 侧 `.Design.co` 格式互通（尚无 NativeControlHost 实时预览）。
- 建窗参数：`FormBorderStyle/FormWindowState` 只在宿主建窗前（`Application.Run` 前）生效；
  运行中修改只更新属性并重画，不重建 HWND。`CreateParams` 每次读取按当前属性重新生成。
- 宿主：承载 `libCocoaUISkia.dll` 时使用其注册的 `CocoaHostWindow` 类（正常标题栏/
  最小化/最大化/关闭）。边框缩放为非模态：每帧 `SetWindowPos`，缩放过程中控件持续
  重排/绘制（不消失、不白屏）。DPI 缩放自动生效（WPF 语义）：应用用逻辑 DIP 布局，
  平台/宿主读取窗口 DPI 并把绘制换算到物理像素；`Window.DpiScale` 可查询当前值，
  `DpiChanged` 在跨显示器 DPI 变化时触发。测试/CI 可用内置 `HeadlessWindowHost`
  直接驱动 `Application.Run(window, host)`，`Scale` 模拟不同 DPI。
  缺少 shim DLL 时窗口退回内建 `BUTTON` 类：标题栏正常，但渲染不可用（Skia 后端初始化
  会明确报错退出，不再回退 GDI）。
- 渲染调度：`OnDemand` 下**程序化修改纯外观属性**（颜色/选中/数值等）需由控件调用
  `InvalidateVisual()` 或应用调用 `Window.Invalidate()`；否则空闲时不会出帧。
  自定义控件应遵循同一约定。
- 调度器目前单线程（无渲染线程）：`Invalidate → 下一轮消息循环统一渲染 → 离屏提交 → 呈现`；
  空闲按最近计时器到期（上限 16ms）休眠，不做 `MsgWaitForMultipleObjects` 阻塞等待。
- `string.Split` 的 IL facade 重定向已修复（`Split(char)` → BCL `Split(char[])` params 展开），
  设计器 reader 使用正常 `Split`；回归见 `StringMembersTests.IlE2e_StringSplit_ParamsFacade`。

## 8. 路线

| 切片 | 内容 |
|------|------|
| R2 | ✅ 输入控件（TextBox/CheckBox/RadioButton/ComboBox）+ ScrollViewer + 样例（2026-12-09） |
| R3 | ✅ 窗体设计器 MVP：`System.UI.Design` 模型/生成/回读 + `DesignSurface` + Designer 样例（2026-12-09） |
| R4a | ✅ 设计器增强：层级列表、属性面板、撤销/重做、微调/Apply 编辑（2026-12-09） |
| R4b-1 | ✅ 多选/框选、网格吸附、六向对齐、层级拖拽重排、RadioButton（2026-12-09） |
| R4b-2 | ✅ 嵌入 Avalonia IDE（`src/Cocoa.IDE`）+ ComboBox/ScrollViewer 进设计器（2026-12-09） |
| R5a | ✅ 布局补齐：Grid（Auto/Pixel/Star/Span）+ Margin + 水平/垂直对齐 + `GridUI` 样例（2026-12-09） |
| R5b | ✅ Calculator 迁移到保留式（Grid 5×4 + 命令对象 + `Window.KeyHandler`/`IKeyHandler` 键盘钩子）（2026-12-09） |
| R5c | ✅ 新增 ProgressBar/Slider/GroupBox/TreeView/Separator；迁移 BasicUI/AdvancedUI/DeclarativeUI；删除即时控件 API；NativeUI 改低层样例（2026-12-09） |
| R6 | ✅ DockPanel + NumericUpDown + TabControl + Min/Max 尺寸 + `DockUI` 样例（2026-12-09） |
| R7 | ✅ ScrollViewer 竖向滚动条（拖动）+ UIElement.ToolTip 悬停提示（2026-12-09） |
| P0 | ✅ `Window : Control`：窗口进入视觉树（Bounds/统一 Render/文本裁剪）（2026-12-09） |
| P2 | ✅ `Application` 消息循环 + `Dispatcher`/`DispatcherTimer` + 失效驱动渲染（OnDemand/Continuous）+ 系统重绘/平台时钟（2026-12-09） |
| P1 | ✅ WinForms 类层次 `ScrollableControl → ContainerControl → Window` + `ActiveControl` 焦点链 + `Point`/`CreateParams`/`FormBorderStyle`/`FormWindowState`（建窗时生效）（2026-12-10） |
| P3 | ✅ 布局门面：`LayoutEngine`/`LayoutEventArgs` + `PerformLayout`/`SuspendLayout`/`ResumeLayout`/`OnLayout` + `DisplayRectangle`/`AutoSize` + `DockStyle`/`Anchor`（默认 `Panel`）+ 实例成员重载解析修复（2026-12-10） |
| P3.5 | ✅ 移除 GDI 后端（`GdiRenderBackend`/`GdiTextEngine`/`Win32GDIBackend`/`RetainedDesktopHost`），Skia 成为唯一渲染器；NativeUI 改为 managed + Skia（2026-12-10） |
| P4 | ✅ 绘制门面：`ControlStyles` + `OnPaint(PaintEventArgs)` + `Paint` 事件 + `Invalidate(Rect)` 脏矩形（2026-12-10） |
| P5 | ✅ 设计器分层：`.Design.co` 仅含控件字段 + `InitializeComponent`（无基类/构造函数）；用户 partial 承载基类/构造函数/事件；Save 自动补用户骨架（2026-12-10） |
| P6-M1 | ✅ 平台中立 API：`WindowOptions` + `IPlatformWindow.CreateWith` + `IMessageBox`/`Win32MessageBox`；`CreateParams` 降为 Win32 专用（2026-12-10） |
| R8 | ✅ `ListBox`：条目/选中/键盘/鼠标/滚轮/滚动条/`SelectedIndexChanged`；设计器支持 ListBox（2026-12-10） |
| R9 | ✅ 对话框：`ShowDialog`/`Owner`/`DialogResult`/`AcceptButton`/`CancelButton`、`Button.Click`/`DialogResult`、嵌套模态循环与宿主工厂；`ShowDialogOutcome`（WPF `bool?` 等价三态）（2026-12-10） |
| R9.1 | ✅ 设计器补全：右键 Z 顺序（置顶/置底）、剪贴板菜单、ListBox 预览/属性、Visible/Enabled/ToolTip/Checked/MaxLength/DialogResult 属性（2026-12-11） |
| R9.2 | ✅ 外观属性：`UIElement.Foreground/Background/FontSize`、Skia 单段字号文本、设计器颜色/字号编辑与画布预览、`.Design.co` 往返（2026-12-15） |
| R9.3 | ✅ Tab 顺序：`Control.TabIndex` 稳定排序、设计器点击式编号（工具栏/视图菜单）、`.Design.co` 往返、隐藏/禁用控件运行时跳过（2026-12-16） |
| R9.4 | ✅ 容器：`Panel`/`GroupBox` 嵌套子控件（工具箱添加、文档大纲层级、拖动/删除/复制粘贴子树、相对坐标属性、`.Design.co` 往返）、Panel/GroupBox 背景绘制（2026-12-16） |
| R9.5 | ✅ UserControl：运行时 `UserControl`（Content/Padding/Background/命中/焦点）、新建用户控件模板、基类识别与根属性/事件、项目内用户控件自动进入工具箱、窗体引用与 `.Design.co` 往返（2026-12-16） |
| R9.6 | ✅ Dock/Anchor：设计器属性编辑、`.Design.co` 往返、画布停靠预览与锚定图示、根 `Canvas` 停靠/锚定运行时布局（2026-12-16） |
| R9.7 | ✅ 设计器控件补全：NumericUpDown/ProgressBar/Slider/Separator/TreeView 工具箱/属性/预览/事件/`.Design.co` 往返；运行时新增 `ValueChanged`/`SelectedChanged` 事件与自定义外观支持（2026-12-16） |
| R9.8 | ✅ 父容器：属性面板 `Parent` 下拉切换（保持屏幕位置、自动环检测）、右键「选择父容器 / 移入移出」、跨容器拖动自动改父级、`.Design.co` 父子关系往返（2026-12-16） |
| R9.9 | ✅ TabControl：设计器多页签容器（页签标题/SelectedIndex/每页独立 Canvas/隐藏页预览切换/嵌套与父容器操作/`.Design.co` 往返）；运行时 `SelectedIndexChanged` 与背景色支持（2026-12-16） |
| R9.10 | ✅ 布局属性：设计器 `Margin`/`MinWidth`/`MaxWidth`/`MinHeight`/`MaxHeight`/根 `Padding` 编辑、画布预览与 `.Design.co` 往返；Canvas 运行时 Min/Max 尺寸生效（2026-12-16） |
| R9.11 | ✅ UserControl 合成预览：宿主设计器读取项目内 UserControl 的 `.Design.co` 递归渲染子控件（嵌套/背景/Padding/Dock/隐藏页/循环保护），文件变化后自动重读；实例拖动/选中/属性编辑保持可用（2026-12-16） |
| R9.12 | ✅ 控件扩展：ListView/DataGridView/MenuStrip/ToolStrip/StatusStrip 运行时交互与事件、工具箱图标、属性/事件编辑、画布预览与 `.Design.co` 往返（2026-12-16） |
| R9.13 | ✅ IDE 工程体验：新建窗体、文件重命名/删除确认与 `.coproj`/配对窗体/标签/项目属性同步、最近项目摘要与清理失效项、错误列表筛选/排序/去重、调试多标签未保存编译与状态提示（2026-12-16） |
| R9.14 | ✅ 控件与通用对话框：MessageBox/文件/文件夹/颜色对话框、ContextMenuStrip、MenuStrip 子菜单/分隔线/快捷键提示、TextBox 多行/密码/只读/选区 API、FlowLayoutPanel、SplitContainer、DataGridView 单元格编辑、ListView 排序与复选框（2026-12-16） |
| R9.15 | ✅ 设计器体验升级：工具箱分组/折叠/搜索、新控件与属性接入模型/编解码/预览/图标/代码生成、ContextMenuStrip 绑定、智能对齐与等间距参考线、TabControl 页签管理、撤销重做去重与事件/代码同步（2026-12-16） |
| R9.16 | ✅ IDE 日常开发体验：断点列表/启用禁用/条件断点、监视窗口、Debug/Release 配置、启动参数持久化与传递、项目引用与多项目启动/调试、全局查找替换、书签、快速打开（2026-12-16） |
| R9.17 | ✅ IDE 日常体验打磨：编辑器右键菜单、监视/断点/书签/查找结果右键菜单、查找结果单项替换、快速打开最近切换、导航历史后退/前进、转到行、状态栏配置显示（2026-12-16） |
| R9.18 | ✅ 设计器命中修复：预览整矩形命中（`ICustomHitTest`）、单击即时刷新属性、双击先选中、拖动 3px 阈值防抖动（2026-12-16） |
| R9.19 | ✅ 代码导航与重构：语义查找所有引用（Shift+F12）、跨文件符号重命名（Ctrl+R）、Peek 定义浮窗（Alt+F12）、行注释/取消注释（Ctrl+K,C/U）（2026-12-16） |
| R9.20 | ✅ 调试器深化：调用栈帧切换与逐帧局部/监视求值、首次异常断点、立即窗口、解释器异常钩子与 `throw`（2026-12-16） |
| R9.21 | ✅ 编辑器效率包：自研代码格式化（Ctrl+K,D）、Tab 代码片段展开、TODO 任务列表、导航栏（类型/成员下拉）（2026-12-16） |
| R9.22 | ✅ 设计器进阶：对齐/分布工具条跳过锁定控件、控件锁定（画布/属性/设计文件往返）、属性分类与搜索、事件绑定向导（2026-12-16） |
| R9.23 | ✅ 运行时质量/发布：命中按父容器/窗口裁剪、窗口测量失效、禁用重画清焦点、DrawList 自动扩容、WPF 风格自动 DPI 缩放（DIP 布局/`Window.DpiScale`/`DpiChanged`/`WM_DPICHANGED`/Skia 自动缩放）、`Viewbox` 缩放容器、`HeadlessWindowHost` 无窗口宿主、Skia 上下文幂等清理、IDE 依赖瘦身（2026-12-16） |
| R9.24 | ✅ 运行时控件深化：ComboBox 弹层滚动（6 行弹层、滚轮/滚动条拖动/键盘自动滚动、点外关闭不重开）、NumericUpDown 直接键入整数（Enter/Tab/失焦提交钳制、Esc 取消、Backspace/Delete）、ListView/DataGridView 表头拖动列宽（相邻联动、最小宽度、`GetColumnWidth`）、`ControlsGallery` 可滚动样例（Dark/Light）（2026-12-17） |
| R9.25 | ✅ 自研停靠外壳：`DockLayout` 模型 + `DockHost`（中央文档固定、四侧工具窗口页签组、页签拖动停靠提示/关闭/组菜单/分隔条、布局持久化与重置）、主窗口 13 个工具窗口停靠化、设计器工具箱拆分为 `DesignerToolboxView` 并接入主窗口/独立设计器 `DockHost`（2026-12-17） |
| R9.26 | ✅ 可扩展工具栏：`ToolbarModel` 模型与动态工具栏（显隐/排序/分组分隔/滚轮滚动/重置）、工具菜单与工具栏菜单/自定义对话框、外部工具增删改与启动、`RegisterToolbarCommand`/`UnregisterToolbarCommand` 运行期扩展、`IdeSettings.Toolbar` 持久化与未注册扩展状态恢复（2026-12-17） |
| R9.25f | ✅ 停靠检查器整理：属性与文档大纲拆为 2 个独立停靠页签（普通/设计器标签同步切换、独立设计器窗口同步），移除解决方案资源管理器面板内重复标题头（2026-12-17） |
| R9.27 | ✅ 可自定义键位：`KeybindingModel`/`KeybindingDefaults`（规范化/别名/和弦/禁用/冲突检测/重置/状态覆盖）、动态 `Window.KeyBindings` 与菜单快捷键同步、编辑器快捷键统一走键位模型、工具菜单“键盘快捷方式…”对话框（录制/编辑/冲突提示/恢复默认）、`IdeSettings.Keybindings` 持久化（2026-12-17） |
| R9.28 | ✅ 编辑器标签体验：标签组（拆分/新建/切换条/移动/关闭组/关闭其它，扁平镜像兼容）、预览标签（快速打开原位替换、斜体显示、编辑/保存/双击固定、标签右键菜单）、会话恢复（解决方案/标签组/活动标签/预览/光标，`IdeSettings.EditorSession`，跳过缺失文件、启动恢复）（2026-12-17） |
| R9.29 | ✅ 查找/输出/错误列表增强：查找/替换历史（`SearchHistory` 去重/容量/持久化/历史菜单）、全局查找结果按文件分组/折叠/文本筛选/非分组切换、输出错误/警告/常规分类过滤、文本筛选、计数汇总与复制可见行、5000 行裁剪同步、错误列表排序模式/按文件分组折叠/筛选汇总（2026-12-17） |
| R9.30 | ✅ 设计器智能标记/工具箱拖放/属性重置：画布智能标记菜单（Dock/Anchor 预设勾选、居中、置顶置底、锁定、重置布局/外观/全部）、工具箱拖放到画布（落点取最深容器、居中钳制、自定义 UserControl）、属性行 `↺` 单属性重置与“重置全部属性”、`DesignPropertyReset` 按控件类型默认值（2026-12-17） |
| R9.31 | ✅ 编辑器与调试器增强：括号匹配高亮（词法 token 跳过字符串/注释）、自动缩进（回车继承/增级/`{|}` 拆行/`}` 退级/CRLF）、代码折叠（跨行花括号块 + 折叠边距 + 全部折叠/展开）、调试 DataTip（成员链提取 + 暂停帧求值）、异常设置（按类型/基类链/对话框/自定义类型/恢复默认）、断点命中条件与命中计数（单/全部重置）、日志断点（`{expr}` 插值/不暂停/输出面板）（2026-12-17） |
| R9.32 | ✅ 语言后置件 `params` + `out var`：`params` 末位/数组校验、展开/正规（直接数组）/零实参/命名实参、元素类型重载评分与展开形式优先、构造器/成员/静态/命名空间调用统一重排；`out var` 内联声明类型推断、初始化器/条件/成员调用/字符串等表达式位置、修饰符校验；解释器/IL/Native 三后端一致与 `.coa` 跨库 params 保留（2026-12-17） |

## 9. 渲染调度（P2）

```
Main
 └─ RetainedSkiaHost.Run(window)        // Skia 唯一渲染器
      └─ Application.Run(window, RetainedHost)
           loop:
             host.Pump(io)              // PeekMessage/Dispatch + 输入采样
             dispatcher.ProcessTimers(now)
             dispatcher.ProcessQueue()
             host.NeedsRepaint() → window.Invalidate()
             window.SetClientSize(w, h) // 尺寸变化 → MarkLayoutDirty
             window.HandleInput(io)     // 鼠标/键盘/文本/IME（变化 → Invalidate）
             if window.NeedsRender():
                 host.Render(window)    // DrawList → 后端离屏合成 → 呈现
                 window.MarkRendered()
             else:
                 host.Sleep(≤16ms 或最近计时器)
```

- `RenderMode.OnDemand`（默认）：只有失效/布局脏/输入变化/系统重绘才出帧；空闲 CPU 接近 0。
- `RenderMode.Continuous`：每帧渲染（动画、实时缩放等），由应用显式开启。
- `Window.Invalidate()` 只标重画；`MarkLayoutDirty()` 同时标重画；
  `Update()/Refresh()` 为 WinForms 语义的轻量别名。
- `InvalidateMeasure()` → `Window.MarkLayoutDirty()`；`InvalidateVisual()` →
  `Window.Invalidate()`（仅外观变化）。
- 模型复用：`Window.HandleInput` 仍负责输入路由；`Application` 只负责“何时渲染”。
- 模态/长任务可用 `Application.DoEvents()` 保持 UI 响应；`Application.Exit()` 请求退出。
- 当前无独立渲染线程（Co 无 delegate/Thread），合成仍在 UI 线程；帧结构已按
  “更新 → 离屏合成 → 呈现”分层，后续可在 `IWindowHost.Render` 处换成线程/命令缓冲。

## 10. WinForms 类层次与建窗参数（P1）

类层次（对齐 WinForms 的骨架，仍为保留式、无每控件 HWND / GDI+ `OnPaint` / Component/Site）：

```
UIElement → Control → ScrollableControl → ContainerControl → Window
```

| WinForms | Cocoa UI | 说明 |
|---|---|---|
| `ScrollableControl` | `ScrollableControl` | `AutoScroll`/`AutoScrollMinSize`/`AutoScrollPosition`；滚动执行由布局引擎或 `ScrollViewer` 一类容器承担 |
| `ContainerControl` | `ContainerControl` | `ActiveControl` 唯一焦点源；`OnActiveControlChanged` 扩展点 |
| `Form` | `Window` | 继承 `ContainerControl`；`Focused` 是 `ActiveControl` 的兼容只读别名 |
| `FormBorderStyle` | `FormBorderStyle` | None/FixedSingle/Fixed3D/FixedDialog/Sizable/FixedToolWindow/SizableToolWindow |
| `FormWindowState` | `FormWindowState` | Normal/Minimized/Maximized → `ShowCmd` 1/2/3 |
| `CreateParams` | `CreateParams` | `Window.CreateParams` 按当前属性生成（成员为属性） |
| `Control.Focus()` | `Control.Focus()` | 沿 Parent 链找 Window/ContainerControl → `SetActiveControl` |

建窗流程：`Window.CreateParams`（`Caption/Width/Height/Style/ExStyle/ShowCmd`）→
`IPlatformWindow.Create(title, w, h, style, exStyle, showCmd)` → `Win32Window.Create`
（`CreateWindowExW` + `ShowWindow(showCmd)`）。无 Skia shim 时回退 `BUTTON` 类，
样式额外 OR `0x0000000B`（`WS_TABSTOP|WS_GROUP|WS_VISIBLE` 兜底）。

边框映射：

| FormBorderStyle | Style（低 16 位） | ExStyle |
|---|---|---|
| None | `0x0000` | `0` |
| FixedSingle / Fixed3D / FixedToolWindow | `0xCA0000` | Fixed3D 加 `WS_EX_CLIENTEDGE 0x200`；ToolWindow 加 `WS_EX_TOOLWINDOW 0x80` |
| FixedDialog | `0xC80000` | `0` |
| Sizable / SizableToolWindow | `0xCF0000`（`WS_OVERLAPPEDWINDOW`） | SizableToolWindow 加 `WS_EX_TOOLWINDOW 0x80` |

限制：样式/窗口状态在 `Application.Run` 建窗前读取一次；运行中修改不会重建 HWND。

示例：

```cocoa
var w = new MainWindow()
w.FormBorderStyle = FormBorderStyle.FixedDialog
w.FormWindowState = FormWindowState.Maximized
return RetainedSkiaHost.Run(w)
```

## 11. 布局门面（P3）

WinForms 形态的布局入口，容器仍由自身 `Measure/Arrange` 实现：

| WinForms | Cocoa UI | 说明 |
|---|---|---|
| `LayoutEngine` | `LayoutEngine` | `Measure/Arrange` 委托子元素；`Layout(container,args)` 返回 true 可整体接管 |
| `LayoutEngines.Default` | `LayoutEngines.Default()` | 默认引擎（单例） |
| `Control.PerformLayout()` | `UIElement.PerformLayout()` | 路由到所属 `Window.PerformLayoutCore()`；无窗口时派发 `OnLayout` |
| `SuspendLayout/ResumeLayout` | 同名（含 `ResumeLayout(bool)`） | 挂起期间合并失效；恢复时一次布局 |
| `Layout` 事件 | `protected override OnLayout(LayoutEventArgs)` | `AffectedControl/AffectedProperty` |
| `DisplayRectangle` | `DisplayRectangle` | 默认 = Bounds；`Window`/`Border` 扣 Padding |
| `AutoSize` | `AutoSize` | 不参与 Stretch，按内容期望尺寸排列 |
| `DockStyle` | `DockStyle` | None/Top/Bottom/Left/Right/Fill（默认 `Panel` 与根 `Canvas` 消费） |
| `AnchorStyles` | `AnchorStyles`（i32 位值） | `Anchor = AnchorStyles.Top \| AnchorStyles.Left`；默认 Top\|Left |

默认 `Panel` 布局：

1. 按子元素顺序处理 `Dock`（`Fill` 占据当前剩余区域，建议放最后）；
2. 未 Dock 的子元素按 `Anchor` 与 `Left/Top/Width/Height` 定位；容器尺寸变化时
   右/下锚定跟随，左右/上下同时锚定则拉伸。

示例：

```cocoa
var panel = new Panel()
var header = new TextBlock()
header.Height = f32(24.0)
header.DockStyle = DockStyle.Top
panel.Children.Add(header)

var body = new Panel()
body.DockStyle = DockStyle.Fill
panel.Children.Add(body)

w.SuspendLayout()
header.Text = "Title"
w.ResumeLayout()   // 合并为一次布局，触发 OnLayout
```

限制：`Dock/Anchor` 目前由默认 `Panel` 与根 `Canvas` 布局消费（设计器生成的窗体根控件即
`Canvas`）；`StackPanel/Grid/DockPanel` 仍使用各自 WPF 风格规则。运行中修改 `Window`
边框/状态不会重建 HWND（同 P1）。

## 12. 绘制与失效（P4）

WinForms 风格的绘制入口与局部失效：

| WinForms | Cocoa UI | 说明 |
|---|---|---|
| `ControlStyles` | `ControlStyles`（i32 位值） | 常用子集：`UserPaint`/`Selectable`/`DoubleBuffer` 等 |
| `Control.SetStyle/GetStyle/UpdateStyles` | 同名 | `SetStyle(styles, bool)`；`Selectable` 同步 `Focusable` |
| `Control.OnPaint` | `UIElement.OnPaint(PaintEventArgs)`（虚） | 默认调用 `RenderCore`；子类可覆盖 |
| `Paint` 事件 | `Control.Paint`：`(UIElement, PaintEventArgs) -> void` | 默认绘制前触发；无订阅者安全跳过 |
| `PaintEventArgs.Graphics` | `PaintEventArgs.Graphics` / `Context` | 即 `RenderContext`（DrawList + 主题 + 字体） |
| `PaintEventArgs.ClipRectangle` | 同名 | 当前为控件 `Bounds` |
| `Invalidate(Rectangle)` | `Invalidate(Rect)` / `Window.Invalidate(Rect)` | 累积脏矩形；后端仍整帧重画 |
| `Invalidate()` | 同名 | 整帧失效并清空脏矩形 |
| `Update()` / `Refresh()` | 同名 | 整帧失效（清空脏矩形） |

绘制流程：

```
Window.RenderTo(drawList)
 └─ Render(ctx)                     // 可见性 + 文本裁剪
      └─ OnPaint(PaintEventArgs)     // WinForms 风格入口
           ├─ Paint 事件（Control）  // 订阅者自定义绘制
           └─ RenderCore(ctx)        // 默认绘制（现有控件覆盖此方法）
```

自定义绘制示例：

```cocoa
class Badge extends Control
{
    public constructor()
    {
        Width = f32(24.0)
        Height = f32(24.0)
    }

    public override function OnPaint(e: PaintEventArgs): void
    {
        let ctx = e.Context
        ctx.CircleFilled(f32(12.0), f32(12.0), f32(10.0), ctx.Color(0))
        ctx.Text(f32(8.0), f32(6.0), ctx.Color(0), "!")
    }
}
```

样式与失效：

```cocoa
panel.SetStyle(ControlStyles.Selectable, false)   // 同步 Focusable = false
panel.Invalidate(new Rect(x, y, w, h))            // 累积局部脏矩形
panel.Invalidate()                                // 整帧失效
```

语义说明：

- `ControlStyles` 的 `DoubleBuffer` / `OptimizedDoubleBuffer` / `AllPaintingInWmPaint`
  在保留式管线中为**兼容性标志**：整棵树每帧一次性提交，天然无闪烁；这些标志不改变行为。
- `UserPaint` / `StandardClick` / `StandardDoubleClick` 等目前只存储，供控件与设计器查询；
  `Selectable` 与 `Focusable` 同步。
- `Invalidate(Rect)` 只累积脏矩形并请求一帧；`IRenderBackend` 仍是整帧提交，
  局部重绘（GPU scissor / 脏区合成）留待后端优化。
- `MarkRendered()` 清空脏矩形；`MarkLayoutDirty()` / `Invalidate()` 视为整帧失效。
- `Paint` 事件使用函数类型（不是具名 delegate），可在 `EventProbe` 等控件上直接 `+=`。

## 13. 平台中立 API（P6-M1）

公开 API 不再要求 Win32 的 `Style/ExStyle/ShowCmd`；各平台后端自行映射：

| 类型 | 说明 |
|---|---|
| `WindowOptions` | 平台中立建窗选项：`Title/Width/Height`、`Decorations`、`Resizable`、`Dialog`、`ToolWindow`、`ClientEdge`、`InitiallyMinimized/Maximized`；`Normalize()` 做尺寸下限保护 |
| `Window.CreateWindowOptions()` | 由当前 `Title/尺寸/FormBorderStyle/FormWindowState` 生成 `WindowOptions` |
| `IPlatformWindow.CreateWith(options)` | 跨平台建窗入口；Win32 实现负责映射到 `WS_*`/`WS_EX_*`/ShowWindow |
| `IPlatformWindow.Create(title,w,h,style,exStyle,showCmd)` | Win32 专用兼容入口（保留） |
| `IMessageBox` | 平台中立错误/提示框：`ShowError/ShowInfo` |
| `Win32MessageBox` | `IMessageBox` 的 Win32 实现（`User32.MessageBoxW`） |

`Window.CreateWindowOptions` 与 `CreateParams` 的映射保持一致：

| FormBorderStyle | Decorations | Resizable | Dialog | ToolWindow | ClientEdge | Win32 Style/ExStyle |
|---|---|---|---|---|---|---|
| None | false | false | false | false | false | `0` / `0` |
| FixedSingle | true | false | false | false | false | `0xCA0000` / `0` |
| Fixed3D | true | false | false | false | true | `0xCA0000` / `0x200` |
| FixedDialog | true | false | true | false | false | `0xC80000` / `0` |
| Sizable | true | true | false | false | false | `0xCF0000` / `0` |
| FixedToolWindow | true | false | false | true | false | `0xCA0000` / `0x80` |
| SizableToolWindow | true | true | false | true | false | `0xCF0000` / `0x80` |

输入已经是平台中立形态：`ImGuiIO`（鼠标/键盘/文本/IME/滚轮）由 `IPlatformWindow.Pump`
填充，`Window.HandleInput` 只消费语义状态；`WM_*` 常量仅存在于 `Backends/Win32*`。

> `CreateParams` 仍保留给 Win32 后端/兼容代码；新平台代码应使用 `WindowOptions`。
> 宿主错误提示已改为 `IMessageBox`（`RetainedSkiaHost` 不再直接引用 `User32`）。

## 14. 对话框（R9）

WinForms 风格模态对话框的最小面：

| 成员 | 语义 |
|---|---|
| `Window.ShowDialog()` / `ShowDialog(owner)` | 创建独立平台窗口并**嵌套运行**消息循环；返回 WinForms `DialogResult` |
| `Window.ShowDialogOutcome()` / `ShowDialogOutcome(owner)` | WPF `bool?` 等价三态：返回 `DialogOutcome`（`None/True/False`） |
| `Window.DialogResult` | WinForms 结果；`ShowDialog` 在未设置结果直接关闭时映射为 `Cancel` |
| `DialogOutcome` | `None`（WPF `null`）/ `True`（OK/Yes/Retry）/ `False`（Cancel/No/Abort/Ignore 等） |
| `Window.Owner` | 拥有者窗口（`ShowDialog(owner)` 设置） |
| `Window.AcceptButton` / `CancelButton` | Enter / Esc 触发对应按钮的 `Click`（焦点在按钮上时由该按钮自己处理 Enter） |
| `Window.Close()` / `IsClosed()` | 关闭窗口 / 查询关闭状态；模态循环据此退出 |
| `Button.Click` | 函数类型事件：命令执行之后触发 |
| `Button.DialogResult` | 点击后写回所属窗体结果并关闭窗体 |
| `Button.PerformClick()` | 以编程方式触发点击 |
| `IWindowHostFactory` | 为窗口创建 `IWindowHost`；`SkiaWindowHostFactory` 是 Skia 实现 |
| `Application.SetHostFactory(...)` | 安装宿主工厂；`RetainedSkiaHost` 启动时自动安装 |

```co
var dialog = new Window()
dialog.Title = "Confirm"
dialog.FormBorderStyle = FormBorderStyle.FixedDialog

var panel = new StackPanel()
var ok = new Button()
ok.Content = "OK"
ok.DialogResult = DialogResult.OK
var cancel = new Button()
cancel.Content = "Cancel"
cancel.DialogResult = DialogResult.Cancel
panel.Children.Add(ok)
panel.Children.Add(cancel)

dialog.Content = panel
dialog.AcceptButton = ok
dialog.CancelButton = cancel

let result = dialog.ShowDialog(owner)
if result == DialogResult.OK
{
    // WinForms 风格
}

// WPF 风格（bool? 等价；Co 暂不支持可空值类型）
let outcome = dialog.ShowDialogOutcome(owner)
if outcome == DialogOutcome.True
{
    // 接受
}
else if outcome == DialogOutcome.None
{
    // 未设置结果直接关闭（WPF null）
}
```

`DialogResult → DialogOutcome` 映射：

| DialogResult | DialogOutcome |
|---|---|
| `None` | `None`（WPF `null`） |
| `OK` / `Yes` / `Retry` | `True` |
| `Cancel` / `No` / `Abort` / `Ignore` | `False` |

行为约定：

- **嵌套循环**：`Application` 进入对话框前保存 `_host/_window/_io/_dispatcher`，退出后恢复；
  `DoEvents`/`Exit` 始终作用于最内层窗口，递归 `ShowDialog` 也成立。
- **关闭路径**：点击带 `DialogResult` 的按钮 → 写回结果并 `Close()`；点 X / 直接 `Close()`
  → WinForms `ShowDialog` 返回 `Cancel`，WPF 风格 `ShowDialogOutcome` 返回 `None`；
  Esc → `CancelButton`；Enter → `AcceptButton`。
- **弹层优先**：ComboBox 等弹层打开时 Esc 先关弹层，不会误触发对话框 Cancel。
- **Win32 边框缩放**：自定义边框拖动只对可缩放窗口（`WS_THICKFRAME`）生效，且要求点击落在
  本窗口外框内、本窗口为前台；模态对话框打开时拖动 owner 不会改变对话框尺寸，
  `FixedDialog`/`FixedSingle` 等固定边框窗口不可缩放。
- **Owner 模态**：当前只泵对话框宿主，Owner 不参与消息循环（其输入在对话框关闭后才被处理）；
  Win32 级别的 owner 禁用/居中尚未实现。

样例会：`samples/Samples/UI/DialogUI`（Show Dialog 按钮 → OK/Cancel 模态窗口；状态行同时显示 `DialogResult` 与 `DialogOutcome`）。

