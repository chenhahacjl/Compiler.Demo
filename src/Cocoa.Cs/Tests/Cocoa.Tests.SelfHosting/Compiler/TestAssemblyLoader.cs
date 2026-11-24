using System.IO;
using System.Reflection;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>
    /// 测试用程序集加载：**从字节加载**而非 Assembly.LoadFile。
    /// 默认 ALC 无法卸载程序集，LoadFile 会持续锁定文件 → 整套测试运行时
    /// RebuildB1Probe 重写 %TEMP%\B1.final.dll 报 IOException（文件被另一进程使用）。
    /// 反射用途（取类型/EntryPoint 调用）不需要物理路径，字节加载足够。
    /// </summary>
    internal static class TestAssemblyLoader
    {
        public static Assembly Load(string path) => Assembly.Load(File.ReadAllBytes(path));
    }
}
