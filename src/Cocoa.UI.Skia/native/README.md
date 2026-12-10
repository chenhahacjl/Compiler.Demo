# System.UI.Skia 原生资产（方案 A：二进制入库）

本目录存放 System.UI 的 Skia 软件光栅后端所需原生文件，随仓库提交，消费方通过
`<Content Include=".../native/win-x64/xxx.dll" CopyToOutput="true" />` 部署到 exe 同目录。

## 内容

| 文件 | 来源 | 说明 |
| --- | --- | --- |
| `win-x64/libSkiaSharp.dll` | NuGet `SkiaSharp.NativeAssets.Win32` **2.88.9** | SkiaSharp 官方原生库（x64） |
| `win-x86/libSkiaSharp.dll` | NuGet `SkiaSharp.NativeAssets.Win32` **2.88.9** | SkiaSharp 官方原生库（x86） |
| `win-x64/libCocoaUISkia.dll` | 本仓库 `skia_shim.c` 自建 | 导出 `WINAPI` C ABI，运行期 `LoadLibraryW("libSkiaSharp.dll")` + `GetProcAddress` |
| `win-x86/libCocoaUISkia.dll` | 本仓库 `skia_shim.c` + `skia_shim.def` 自建 | 同上（32 位构建；`.def` 保证导出名为无 `@N` 修饰的 `cocoa_ui_*`） |

`skia_shim.c` 不使用 Skia 头文件/SDK/导入库，只按 SkiaSharp 2.88.9 的 C ABI 动态取符号；
因此只需固定版本的 `libSkiaSharp.dll` 就能工作，升级 SkiaSharp 时须核对 ABI（见
`docs-dev/plan/UI库规划.md` §20 与渲染计划 §4.3/4.4）。

## 构建 shim

```cmd
tools\build-ui-shim.cmd
```

- x64：默认 `gcc`（MinGW-w64 x86_64）。
- x86：需要 32 位工具链，推荐 `zig cc -target x86-windows-gnu`（脚本自动探测
  `zig` 或 `python -m ziglang`）；也可设置 `MINGW32_BIN` 指向 i686 MinGW。
- 输出覆盖 `win-x64/libCocoaUISkia.dll` 与 `win-x86/libCocoaUISkia.dll`。

## 许可证

- `libSkiaSharp.dll`：SkiaSharp / Skia，MIT 与第三方许可，见
  `LICENSE-SkiaSharp.txt`、`THIRD-PARTY-NOTICES-SkiaSharp.txt`。
- `libCocoaUISkia.dll` / `skia_shim.c`：本仓库自研代码，遵循仓库许可证。

## 校验

`SHA256SUMS.txt` 记录入库二进制的 SHA256；更新二进制时同步更新。
