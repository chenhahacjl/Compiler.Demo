# Linux 平台审计（P6-A）

> 状态：📋 审计完成（2026-12-10，随 P3.5 移除 GDI 后）
> 范围：评估 System.UI 移植到 Linux 的阻塞点、改造顺序与后端选型。
> 本文只做分析与计划，不含实现改动。

## 1. 结论

- **工具链不是主要风险**：native 后端已支持 Linux x86_64（ELF、裸 syscall 运行时、按 target 条件编译）。
- **阻塞集中在 UI 平台层**：窗口/消息泵/输入/IME/剪贴板 + Skia 原生库 + present 路径。
- 推荐路线：**先收口平台中立 API → 再用 SDL3 实现第一个 Linux 后端 → Skia 保持唯一渲染器（先 CPU 光栅，后 GPU）**。
- 公开 API 的 Win32 泄漏面很小：主要是 `CreateParams.Style/ExStyle/ShowCmd`，以及宿主里直接用的 `MessageBoxW`。

## 2. 分层现状

```
Retained / Controls / Design / Threading / Text / ImGui*
        │  纯托管、平台无关
Platform: IPlatformWindow / IClipboard          ← 平台接缝（签名仍偏 Win32）
Rendering: IRenderBackend / IRenderTarget / RenderOptions
        │
Backends: Win32PlatformWindow / Win32Window / Win32Clipboard / Win32RenderTarget
System.UI.Skia: SkiaRenderBackend + native/skia_shim.c
        │
Cocoa.CodeGen.Native: PE / ELF
```

平台引用计数（含注释，`Win32|User32|Kernel32|Imm32|WM_*|nint`）：

| 文件 | 计数 |
|---|---|
| `Backends/Win32Window.co` | 55 |
| `Backends/Win32Imports.co` | 45 |
| `Backends/Win32Clipboard.co` | 24 |
| `Backends/Win32PlatformWindow.co` | 21 |
| `Backends/Win32RenderTarget.co` | 6 |
| `Retained/` + `Controls/` + `Design/` + `Threading/` | **4（仅注释）** |

结论：**保留式核心已经平台中立**，Win32 全部收在 `Backends/Win32*`。

## 3. 可移植性分级

| 层 | 状态 | 说明 |
|---|---|---|
| `Retained/`、`Controls/`、`Design/`、`Threading/` | ✅ 纯托管 | 无窗口/图形 API |
| `ImGui`、`ImGuiDrawList`、`ImGuiIO` | ✅ 纯托管 | 顶点/文本记录 |
| `Text/ITextEngine` | ✅ 抽象 | 由后端注入实现 |
| `Rendering/IRenderBackend`、`IRenderTarget` | ✅ 接缝 | `nint` 句柄语义需按平台注明 |
| `Platform/IPlatformWindow` | ⚠️ 需收口 | `Create(style, exStyle, showCmd)` 是 Win32 概念 |
| `Platform/IClipboard` | ✅ 接缝 | `GetText/SetText` |
| `Backends/Win32*` | ❌ Windows | 需 SDL3 / X11 实现 |
| `System.UI.Skia` | ⚠️ 半可移植 | 依赖 Windows shim `libCocoaUISkia.dll` |
| `Cocoa.CodeGen.Native` | ✅ 已有 Linux | ELF + syscall 运行时 |
| managed 目标 `net48` | ⚠️ Windows | Linux 走 native ELF（或另行评估 .NET/Mono） |

## 4. 编译器/工具链现状（有利条件）

- `RuntimeFunctionEmitter.Linux.cs`：x86_64 裸 syscall（read/write/ioctl/mmap/nanosleep/clock_gettime/exit_group）。
- `RuntimeFunctionEmitter.LinuxFile/LinuxSha/LinuxSelf.cs`：文件、环境、进程、SHA256、自省。
- `Cocoa.CodeGen.ObjectFormat/ELF`：ELF 可执行/共享库；`LinuxEmitEndToEndTests`、`LinuxSharedExeTests` 覆盖。
- `.coproj` 支持 `TargetOs` 与按目标选择源文件：Windows-only 源在 Linux 目标会被门禁拒绝。
- `LinuxKernel32ShimTests`：`GetTickCount/Sleep/Beep/ExitProcess` 有 shim；`MessageBox` 明确不支持。
- `LinuxNativeProjectEmitTests`：项目级 Linux native 产物已可生成。

→ **移植的主要工作量不在编译器，而在 UI 平台后端。**

## 5. 公开 API 的 Win32 泄漏

| 点 | 现状 | 建议 |
|---|---|---|
| `CreateParams.Style/ExStyle/ShowCmd` | Win32 位标志 | ✅ M1：新增平台中立 `WindowOptions`（`Decorations`/`Resizable`/`InitiallyMaximized`…）；`CreateParams` 标为 Win32 提示 |
| `FormBorderStyle` | WinForms 枚举 | 保留语义，由平台后端映射到窗口装饰 |
| `Window.CreateParams` | 返回 Win32 结构 | 保留为 Win32 后端专用；跨平台入口改用 `WindowOptions` |
| `Win32Window` 的 `WM_*` | 已在 Backends 层 | 保持；对外只暴露语义输入事件 |
| `MessageBoxW` | `RetainedSkiaHost` 直接调用 User32 | ✅ M1：抽象为 `IMessageBox`（`Win32MessageBox` 为 Win32 实现） |
| `ShowDialog` 宿主 | 需要为模态窗口创建平台窗口 | ✅ R9：`IWindowHostFactory` + 嵌套循环；Linux 实现该工厂即可复用对话框面 |
| `NativeHandle(): nint` | 语义随平台变化 | 文档注明（HWND / X11 Window / `SDL_Window*`） |
| `net48` 目标 | 仅 managed | Linux 用 native ELF；managed Linux 另行评估 |

## 6. Linux 后端选型

| 方案 | 窗口 | 输入/IME | 剪贴板 | Skia 上屏 | 评价 |
|---|---|---|---|---|---|
| **SDL3** | ✅ | ✅（IME 事件） | ✅ | 纹理/Surface | **推荐**：一站式，C ABI 简单 |
| X11 直连 | ✅ | ⚠️ 需 XIM | ⚠️ selection | XPutImage/GLX | 代码量大 |
| Wayland 直连 | ✅ | ⚠️ text-input 协议碎片化 | ⚠️ data-device | shm/EGL | 先不选 |
| GTK/Qt | ✅ | ✅ | ✅ | 需嵌入 | 引入大依赖，偏离自研 |

推荐新增独立库 `Cocoa.UI.Sdl`：

- `Sdl3PlatformWindow : IPlatformWindow`
- `Sdl3Clipboard : IClipboard`
- `RetainedSdlHost`（对应 `RetainedSkiaHost`）

## 7. 呈现路径

- **现状（Windows）**：Skia CPU 光栅 → DIB → `SetDIBitsToDevice`。
- **Linux 第一版**：Skia CPU 光栅（`sk_surface_new_raster_direct`）→ `SDL_UpdateTexture` + `SDL_RenderPresent`（或 X11 `XPutImage`）。
- **第二版（可选）**：Skia GPU surface（OpenGL/Vulkan）→ SDL/GL swapchain；`IsHardwareAccelerated()` 返回 true。
- `IRenderBackend` 的 `BeginFrame/Submit/EndFrame` 不变，只需替换 shim 的 present 实现。

## 8. 里程碑

| 阶段 | 内容 | 验收 |
|---|---|---|
| **M1** | ✅ 平台中立 API：`WindowOptions`、`IPlatformWindow.CreateWith`、`IMessageBox`/`Win32MessageBox`；`CreateParams` 降为 Win32 专用（2026-12-10） | Windows 行为不变，测试全绿 |
| **M2** | `skia_shim` POSIX 版 + `libSkiaSharp.so` 部署 | Linux 上能清屏、画三角形与文本 |
| **M3** | `Cocoa.UI.Sdl`：`Sdl3PlatformWindow` + `Sdl3Clipboard` + `RetainedSdlHost` | RetainedUI 在 Linux 启动，输入/滚动/文本框可用 |
| **M4** | IME、剪贴板、光标、DPI 细节 | 中文输入、复制粘贴、缩放正常 |
| **M5**（可选） | Skia GPU surface | 帧率/CPU 占用达标 |

规模（相对）：M1 = S，M2 = M，M3 = L，M4 = M，M5 = M。

## 9. 风险

- **shim 需要第二实现**（POSIX）：接口窄，可控，但需在 Linux CI 上编译验证。
- **native 跨模块接口分派**：`vtable ... was not emitted (unreachable)` 仍未统一；Linux 第一阶段可用 managed(.NET/Mono) 或单模块合并构建规避。
- **IME**：SDL3 与 fcitx/ibus 的差异需实机验证。
- **字体**：`skia_shim.c` 硬编码 `C:\Windows\Fonts\*`；Linux 需 fontconfig 或内置字体列表。
- **发布形态**：`net48` 与 native x64 的双目标策略需明确 Linux 的产物与部署方式。

## 10. 不在本期范围

- Wayland 原生后端、GPU 渲染、Wayland/X11 混合。
- 设计器在 Linux 的完整可用性（先保证运行时）。

## 11. 证据索引

- `src/Cocoa.UI/Platform/IPlatformWindow.co`、`IClipboard.co`
- `src/Cocoa.UI/Backends/Win32*.co`
- `src/Cocoa.UI/Rendering/*`
- `src/Cocoa.UI.Skia/native/skia_shim.c`
- `src/Cocoa.Cs/CodeGen/Cocoa.CodeGen.Native/RuntimeFunctionEmitter.Linux*.cs`
- `src/Cocoa.Cs/CodeGen/Cocoa.CodeGen.ObjectFormat/ELF/*`
- `src/Cocoa.Cs/Tests/Cocoa.Tests.CodeGen/CodeGen/Elf/*`
- `src/Cocoa.Cs/Tests/Cocoa.Tests.Integration/Projects/LinuxNativeProjectEmitTests.cs`
- `src/Cocoa.Cs/Tests/Cocoa.Tests.CodeAnalysis/Targeting/LinuxKernel32ShimTests.cs`
