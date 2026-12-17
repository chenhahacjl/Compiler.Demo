using System.Text;

namespace Cocoa.CodeAnalysis
{
    /// <summary>
    /// Cocoa 品牌标识的唯一 C# 事实源：ASCII Logo、版本号、元数据流名与生成源码注释头。
    /// Logo 为固定 ASCII 字节（不含时间戳），保证 managed PE / native .cocoa / .coa 产物与
    /// 自举 fixpoint、C#/Co 差分测试的字节确定性。Co 侧对应常量见
    /// <c>src\Cocoa.Co\Cocoa.Compiler\CodeGen\CocoaBranding.co</c> 与
    /// <c>src\Cocoa.Co\Cocoa.CoaFormat\CoaBranding.co</c>（测试锁定两者逐字节一致）。
    /// </summary>
    public static class CocoaBranding
    {
        public const string Version = "1.0.0";

        /// <summary>托管 PE 元数据根中的自定义流名 + native .cocoa 元数据根中的自定义流名。</summary>
        public const string MetadataStreamName = "#CocoaLogo";

        /// <summary>固定 6 行 ASCII Logo（每行 68 字符，末尾带 <c>\n</c>，总长 414 字节）。</summary>
        public const string Logo =
            " _______  __   __  ___  ___      _______           _______  _______ \n" +
            "|    ___||  |_|  ||   ||   |    |    ___|         |    __ ||    ___|\n" +
            "|   |    |       ||   ||   |    |   |___          |   |__|||   |___ \n" +
            "|   |    | || || ||   ||   |    |    ___|         |___    || __    |\n" +
            "|   |___ | ||_|| ||   ||   |___ |   |___  _______  ___|   |||__|   |\n" +
            "|_______||_|   |_||___||_______||_______||_______||_______||_______|\n";

        /// <summary>Logo 的 UTF-8 字节（纯 ASCII，逐字节确定）。</summary>
        public static byte[] GetLogoBytes() => Encoding.UTF8.GetBytes(Logo);

        /// <summary>每行加 <c>// </c> 前缀的 Logo 注释块（以 <c>\n</c> 结尾）。</summary>
        public static string CommentBlock
        {
            get
            {
                var sb = new StringBuilder();
                foreach (var line in Logo.Split('\n'))
                {
                    if (line.Length == 0)
                    {
                        continue;
                    }

                    sb.Append("// ").Append(line).Append('\n');
                }

                return sb.ToString();
            }
        }

        /// <summary>生成源码文件（模板 / 设计器产物）头部：Logo 注释块 + 一个空行。</summary>
        public static string SourceHeader => CommentBlock + "\n";
    }
}
