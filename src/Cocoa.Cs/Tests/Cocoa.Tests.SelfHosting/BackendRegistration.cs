using Cocoa.CodeGen.Managed;
using Cocoa.CodeGen.Interpreter;
using Cocoa.CodeGen.Native;
using Cocoa.CodeGen.ObjectFormat.PE;
using System.Runtime.CompilerServices;

namespace Cocoa.Tests.SelfHosting
{
    /// <summary>
    /// 自举测试程序集模块初始化：注册拆分后的 managed/native 后端发射委托与解释器求值委托。
    /// Cocoa.Tests.SelfHosting 独立测试工程副本（与原 Cocoa.Tests/BackendRegistration.cs 同构）。
    /// </summary>
    internal static class BackendRegistration
    {
        [ModuleInitializer]
        internal static void RegisterBackends()
        {
            ManagedBackend.Register();
            NativeBackend.Register();
            InterpreterBackend.Register();

            // 重复编译缓存：每个探针都会用 Cs 前端重建一次 self-host 编译器（同一 runner 模板
            // 在多个用例间完全相同），开启后同进程/跨进程只发射一次。
            Cocoa.CodeAnalysis.EmitArtifactCache.Enable();
        }
    }
}