# Retained UI 手册（WPF 风格，R1）

> 状态：R1（2026-12-09）——保留式控件树核心：视觉树、测量/排列、渲染、命中、焦点、Tab、键盘/鼠标、命令。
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
| `ICommand` | 命令接口（Co 暂不支持多播 delegate/事件，故对齐 WPF `ICommand`） |

集合：`UIElement.Children` 为 `UIElementCollection`（`Add/Remove/Clear/Count` + `this[i]`）。

## 4. 输入与焦点

- 鼠标按下：命中测试 → 获得焦点（`Focusable`）→ 捕获；抬起时派发给捕获控件。
- Button：按下并在内部抬起触发；聚焦后 `Enter/Space` 触发。
- `Tab` / `Shift+Tab`：按视觉树顺序循环焦点（`Window.FocusNext`）。
- 焦点视觉：Button 绘制 `ImGuiCol.Focus` 外框。
- 悬停：每帧按鼠标位置更新，Button 使用 Hover 填充色。

## 5. 构建与测试

```powershell
dotnet src\Cocoa.Cs\Tools\Cli\Cocoa.Cli\bin\Debug\net9.0\cocoa.dll build -p src\Cocoa.UI\System.UI.coproj --no-incremental
dotnet src\Cocoa.Cs\Tools\Cli\Cocoa.Cli\bin\Debug\net9.0\cocoa.dll build -p src\Cocoa.UI.Skia\System.UI.Skia.coproj --no-incremental
dotnet src\Cocoa.Cs\Tools\Cli\Cocoa.Cli\bin\Debug\net9.0\cocoa.dll build -p samples\Samples\UI\RetainedUI\RetainedUI.coproj --no-incremental
```

- 样例：`samples/Samples/UI/RetainedUI/`（Window → Border → StackPanel → TextBlock/Button，命令更新计数）。
- 测试：`Cocoa.Tests.CodeAnalysis/RetainedCoreTests.cs`（布局顺序、渲染文本、命中、Tab、键盘/鼠标命令、焦点）。
- 回归：跨库基类 IL 发射（`CoaInheritanceThreeBackendTests.Il_E2e_CrossLibrary_Derived_BaseCtor`）。

## 6. 已知限制（R1）

- 控件集仅 R1：尚无 `TextBox/CheckBox/RadioButton/ComboBox/ScrollViewer/Grid/DockPanel`（R2）。
- 无样式/属性继承/数据绑定/路由事件冒泡；`Click` 用 `ICommand` 单命令。
- 无裁剪与滚动容器；无虚拟化。
- 无多播事件/`+=`；无 XAML。
- 布局只支持内容自适应与交叉方向拉伸；无对齐（HorizontalAlignment/VerticalAlignment）、无 Margin。
- 设计器为 R3：`.uidesign` 模型 + 生成 `*.Design.co`（`InitializeComponent()`，设计器独占生成文件）。

## 7. 路线

| 切片 | 内容 |
|------|------|
| R2 | `TextBox`（复用编辑/剪贴板/IME）、`CheckBox`、`RadioButton`、`ComboBox`、`ScrollViewer`；迁移现有样例 |
| R3 | 窗体编辑器 MVP：工具箱、画布选择/拖拽/缩放、属性面板、层级树、撤销、预览、生成 `*.Design.co` |
| 收尾 | 迁移 Calculator/BasicUI 等，删除即时模式控件 API（保留 `ImGui` 作为底层） |
