using System;
using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>
    /// nint/nuint（原生整型）标量与数组元素（B7）：
    /// - 标量：i32→nint 隐式、nint→i64 隐式、显式 (i32) 窄化；
    /// - 数组：newarr/ldelem/stelem 使用 System.IntPtr / System.UIntPtr TypeRef
    ///   （用 ELEMENT_TYPE_I/U 作 newarr 元素 token 会被 CLR 判 BadImageFormatException）；
    /// - 集合表达式目标类型 `nuint[]` / `nint[]` 与空数组。
    /// 编译并运行，断言 exit=42。
    /// </summary>
    public class NativeIntArrayProbe
    {
        private readonly ITestOutputHelper _o;
        public NativeIntArrayProbe(ITestOutputHelper o) { _o = o; }

        [Fact]
        public void NativeInt_ScalarAndArrays_Run()
        {
            var src =
                "function Main(): i32\n" +
                "{\n" +
                "    var a = new nint[3]\n" +
                "    a[0] = 5\n" +
                "    a[1] = 7\n" +
                "    if (i32)a[0] + (i32)a[1] != 12 { return 1 }\n" +
                "    if a.Length != 3 { return 2 }\n" +
                "    var b: nuint[] = [nuint(9), nuint(11)]\n" +
                "    if (i32)b[0] + (i32)b[1] != 20 { return 3 }\n" +
                "    var c: nint[] = [3, 4]\n" +
                "    if (i32)c[1] - (i32)c[0] != 1 { return 4 }\n" +
                "    var d: nuint[] = []\n" +
                "    if d.Length != 0 { return 5 }\n" +
                "    var s: nint = 5\n" +
                "    var t: i64 = s\n" +
                "    if (i32)t != 5 { return 6 }\n" +
                "    return 42\n" +
                "}\n";

            var hex = SelfHostedEndToEndTests.RunSelfDriver(src);
            _o.WriteLine("hex head=" + hex.Substring(0, Math.Min(40, hex.Length)));
            Assert.False(hex.StartsWith("ERR:", StringComparison.Ordinal),
                "自编失败: " + hex.Substring(0, Math.Min(400, hex.Length)));

            var dir = Path.Combine(Path.GetTempPath(), "cocoa-nint-array", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var dll = Path.Combine(dir, "T.dll");
            File.WriteAllBytes(dll, SelfHostedEndToEndTests.HexToBytes(hex));
            File.WriteAllText(Path.Combine(dir, "T.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");

            var psi = new System.Diagnostics.ProcessStartInfo("dotnet")
            {
                WorkingDirectory = dir,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add(dll);
            using var proc = System.Diagnostics.Process.Start(psi)!;
            var errTask = proc.StandardError.ReadToEndAsync();
            var outTask = proc.StandardOutput.ReadToEndAsync();
            if (!proc.WaitForExit(60000))
            {
                try { proc.Kill(true); } catch { }
                proc.WaitForExit(5000);
            }

            var err = errTask.Result;
            _o.WriteLine("exit=" + proc.ExitCode + " err=" + err.Substring(0, Math.Min(400, err.Length)));
            Assert.Equal(42, proc.ExitCode);
        }
    }
}
