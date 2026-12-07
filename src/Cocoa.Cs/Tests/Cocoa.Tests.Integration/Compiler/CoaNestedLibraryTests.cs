using System;
using System.Diagnostics;
using System.IO;
using Xunit;

namespace Cocoa.Tests.Integration.Compiler
{
    /// <summary>
    /// B9：嵌套类型跨 `.coa` 库 round-trip——库外层类内的 public 嵌套类经 .coa 序列化/读回后
    /// 仍按 NestedClass 结构发射，消费方可按 `Outer.Inner` 构造并访问成员。
    /// </summary>
    public class CoaNestedLibraryTests
    {
        [Fact]
        public void Library_With_NestedClass_RoundTrips_And_AppRuns()
        {
            var root = CliTestRunner.NewTempDir("coa-nested");
            var libDir = Path.Combine(root, "NestedLib");
            var appDir = Path.Combine(root, "App");
            Directory.CreateDirectory(libDir);
            Directory.CreateDirectory(appDir);

            File.WriteAllText(Path.Combine(libDir, "Nested.co"), @"namespace NestedLib
{
    public class Outer
    {
        public class Inner
        {
            public field V: i32
        }
    }
}
");
            File.WriteAllText(Path.Combine(libDir, "NestedLib.coproj"), @"<Project Version=""1"">
  <PropertyGroup Label=""Language"">
    <Language>Cocoa</Language>
  </PropertyGroup>
  <PropertyGroup Label=""Assembly"">
    <AssemblyName>NestedLib</AssemblyName>
  </PropertyGroup>
  <PropertyGroup Label=""Output"">
    <OutputType>Cocoa</OutputType>
  </PropertyGroup>
  <ItemGroup>
    <Source Include=""*.co"" />
  </ItemGroup>
</Project>
");

            File.WriteAllText(Path.Combine(appDir, "app.co"), @"using NestedLib
using System

function Main(): i32
{
    let i = new Outer.Inner()
    i.V = 42
    return i.V
}
");
            File.WriteAllText(Path.Combine(appDir, "App.coproj"), @"<Project Version=""1"">
  <PropertyGroup Label=""Language"">
    <Language>Cocoa</Language>
  </PropertyGroup>
  <PropertyGroup Label=""Assembly"">
    <AssemblyName>App</AssemblyName>
  </PropertyGroup>
  <PropertyGroup Label=""Output"">
    <OutputType>Executable</OutputType>
  </PropertyGroup>
  <ItemGroup>
    <Source Include=""*.co"" />
    <Reference Include=""../NestedLib/NestedLib.coproj"" />
  </ItemGroup>
</Project>
");

            var appOutputDir = Path.Combine(appDir, "bin", "Debug", "managed", "net9.0");
            var libProject = Path.Combine(libDir, "NestedLib.coproj");
            var libBuild = CliTestRunner.Run($"build \"{libProject}\"", root);
            Assert.True(libBuild.ExitCode == 0, $"lib build failed: {libBuild.Stdout}{libBuild.Stderr}");
            Assert.True(File.Exists(Path.Combine(libDir, "bin", "Debug", "NestedLib.coa")));

            var appProject = Path.Combine(appDir, "App.coproj");
            var appBuild = CliTestRunner.Run($"build \"{appProject}\" -b managed-net --dotnet-runtime net9.0", root);
            Assert.True(appBuild.ExitCode == 0, $"app build failed: {appBuild.Stdout}{appBuild.Stderr}");
            Assert.True(File.Exists(Path.Combine(appOutputDir, "App.exe")));

            var appDll = Path.Combine(appOutputDir, "App.dll");
            var runPsi = new ProcessStartInfo("dotnet", $"\"{appDll}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                WorkingDirectory = appOutputDir,
            };
            using var runProcess = Process.Start(runPsi)!;
            var stdout = runProcess.StandardOutput.ReadToEnd();
            var stderr = runProcess.StandardError.ReadToEnd();
            if (!runProcess.WaitForExit(30000))
            {
                try { runProcess.Kill(entireProcessTree: true); } catch { }
                Assert.True(false, "nested coa app run timeout");
            }

            Assert.True(runProcess.ExitCode == 42, $"app run failed exit={runProcess.ExitCode}: {stdout}{stderr}");
        }
    }
}
