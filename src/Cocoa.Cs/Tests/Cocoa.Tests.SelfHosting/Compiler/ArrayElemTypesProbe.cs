using System;
using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>
    /// 数组元素类型 TypeRef 按需注册（newarr token）：
    /// 之前 IlDriver 只登记 i32/string/bool/char 四种元素类型，f64[]/u8[]/i16[]/u32[]/i64[] 等
    /// 直接报 `Unresolved array element type`（也是 SDK 发射链卡住的第一层）。
    /// 本探针编译并运行一个混用这些元素类型的程序，断言 exit=42。
    /// </summary>
    public class ArrayElemTypesProbe
    {
        private readonly ITestOutputHelper _o;
        public ArrayElemTypesProbe(ITestOutputHelper o) { _o = o; }

        [Fact]
        public void MixedPrimitiveArrays_Run()
        {
            var src =
                "function Main(): i32\n" +
                "{\n" +
                "    let a = new u8[2]\n" +
                "    a[0] = 9\n" +
                "    a[1] = 20\n" +
                "    let b = new i16[2]\n" +
                "    b[0] = -7\n" +
                "    b[1] = 9\n" +
                "    let c = new u32[2]\n" +
                "    c[0] = 4\n" +
                "    c[1] = 2\n" +
                "    let d = new f64[2]\n" +
                "    d[0] = 1.5\n" +
                "    d[1] = 2.5\n" +
                "    let e = new i64[2]\n" +
                "    e[0] = 3000000000\n" +
                "    e[1] = 1\n" +
                "    return i32(a[0]) + i32(a[1]) + i32(b[0]) + i32(b[1]) + i32(c[0]) + i32(c[1]) +\n" +
                "        i32(d[0] + d[1]) + i32(e[0] - 3000000000 + e[1])\n" +
                "}\n";

            var hex = SelfHostedEndToEndTests.RunSelfDriver(src);
            _o.WriteLine("hex head=" + hex.Substring(0, Math.Min(40, hex.Length)));
            Assert.False(hex.StartsWith("ERR:", StringComparison.Ordinal),
                "自编失败: " + hex.Substring(0, Math.Min(400, hex.Length)));

            var dir = Path.Combine(Path.GetTempPath(), "cocoa-arrelem", Guid.NewGuid().ToString("N"));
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
