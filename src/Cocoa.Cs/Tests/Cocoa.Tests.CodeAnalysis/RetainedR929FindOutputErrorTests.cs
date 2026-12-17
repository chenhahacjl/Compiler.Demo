using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Cocoa.IDE.Models;
using Cocoa.IDE.Services;
using Cocoa.IDE.ViewModels;
using Xunit;

namespace Cocoa.Tests.CodeAnalysis
{
    /// <summary>
    /// R9.29 查找/输出/错误列表增强：
    /// 1) 查找历史去重/裁剪/容量/清除与 JSON 持久化；
    /// 2) 查找结果按文件分组、分组折叠、文本筛选、非分组排序与状态；
    /// 3) 输出错误/警告分类、类型过滤、文本筛选、可见行复制、计数与 5000 行裁剪；
    /// 4) 错误列表排序模式、文本/严重性筛选、文件分组折叠、汇总文本与去重/清空。
    /// </summary>
    public class RetainedR929FindOutputErrorTests
    {
        [Fact]
        public void R929_SearchHistory_DedupeTrimLimitClearAndJson()
        {
            var history = new SearchHistory();
            history.AddSearch("  alpha  ");
            history.AddSearch("");
            history.AddSearch("   ");
            history.AddSearch("Beta");
            history.AddSearch("ALPHA"); // 忽略大小写去重并移到最前，保留最新写法
            Assert.Equal(new[] { "ALPHA", "Beta" }, history.Searches);

            for (var i = 0; i < 25; i++)
                history.AddSearch($"term{i}");
            Assert.Equal(SearchHistory.MaxEntries, history.Searches.Count);
            Assert.Equal("term24", history.Searches[0]);
            Assert.Equal("term5", history.Searches[^1]);
            Assert.DoesNotContain("ALPHA", history.Searches);

            history.AddReplacement("  ");
            history.AddReplacement("X");
            history.AddReplacement("x");
            Assert.Equal(new[] { "x" }, history.Replacements);
            Assert.Equal(SearchHistory.MaxEntries, history.Searches.Count); // 两类历史互不影响

            var settings = new IdeSettings { SearchHistory = history };
            var json = JsonSerializer.Serialize(settings);
            var restored = JsonSerializer.Deserialize<IdeSettings>(json);
            Assert.NotNull(restored);
            Assert.Equal(history.Searches, restored!.SearchHistory.Searches);
            Assert.Equal(history.Replacements, restored.SearchHistory.Replacements);

            restored.SearchHistory.AddSearch("gamma");
            Assert.Equal("gamma", restored.SearchHistory.Searches[0]);

            history.Clear();
            Assert.Empty(history.Searches);
            Assert.Empty(history.Replacements);
        }

        [Fact]
        public void R929_GlobalSearchRows_GroupFilterCollapseAndSort()
        {
            var search = new GlobalSearchViewModel();
            var a2 = Match(@"C:\proj\a.co", 2, 3, "line two ALPHA text", "ALPHA", 12);
            var a5 = Match(@"C:\proj\a.co", 5, 1, "line five", "ALPHA", 40);
            var b1 = Match(@"C:\proj\b.co", 1, 7, "beta line", "beta", 2);
            var c1 = Match(@"C:\proj\c.co", 1, 1, "gamma line", "gamma", 0);

            // 故意乱序输入
            search.SetResults(new[] { b1, a5, c1, a2 }, "共 4 个匹配，3 个文件");
            Assert.Equal("共 4 个匹配，3 个文件", search.StatusText);
            Assert.Equal(new[]
            {
                "H:C:\\proj\\a.co:2", "M:a.co(2,3)", "M:a.co(5,1)",
                "H:C:\\proj\\b.co:1", "M:b.co(1,7)",
                "H:C:\\proj\\c.co:1", "M:c.co(1,1)",
            }, Describe(search.Rows));

            var header = search.Rows[0];
            Assert.True(header.IsGroupHeader);
            Assert.False(header.IsMatch);
            Assert.Equal("▾ C:\\proj\\a.co (2)", header.GroupHeaderDisplay);
            Assert.False(header.IsCollapsed);
            Assert.Null(header.Match);

            // 结果筛选：按文件路径、行文本、命中文本
            search.ResultFilter = "a.co";
            Assert.Equal(new[] { "H:C:\\proj\\a.co:2", "M:a.co(2,3)", "M:a.co(5,1)" }, Describe(search.Rows));
            search.ResultFilter = "line TWO";
            Assert.Equal(new[] { "H:C:\\proj\\a.co:1", "M:a.co(2,3)" }, Describe(search.Rows));
            search.ResultFilter = "beta";
            Assert.Equal(new[] { "H:C:\\proj\\b.co:1", "M:b.co(1,7)" }, Describe(search.Rows));
            search.ResultFilter = "nomatch-xyz";
            Assert.Empty(search.Rows);

            // 不分组：只输出匹配行，按文件/行列排序
            search.ResultFilter = "";
            search.GroupByFile = false;
            Assert.Equal(new[] { "M:a.co(2,3)", "M:a.co(5,1)", "M:b.co(1,7)", "M:c.co(1,1)" }, Describe(search.Rows));

            // 折叠分组：隐藏该组匹配行，文件头保留 ✓ 计数不变；再次切换展开
            search.GroupByFile = true;
            search.ToggleGroup(@"C:\proj\a.co");
            Assert.True(search.IsGroupCollapsed(@"C:\proj\a.co"));
            Assert.Equal(new[]
            {
                "H:C:\\proj\\a.co:2", "H:C:\\proj\\b.co:1", "M:b.co(1,7)", "H:C:\\proj\\c.co:1", "M:c.co(1,1)",
            }, Describe(search.Rows));
            Assert.Equal("▸ C:\\proj\\a.co (2)", search.Rows[0].GroupHeaderDisplay);

            // 筛选与折叠叠加：计数按筛选后结果计算，组保持折叠
            search.ResultFilter = "a.co";
            Assert.Equal(new[] { "H:C:\\proj\\a.co:2" }, Describe(search.Rows));
            search.ResultFilter = "line five";
            Assert.Equal(new[] { "H:C:\\proj\\a.co:1" }, Describe(search.Rows));
            Assert.Equal("▸ C:\\proj\\a.co (1)", search.Rows[0].GroupHeaderDisplay);

            search.ResultFilter = "";
            search.ToggleGroup(@"C:\proj\a.co");
            Assert.False(search.IsGroupCollapsed(@"C:\proj\a.co"));
            Assert.Equal(7, search.Rows.Count);

            // 历史记录辅助方法
            search.SearchText = "  term  ";
            search.RecordSearch();
            search.ReplaceText = " repl ";
            search.RecordReplacement();
            Assert.Equal("term", search.History.Searches[0]);
            Assert.Equal("repl", search.History.Replacements[0]);

            // 清除结果同时清理折叠状态
            search.ToggleGroup(@"C:\proj\b.co");
            search.ClearResults();
            Assert.Empty(search.Rows);
            Assert.Empty(search.Results);
            Assert.Equal("", search.StatusText);
            search.SetResults(new[] { b1 }, "1 项");
            Assert.Equal(new[] { "H:C:\\proj\\b.co:1", "M:b.co(1,7)" }, Describe(search.Rows));
        }

        [Fact]
        public void R929_Output_FilterClassifyCopyCountsAndTrim()
        {
            Assert.Equal(OutputLineSeverity.Error, OutputViewModel.ClassifyLine("error: bad"));
            Assert.Equal(OutputLineSeverity.Error, OutputViewModel.ClassifyLine("  ERROR: upper"));
            Assert.Equal(OutputLineSeverity.Error, OutputViewModel.ClassifyLine(@"C:\a.co(1,2,1,2): error: compiler"));
            Assert.Equal(OutputLineSeverity.Warning, OutputViewModel.ClassifyLine("warning: careful"));
            Assert.Equal(OutputLineSeverity.Warning, OutputViewModel.ClassifyLine(@"C:\a.co(2,2,2,3): warning: compiler"));
            Assert.Equal(OutputLineSeverity.Normal, OutputViewModel.ClassifyLine("build started"));
            Assert.Equal(OutputLineSeverity.Normal, OutputViewModel.ClassifyLine(""));
            Assert.Equal(OutputLineSeverity.Normal, OutputViewModel.ClassifyLine(null));

            var output = new OutputViewModel();
            var copied = new List<string>();
            output.CopyRequested += text => copied.Add(text);
            output.AppendLine("build started");
            output.AppendLine("error: bad");
            output.AppendLine("warning: careful");
            output.AppendLine(@"C:\a.co(1,2,1,2): error: compiler error");
            output.AppendLine(@"C:\a.co(2,2,2,3): warning: compiler warning");

            Assert.Equal(5, output.Lines.Count);
            Assert.Equal(5, output.FilteredLines.Count);
            Assert.Equal(5, output.VisibleCount);
            Assert.Equal(2, output.ErrorCount);
            Assert.Equal(2, output.WarningCount);
            Assert.Equal("共 5 行，显示 5 行（错误 2，警告 2）", output.CountsText);
            Assert.Equal(output.Lines, output.FilteredLines);

            // 类型过滤
            output.ShowErrors = false;
            Assert.Equal(new[] { "build started", "warning: careful", @"C:\a.co(2,2,2,3): warning: compiler warning" },
                output.FilteredLines);
            Assert.Equal(3, output.VisibleCount);
            output.ShowWarnings = false;
            Assert.Equal(new[] { "build started" }, output.FilteredLines);
            output.ShowNormal = false;
            Assert.Empty(output.FilteredLines);
            Assert.Equal(0, output.VisibleCount);
            Assert.Equal(2, output.ErrorCount); // 统计始终针对全部行
            Assert.Equal(2, output.WarningCount);

            // 文本筛选（忽略大小写）与类型过滤叠加
            output.ShowErrors = true;
            output.ShowWarnings = true;
            output.ShowNormal = true;
            output.FilterText = "  COMPILER ";
            Assert.Equal(new[] { @"C:\a.co(1,2,1,2): error: compiler error", @"C:\a.co(2,2,2,3): warning: compiler warning" },
                output.FilteredLines);
            output.ShowWarnings = false;
            Assert.Equal(new[] { @"C:\a.co(1,2,1,2): error: compiler error" }, output.FilteredLines);

            // 复制仅复制当前可见行
            output.CopyCommand.Execute(null);
            Assert.Single(copied);
            Assert.Equal(@"C:\a.co(1,2,1,2): error: compiler error", copied[0]);

            // 清除筛选后复制全部；GetAllText 始终返回全部行
            output.FilterText = "";
            output.ShowWarnings = true;
            output.CopyCommand.Execute(null);
            Assert.Equal(2, copied.Count);
            Assert.Equal(output.GetAllText(), copied[1]);
            Assert.Equal(5, output.Lines.Count);

            // 清空重置计数与过滤镜像
            output.FilterText = "error";
            output.Clear();
            Assert.Empty(output.Lines);
            Assert.Empty(output.FilteredLines);
            Assert.Equal(0, output.ErrorCount);
            Assert.Equal(0, output.WarningCount);
            Assert.Equal(0, output.VisibleCount);
            Assert.Equal("共 0 行，显示 0 行（错误 0，警告 0）", output.CountsText);
            Assert.Equal("", output.GetVisibleText());

            // 最大 5000 行裁剪：最早行（含错误统计）被移除，可见行同步裁剪
            var trimmed = new OutputViewModel();
            trimmed.AppendLine("error: oldest");
            for (var i = 0; i < 5000; i++)
                trimmed.AppendLine("line " + i);
            Assert.Equal(5000, trimmed.Lines.Count);
            Assert.Equal(5000, trimmed.FilteredLines.Count);
            Assert.Equal("line 0", trimmed.Lines[0]);
            Assert.Equal("line 0", trimmed.FilteredLines[0]);
            Assert.Equal("line 4999", trimmed.Lines[^1]);
            Assert.Equal(0, trimmed.ErrorCount);
            trimmed.FilterText = "line 4999";
            Assert.Equal(new[] { "line 4999" }, trimmed.FilteredLines);
        }

        [Fact]
        public void R929_ErrorList_SortFilterGroupCollapseAndSummary()
        {
            var list = new ErrorListViewModel();
            list.Add(@"C:\proj\b.co", 5, 2, "zeta", DiagnosticSeverity.Warning);
            list.Add(@"C:\proj\a.co", 10, 4, "beta", DiagnosticSeverity.Warning);
            list.Add(@"C:\proj\a.co", 2, 1, "alpha", DiagnosticSeverity.Error);
            list.Add(@"C:\proj\b.co", 1, 1, "alpha warn", DiagnosticSeverity.Warning);
            list.Add(@"C:\proj\a.co", 2, 1, "alpha", DiagnosticSeverity.Error); // 去重

            Assert.Equal(4, list.Items.Count);
            Assert.Equal(1, list.ErrorCount);
            Assert.Equal(3, list.WarningCount);
            Assert.Equal(new[] { "严重性 → 文件", "文件 → 位置", "消息" }, list.SortModes);

            // 默认排序：错误优先，再按文件/行列
            Assert.Equal(ErrorSortMode.SeverityFile, list.SortMode);
            Assert.Equal(new[]
            {
                @"C:\proj\a.co(2,1):alpha",
                @"C:\proj\a.co(10,4):beta",
                @"C:\proj\b.co(1,1):alpha warn",
                @"C:\proj\b.co(5,2):zeta",
            }, list.FilteredItems.Select(DescribeError));

            // 默认按文件分组：文件头 + 组内项
            Assert.True(list.GroupByFile);
            Assert.Equal(new[]
            {
                "H:C:\\proj\\a.co:2", "M:a.co(2,1):alpha", "M:a.co(10,4):beta",
                "H:C:\\proj\\b.co:2", "M:b.co(1,1):alpha warn", "M:b.co(5,2):zeta",
            }, DescribeErrorRows(list.FilteredRows));
            Assert.Equal("▾ C:\\proj\\a.co (2)", list.FilteredRows.First().GroupHeaderDisplay);
            Assert.Equal("显示 4 条（错误 1，警告 3）", list.SummaryText);

            // 文件 → 位置排序
            list.SortModeLabel = "文件 → 位置";
            Assert.Equal(ErrorSortMode.FileLine, list.SortMode);
            Assert.Equal(new[]
            {
                @"C:\proj\a.co(2,1):alpha",
                @"C:\proj\a.co(10,4):beta",
                @"C:\proj\b.co(1,1):alpha warn",
                @"C:\proj\b.co(5,2):zeta",
            }, list.FilteredItems.Select(DescribeError));

            // 消息排序
            list.SortModeLabel = "消息";
            Assert.Equal(ErrorSortMode.Message, list.SortMode);
            Assert.Equal(new[] { "alpha", "alpha warn", "beta", "zeta" },
                list.FilteredItems.Select(e => e.Message).ToArray());

            // 文本筛选（消息/文件/位置）+ 严重性过滤 + 汇总联动
            list.SortModeLabel = "严重性 → 文件";
            list.FilterText = "ALPHA";
            Assert.Equal(new[] { "alpha", "alpha warn" }, list.FilteredItems.Select(e => e.Message).ToArray());
            Assert.Equal(new[]
            {
                "H:C:\\proj\\a.co:1", "M:a.co(2,1):alpha",
                "H:C:\\proj\\b.co:1", "M:b.co(1,1):alpha warn",
            }, DescribeErrorRows(list.FilteredRows));
            Assert.Equal("显示 2 条（错误 1，警告 1）", list.SummaryText);

            list.ShowWarnings = false;
            Assert.Single(list.FilteredItems);
            Assert.Equal(new[] { "H:C:\\proj\\a.co:1", "M:a.co(2,1):alpha" }, DescribeErrorRows(list.FilteredRows));
            Assert.Equal("显示 1 条（错误 1，警告 0）", list.SummaryText);
            list.ShowErrors = false;
            Assert.Empty(list.FilteredItems);
            Assert.Empty(list.FilteredRows);
            Assert.Equal("显示 0 条（错误 0，警告 0）", list.SummaryText);

            list.ShowErrors = true;
            list.ShowWarnings = true;
            list.FilterText = "";
            Assert.Equal(4, list.FilteredItems.Count());

            // 不分组视图
            list.GroupByFile = false;
            Assert.Equal(4, list.FilteredRows.Count());
            Assert.All(list.FilteredRows, row => Assert.True(row.IsMatch));
            list.GroupByFile = true;

            // 折叠分组：隐藏该组匹配行，保留文件头与计数；再次切换展开
            list.ToggleGroup(@"C:\proj\a.co");
            Assert.True(list.IsGroupCollapsed(@"C:\proj\a.co"));
            Assert.Equal(new[]
            {
                "H:C:\\proj\\a.co:2",
                "H:C:\\proj\\b.co:2", "M:b.co(1,1):alpha warn", "M:b.co(5,2):zeta",
            }, DescribeErrorRows(list.FilteredRows));
            Assert.Equal("▸ C:\\proj\\a.co (2)", list.FilteredRows.First().GroupHeaderDisplay);
            list.FilterText = "beta";
            Assert.Equal(new[] { "H:C:\\proj\\a.co:1" }, DescribeErrorRows(list.FilteredRows));
            Assert.Equal("▸ C:\\proj\\a.co (1)", list.FilteredRows.First().GroupHeaderDisplay);
            list.FilterText = "";
            list.ToggleGroup(@"C:\proj\a.co");
            Assert.False(list.IsGroupCollapsed(@"C:\proj\a.co"));
            Assert.Equal(6, list.FilteredRows.Count());

            // 按位置片段筛选
            list.FilterText = @"b.co(5,2)";
            Assert.Single(list.FilteredItems);
            Assert.Equal("zeta", list.FilteredItems.Single().Message);

            list.Clear();
            Assert.Empty(list.Items);
            Assert.Equal(0, list.ErrorCount);
            Assert.Equal(0, list.WarningCount);
            Assert.Empty(list.FilteredRows);
            Assert.Equal("显示 0 条（错误 0，警告 0）", list.SummaryText);
        }

        private static SearchMatch Match(string file, int line, int col, string lineText, string matched, int offset)
            => new(file, line, col, matched.Length, lineText, matched, offset);

        private static string[] Describe(IEnumerable<SearchResultRowViewModel> rows)
            => rows.Select(r => r.IsGroupHeader
                ? $"H:{r.FilePath}:{r.Count}"
                : $"M:{r.Location}").ToArray();

        private static string DescribeError(ErrorItemViewModel item)
            => $"{item.FilePath}({item.Line},{item.Column}):{item.Message}";

        private static string[] DescribeErrorRows(IEnumerable<ErrorListRowViewModel> rows)
            => rows.Select(r => r.IsGroupHeader
                ? $"H:{r.FilePath}:{r.Count}"
                : $"M:{r.Location}:{r.Message}").ToArray();
    }
}
