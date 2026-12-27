using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Symbols;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.CodeAnalysis.Syntax.Nodes;
using Cocoa.CodeAnalysis.Syntax.Green;
using Cocoa.IlMetadata;
using Cocoa.CodeGen.Managed;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace Cocoa.Tests.SelfHosting.CodeAnalysis
{
    /// <summary>
    /// 阶段 7 增量五 M5-a3：自举 IlAssembler 与 C# IlAssembler 差分（逐字节 hex）。
    /// 覆盖 InlineNone/InlineI/ShortInlineI/InlineVar/ShortInlineVar/分支/双字节/token 占位。
    /// </summary>
    public class IlAssemblerDifferentialTests
    {
        // 每序列：(name, operandTypeCode, operandValue, targetIndex)
        private static readonly (string Name, int OpType, int Operand, int Target)[][] Sequences =
        {
            new[]
            {
                ("Ldc_I4", 1, 5, -1),
                ("Ret", 0, 0, -1),
            },
            new[]
            {
                ("Ldarg_S", 13, 0, -1),
                ("Stloc_0", 0, 0, -1),
            },
            new[]
            {
                ("Ldloc_S", 13, 2, -1),
                ("Ldc_I4", 1, 42, -1),
                ("Stloc_S", 13, 2, -1),
            },
            new[]
            {
                ("Br_S", 15, 0, 3),
                ("Nop", 0, 0, -1),
                ("Nop", 0, 0, -1),
                ("Ldloc_S", 13, 1, -1),
                ("Ret", 0, 0, -1),
            },
            new[]
            {
                ("Br", 14, 0, 2),
                ("Ldc_I4_S", 5, 7, -1),
                ("Ldc_I4", 1, 9, -1),
                ("Ret", 0, 0, -1),
            },
            new[]
            {
                ("Call", 7, 0, -1),
                ("Ret", 0, 0, -1),
            },
            new[]
            {
                ("Isinst", 8, 0, -1),
                ("Box", 8, 0, -1),
                ("Ldstr", 6, 0, -1),
            },
            new[]
            {
                ("Ceq", 0, 0, -1),
                ("Brfalse_S", 15, 0, 3),
                ("Nop", 0, 0, -1),
                ("Ret", 0, 0, -1),
            },
            new[]
            {
                ("Ldloc", 12, 3, -1),
                ("Ldarg", 12, 1, -1),
                ("Add", 0, 0, -1),
                ("Ret", 0, 0, -1),
            },
            new[]
            {
                ("Ldtoken", 8, 0, -1),
                ("Sizeof", 8, 0, -1),
                ("Ldobj", 8, 0, -1),
                ("Stobj", 8, 0, -1),
                ("Cpobj", 8, 0, -1),
                ("Ret", 0, 0, -1),
            },
            new[]
            {
                ("Unaligned", 5, 1, -1),
                ("Volatile", 0, 0, -1),
                ("Readonly", 0, 0, -1),
                ("Tail", 0, 0, -1),
                ("Ret", 0, 0, -1),
            },
            new[]
            {
                ("Initblk", 0, 0, -1),
                ("Cpblk", 0, 0, -1),
                ("Localloc", 0, 0, -1),
                ("Ckfinite", 0, 0, -1),
                ("Starg", 12, 0, -1),
                ("Ret", 0, 0, -1),
            },
        };

        // 8/4 字节操作数（Ldc_I8/Ldc_R8/Ldc_R4）：(name, operandTypeCode, 位模式, targetIndex)。
        // .co 轨操作数体系为 i32，8 字节按低/高双 32 位经 EmitOperandWide 承载。
        private static readonly (string Name, int OpType, long Bits, int Target)[][] WideSequences =
        {
            new[]
            {
                ("Ldc_I8", 2, 5L, -1),
                ("Ret", 0, 0L, -1),
            },
            new[]
            {
                ("Ldc_I8", 2, -1L, -1),
                ("Ret", 0, 0L, -1),
            },
            new[]
            {
                ("Ldc_I8", 2, 0x140000000L, -1),
                ("Ret", 0, 0L, -1),
            },
            new[]
            {
                ("Ldc_I8", 2, long.MinValue, -1),
                ("Ret", 0, 0L, -1),
            },
            new[]
            {
                ("Ldc_R8", 3, BitConverter.DoubleToInt64Bits(1.0), -1),
                ("Ret", 0, 0L, -1),
            },
            new[]
            {
                ("Ldc_R8", 3, BitConverter.DoubleToInt64Bits(-0.0), -1),
                ("Ret", 0, 0L, -1),
            },
            new[]
            {
                ("Ldc_R4", 4, BitConverter.SingleToInt32Bits(1.5f), -1),
                ("Ret", 0, 0L, -1),
            },
            new[]
            {
                // 栈深：Ldc_I8(+1) Ldc_R8(+1) Pop(-1) Pop(-1) Ret → MaxStack=2
                ("Ldc_I8", 2, 7L, -1),
                ("Ldc_R8", 3, BitConverter.DoubleToInt64Bits(2.5), -1),
                ("Pop", 0, 0L, -1),
                ("Pop", 0, 0L, -1),
                ("Ret", 0, 0L, -1),
            },
            new[]
            {
                // ldtoken +1 / sizeof +1：净 +1 曾漏算 → MaxStack=1
                ("Ldtoken", 8, 0L, -1),
                ("Pop", 0, 0L, -1),
                ("Ret", 0, 0L, -1),
            },
            new[]
            {
                ("Sizeof", 8, 0L, -1),
                ("Pop", 0, 0L, -1),
                ("Ret", 0, 0L, -1),
            },
            new[]
            {
                // stobj/cpobj 净 -2（弹地址+值 / 目标+源）
                ("Ldc_I4", 1, 1L, -1),
                ("Ldc_I4", 1, 2L, -1),
                ("Stobj", 8, 0L, -1),
                ("Ret", 0, 0L, -1),
            },
            new[]
            {
                ("Ldc_I4", 1, 1L, -1),
                ("Ldc_I4", 1, 2L, -1),
                ("Cpobj", 8, 0L, -1),
                ("Ret", 0, 0L, -1),
            },
            new[]
            {
                // initblk/cpblk 净 -3
                ("Ldc_I4", 1, 1L, -1),
                ("Ldc_I4", 1, 2L, -1),
                ("Ldc_I4", 1, 3L, -1),
                ("Initblk", 0, 0L, -1),
                ("Ret", 0, 0L, -1),
            },
            new[]
            {
                ("Ldc_I4", 1, 1L, -1),
                ("Ldc_I4", 1, 2L, -1),
                ("Ldc_I4", 1, 3L, -1),
                ("Cpblk", 0, 0L, -1),
                ("Ret", 0, 0L, -1),
            },
            new[]
            {
                // ldobj/localloc/ckfinite/前缀均净 0
                ("Ldc_I4", 1, 1L, -1),
                ("Ldobj", 8, 0L, -1),
                ("Pop", 0, 0L, -1),
                ("Ret", 0, 0L, -1),
            },
            new[]
            {
                ("Ldc_I4", 1, 1L, -1),
                ("Localloc", 0, 0L, -1),
                ("Pop", 0, 0L, -1),
                ("Ret", 0, 0L, -1),
            },
            new[]
            {
                ("Ldc_R8", 3, BitConverter.DoubleToInt64Bits(1.0), -1),
                ("Ckfinite", 0, 0L, -1),
                ("Pop", 0, 0L, -1),
                ("Ret", 0, 0L, -1),
            },
            new[]
            {
                ("Unaligned", 5, 1L, -1),
                ("Volatile", 0, 0L, -1),
                ("Tail", 0, 0L, -1),
                ("Readonly", 0, 0L, -1),
                ("Nop", 0, 0L, -1),
                ("Ret", 0, 0L, -1),
            },
        };

        [Fact]
        public void SelfHosted_Assembler_Matches_CSha()
        {
            var (output, compileErrors) = RunSelfDriver(BuildDriverSource());
            Assert.True(compileErrors.Count == 0, "COCOMPILE-ERROR: " + string.Join(" | ", compileErrors));

            var selfHex = output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim())
                .ToArray();
            Assert.True(selfHex.Length == Sequences.Length, $"expected {Sequences.Length} sequences, got {selfHex.Length}");

            var failures = new List<string>();
            for (var i = 0; i < Sequences.Length; i++)
            {
                var csharpHex = CSharpAssembleHex(Sequences[i]);
                if (selfHex[i] != csharpHex)
                {
                    failures.Add($"seq-{i}: C#=[{csharpHex}] self=[{selfHex[i]}]");
                }
            }

            Assert.True(failures.Count == 0, "\n" + string.Join("\n", failures));
        }

        [Fact]
        public void SelfHosted_Assembler_WideOperands_Match_CSha()
        {
            var (output, compileErrors) = RunSelfDriver(BuildWideDriverSource());
            Assert.True(compileErrors.Count == 0, "COCOMPILE-ERROR: " + string.Join(" | ", compileErrors));

            var selfLines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim())
                .ToArray();
            Assert.True(selfLines.Length == WideSequences.Length, $"expected {WideSequences.Length} wide sequences, got {selfLines.Length}");

            var failures = new List<string>();
            for (var i = 0; i < WideSequences.Length; i++)
            {
                var (csharpHex, csharpMax) = CSharpWideAssemble(WideSequences[i]);
                var expected = csharpHex + "|" + csharpMax;
                if (selfLines[i] != expected)
                {
                    failures.Add($"wide-{i}: C#=[{expected}] self=[{selfLines[i]}]");
                }
            }

            Assert.True(failures.Count == 0, "\n" + string.Join("\n", failures));
        }

        private static string CSharpAssembleHex((string Name, int OpType, int Operand, int Target)[] sequence)
        {
            var instructions = new IlInstruction[sequence.Length];
            for (var i = 0; i < sequence.Length; i++)
            {
                var (name, _, operand, _) = sequence[i];
                var op = IlOpCodeTable.Get(name);
                object? operandValue = null;
                switch (op.OperandType)
                {
                    case IlOperandType.InlineI:
                        operandValue = operand;
                        break;
                    case IlOperandType.ShortInlineI:
                        operandValue = (sbyte)operand;
                        break;
                    case IlOperandType.InlineVar:
                        operandValue = (ushort)operand;
                        break;
                    case IlOperandType.ShortInlineVar:
                        operandValue = (byte)operand;
                        break;
                    case IlOperandType.InlineString:
                    case IlOperandType.InlineMethod:
                    case IlOperandType.InlineType:
                        operandValue = null;
                        break;
                }

                instructions[i] = new IlInstruction(op, operandValue);
            }

            for (var i = 0; i < sequence.Length; i++)
            {
                var target = sequence[i].Target;
                if (target >= 0 && sequence[i].OpType != 16)
                {
                    instructions[i] = new IlInstruction(IlOpCodeTable.Get(sequence[i].Name), instructions[target]);
                }
                else if (sequence[i].OpType == 16)
                {
                    var count = sequence[i].Operand;
                    var targets = new IlInstruction[count];
                    for (var k = 0; k < count; k++)
                    {
                        targets[k] = instructions[target + k];
                    }

                    instructions[i] = new IlInstruction(IlOpCodeTable.Get(sequence[i].Name), targets);
                }
            }

            var assembler = new IlAssembler();
            foreach (var instr in instructions)
            {
                assembler.Emit(instr);
            }

            var bytes = assembler.Assemble(instructions.ToList());
            var sb = new StringBuilder();
            foreach (var b in bytes)
            {
                sb.Append(b.ToString("x2"));
            }

            return sb.ToString();
        }

        private static (string Hex, int MaxStack) CSharpWideAssemble((string Name, int OpType, long Bits, int Target)[] sequence)
        {
            var instructions = new IlInstruction[sequence.Length];
            for (var i = 0; i < sequence.Length; i++)
            {
                var (name, _, bits, _) = sequence[i];
                var op = IlOpCodeTable.Get(name);
                object? operandValue = op.OperandType switch
                {
                    IlOperandType.InlineI => (int)bits,
                    IlOperandType.InlineI8 => bits,
                    IlOperandType.InlineR => BitConverter.Int64BitsToDouble(bits),
                    IlOperandType.ShortInlineR => BitConverter.Int32BitsToSingle((int)bits),
                    IlOperandType.ShortInlineI => (sbyte)(int)bits, // unaligned. 前缀（1 字节对齐）
                    _ => null,
                };
                instructions[i] = new IlInstruction(op, operandValue);
            }

            var assembler = new IlAssembler();
            foreach (var instr in instructions)
            {
                assembler.Emit(instr);
            }

            var list = instructions.ToList();
            var bytes = assembler.Assemble(list);
            var sb = new StringBuilder();
            foreach (var b in bytes)
            {
                sb.Append(b.ToString("x2"));
            }

            return (sb.ToString(), assembler.ComputeMaxStack(list));
        }

        private static (string Output, List<string> CompileErrors) RunSelfDriver(string driverSource)
        {
            var root = RepoRoot();
            var compilerDir = Path.Combine(root, "src", "Cocoa.Co", "Cocoa.Compiler");
            var trees = ImmutableArray.CreateBuilder<SyntaxTree>();
            foreach (var file in Directory.GetFiles(compilerDir, "*.co", SearchOption.AllDirectories)
                .OrderBy(f => f, StringComparer.Ordinal))
            {
                trees.Add(SyntaxTree.Parse(File.ReadAllText(file)));
            }

            trees.Add(SyntaxTree.Parse(driverSource));

            var original = Console.Out;
            try
            {
                using var writer = new StringWriter();
                Console.SetOut(writer);

                var compilation = Compilation.Create("Main", new[] { typeof(object).Assembly.Location, typeof(System.Console).Assembly.Location }, trees.ToArray());
                var result = compilation.Evaluate(new Dictionary<VariableSymbol, object>());
                if (result.Diagnostics.HasErrors())
                {
                    return ("", result.Diagnostics.Select(d => d.Message).ToList());
                }

                return (writer.ToString().Replace("\r\n", "\n"), new List<string>());
            }
            finally
            {
                Console.SetOut(original);
            }
        }

        private static string BuildDriverSource()
        {
            var sb = new StringBuilder();
            sb.Append("using Cocoa.CodeGen\nusing System\n\nfunction Main(): i32\n{\n");
            for (var s = 0; s < Sequences.Length; s++)
            {
                sb.Append("    let a").Append(s).Append(" = new Cocoa.CodeGen.IlAssembler()\n");
                foreach (var (name, opType, operand, target) in Sequences[s])
                {
                    sb.Append("    a").Append(s).Append(".Add(\"").Append(name).Append("\", ").Append(opType).Append(", ").Append(operand).Append(", ").Append(target).Append(")\n");
                }

                sb.Append("    System.Console.WriteLine(a").Append(s).Append(".Assemble())\n");
            }

            sb.Append("    return 0\n}\n");
            return sb.ToString();
        }

        private static string BuildWideDriverSource()
        {
            var sb = new StringBuilder();
            sb.Append("using Cocoa.CodeGen\nusing System\n\nfunction Main(): i32\n{\n");
            for (var s = 0; s < WideSequences.Length; s++)
            {
                sb.Append("    let w").Append(s).Append(" = new Cocoa.CodeGen.IlAssembler()\n");
                foreach (var (name, opType, bits, target) in WideSequences[s])
                {
                    var low = unchecked((int)(bits & 0xFFFFFFFFL));
                    var high = unchecked((int)(bits >> 32));
                    sb.Append("    w").Append(s).Append(".EmitOperandWide(\"").Append(name).Append("\", ")
                        .Append(opType).Append(", ").Append(IntLiteral(low)).Append(", ").Append(IntLiteral(high)).Append(", ").Append(target).Append(")\n");
                }

                sb.Append("    System.Console.WriteLine(w").Append(s).Append(".Assemble() + \"|\" + string(w").Append(s).Append(".ComputeMaxStack()))\n");
            }

            sb.Append("    return 0\n}\n");
            return sb.ToString();
        }

        private static string IntLiteral(int value)
        {
            // `.co` 把 2147483648 视为 i64，故 int.MinValue 必须写成 i32 表达式，避免实参 i64→i32 报错。
            return value == int.MinValue ? "(-2147483647 - 1)" : value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        private static string RepoRoot()
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "src", "Cocoa.SDK", "System.Core", "String.co")))
            {
                dir = Path.GetDirectoryName(dir);
            }

            Assert.NotNull(dir);
            return dir!;
        }
    }
}