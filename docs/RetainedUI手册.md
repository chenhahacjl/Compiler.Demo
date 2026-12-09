# Retained UI 手册（WPF 风格，R1）

> 状态：R2（2026-12-09）——保留式控件树：视觉树、测量/排列、渲染、命中、焦点、Tab、键盘/鼠标、命令；
> 输入控件（TextBox/CheckBox/RadioButton/ComboBox）与 ScrollViewer 已落地。
> 目标：最终全量替换立即模式控件 API；`ImGui`/`ImGuiDrawList`/后端保留为底层渲染与输入设施。

## 1. 架构

```
Window（根）
  └─ Border（背景/边框/内边距）
       └─ StackPanel（纵向/横向）
            ├─ TextBlock
            └─ Button（Command）
```

- **保留对象树**：控件是长期存在的类实例，状态在字段里，不再靠 id + Storage。
- **布局**：`Measure(availableW, availableH)` 计算 `DesiredSize`；`Arrange(x, y, w, h)` 设置 `Bounds`
  并排列子元素；`Window` 在布局失效时统一触发。
- **渲染**：`Render(RenderContext)`；`RenderContext` 封装 `ImGuiDrawList` + 主题 + 字体度量。
- **输入**：`Window.HandleInput(ImGuiIO)` 做命中测试、焦点、指针捕获、按键边沿；
  `Control` 提供 `OnPointerDown/Up`、`OnKeyPressed` 钩子。
- **宿主**：`RetainedHost` 循环 `Pump → HandleInput → Render → 后端呈现`；
  `RetainedDesktopHost`（GDI）/ `System.UI.Skia.RetainedSkiaHost`（Skia，失败回退 GDI）。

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

## 3. R1 控件与 API

| 类型 | 说明 |
|------|------|
| `Window` | 根窗口：`Title/Width/Height`、`Content`、`Padding`、`Background`、`Style`、`Focused/Hovered`、`HandleInput`/`Render` |
| `UIElement` | 视觉树基类：`Parent/Children/Bounds/DesiredSize/Name/Visible`、`Measure/Arrange/Render/HitTest/CollectFocus` |
| `Control` | 可交互：`Focusable/IsFocused/IsHovered/IsEnabled/Focus()`、指针/键盘钩子 |
| `Panel` | 抽象容器基类 |
| `StackPanel` | `Orientation`（纵向/横向）、`Spacing` |
| `Border` | `Content`、`Padding`、`Background`、`BorderColor` |
| `TextBlock` | `Text`、`Foreground` |
| `Button` | `Content`、`Command`（`ICommand.Execute()`）、点击/Enter/Space 触发 |
| `TextBox` | `Text`/`MaxLength`；点击落位、拖选、方向键/Home/End、Shift 选择、Backspace/Delete、Ctrl+A/C/X/V、IME 组合预览、水平滚动 |
| `CheckBox` | `Content`/`IsChecked`；点击整行（含标签文字）或 Enter/Space 切换 |
| `RadioButton` + `RadioGroup` | `Content`/`Group`/`IsChecked`；同组互斥，点击整行或 Enter/Space 选中 |
| `ComboBox` | `Items`/`SelectedIndex`；点击/Enter/Space 展开，Up/Down 改选，Esc 关闭，弹层点击选择 |
| `ScrollViewer` | `Content`/`ViewportHeight`/`VerticalOffset`；裁剪绘制 + 滚轮滚动（R2 无滚动条） |
| `ICommand` | 命令接口（Co 暂不支持多播 delegate/事件，故对齐 WPF `ICommand`） |

集合：`UIElement.Children` 为 `UIElementCollection`（`Add/Remove/Clear/Count` + `this[i]`）。

## 4. 输入与焦点

- 鼠标按下：命中测试 → 获得焦点（`Focusable`）→ 捕获；抬起时派发给捕获控件。
- Button：按下并在内部抬起触发；聚焦后 `Enter/Space` 触发。
- CheckBox / RadioButton：点击**整行（框 + 标签文字）**切换（WinForms 习惯）；聚焦后 `Enter/Space` 同样生效。
- ComboBox：点击/`Enter/Space` 展开；弹层由 `Window.Popup` 在整棵树之后绘制，保证覆盖；
  `Up/Down` 改选、`Enter` 确认、`Esc` 关闭，弹层内点击选择。
- TextBox：点击落位并按拖动选区、方向键/Home/End、Shift 选择、Backspace/Delete、Ctrl+A/C/X/V、
  IME 组合预览（下划线）与组合内光标、超宽水平滚动；`Enter/Esc` 取消焦点。
- ScrollViewer：滚轮在视口内滚动，内容裁剪绘制。
- `Tab` / `Shift+Tab`：按视觉树顺序循环焦点（`Window.FocusNext`）。
- 焦点视觉：Button 绘制 `ImGuiCol.Focus` 外框；TextBox/ComboBox 使用焦点边框。
- 悬停：每帧按鼠标位置更新，Button/ComboBox 使用 Hover 填充色。

## 5. 构建与测试

```powershell
dotnet src\Cocoa.Cs\Tools\Cli\Cocoa.Cli\bin\Debug\net9.0\cocoa.dll build -p src\Cocoa.UI\System.UI.coproj --no-incremental
dotnet src\Cocoa.Cs\Tools\Cli\Cocoa.Cli\bin\Debug\net9.0\cocoa.dll build -p src\Cocoa.UI.Skia\System.UI.Skia.coproj --no-incremental
dotnet src\Cocoa.Cs\Tools\Cli\Cocoa.Cli\bin\Debug\net9.0\cocoa.dll build -p samples\Samples\UI\RetainedUI\RetainedUI.coproj --no-incremental
```

- 样例：`samples/Samples/UI/RetainedUI/`（Window → Border → StackPanel → TextBlock/TextBox/Button/CheckBox/RadioButton/ComboBox/ScrollViewer；
  命令更新计数/文本，Tab/Enter/Space/鼠标/文本编辑/剪贴板/组合框弹层/滚动均已验证）。
- 测试：`RetainedCoreTests`（布局顺序/渲染文本/命中/Tab/键盘/鼠标/焦点）、
  `RetainedControlsTests`（TextBox 编辑/选区/剪贴板/IME、CheckBox/RadioButton 含**标签点击**、ComboBox 弹层、ScrollViewer 滚轮）。
- 回归：跨库基类 IL 发射（`CoaInheritanceThreeBackendTests.Il_E2e_CrossLibrary_Derived_BaseCtor`）。

## 6. 已知限制（R2）

- 控件集：尚无 `Grid/DockPanel/TabControl/ToolTip/NumericUpDown` 等（后续切片）。
- 无样式/属性继承/数据绑定/路由事件冒泡；`Click` 用 `ICommand` 单命令（无多播 `+=`）。
- 无对齐（Horizontal/VerticalAlignment）、无 Margin；ScrollViewer/ComboBox 暂无滚动条。
- ComboBox 弹层最多 6 行；无虚拟化；`Window.Popup` 一次仅一个弹层。
- 无 XAML。
- 设计器为 R3：`.uidesign` 模型 + 生成 `*.Design.co`（`InitializeComponent()`，设计器独占生成文件）。

## 7. 路线

| 切片 | 内容 |
|------|------|
| R2 | ✅ 输入控件（TextBox/CheckBox/RadioButton/ComboBox）+ ScrollViewer + 样例（2026-12-09） |
| R3 | 窗体编辑器 MVP：工具箱、画布选择/拖拽/缩放、属性面板、层级树、撤销、预览、生成 `*.Design.co` |
| 收尾 | 迁移 Calculator/BasicUI 等，删除即时模式控件 API（保留 `ImGui` 作为底层） |
