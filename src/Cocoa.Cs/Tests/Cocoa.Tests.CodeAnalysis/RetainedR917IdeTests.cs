using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Cocoa.IDE.Services;
using Cocoa.IDE.ViewModels;
using Xunit;

namespace Cocoa.Tests.CodeAnalysis
{
    /// <summary>
    /// R9.17 IDE 日常体验打磨：导航历史、搜索单项替换、快速打开最近加权、监视表达式编辑。
    /// </summary>
    public class RetainedR917IdeTests
    {
        [Fact]
        public void R917_NavigationHistory_BackForwardDuplicatesClearAndLimit()
        {
            var history = new NavigationHistory();
            var a = new NavigationLocation("a.co", 1, 1);
            var b = new NavigationLocation("b.co", 2, 2);
            var c = new NavigationLocation("c.co", 3, 3);
            var d = new NavigationLocation("d.co", 4, 4);

            Assert.False(history.CanGoBack);
            Assert.False(history.CanGoForward);
            Assert.Null(history.GoBack(a));
            Assert.Null(history.GoForward(a));

            history.Record(a);
            history.Record(a); // 连续重复位置不入栈
            Assert.Equal(1, history.BackCount);
            Assert.True(history.CanGoBack);

            var back = history.GoBack(b);
            Assert.Equal(a, back);
            Assert.False(history.CanGoBack);
            Assert.True(history.CanGoForward);

            var forward = history.GoForward(a);
            Assert.Equal(b, forward);
            Assert.True(history.CanGoBack);
            Assert.False(history.CanGoForward);
            Assert.Null(history.GoForward(b));

            // 新的跳转清空前进栈
            history.Record(c);
            Assert.False(history.CanGoForward);
            var back2 = history.GoBack(d);
            Assert.Equal(c, back2);
            Assert.True(history.CanGoForward);

            history.Clear();
            Assert.False(history.CanGoBack);
            Assert.False(history.CanGoForward);

            for (var i = 0; i < NavigationHistory.MaxEntries + 15; i++)
                history.Record(new NavigationLocation("f.co", i + 1, 1));
            Assert.Equal(NavigationHistory.MaxEntries, history.BackCount);
            // 栈底最旧项被淘汰：连续后退次数等于容量
            var current = new NavigationLocation("z.co", 1, 1);
            var count = 0;
            while (history.GoBack(current) != null)
            {
                count++;
                current = new NavigationLocation("z.co", 1, 1);
            }
            Assert.Equal(NavigationHistory.MaxEntries, count);
        }

        [Fact]
        public void R917_GlobalSearchService_OffsetsSingleReplaceAndStaleErrors()
        {
            const string text = "one two one\nthird one";
            var matches = GlobalSearchService.SearchInText("a.co", text, "one", new SearchOptions());
            Assert.Null(matches.Error);
            Assert.Equal(3, matches.Matches.Count);
            Assert.Equal(0, matches.Matches[0].Offset);
            Assert.Equal(8, matches.Matches[1].Offset);
            Assert.Equal(18, matches.Matches[2].Offset);
            Assert.Equal((1, 9), (matches.Matches[1].Line, matches.Matches[1].Column));
            Assert.Equal((2, 7), (matches.Matches[2].Line, matches.Matches[2].Column));

            var vmItem = new SearchResultItemViewModel(matches.Matches[1]);
            Assert.Equal(8, vmItem.Offset);
            Assert.Equal("one", vmItem.MatchedText);

            var literal = GlobalSearchService.ReplaceMatchInText(text, "one", "1", new SearchOptions(), 8);
            Assert.Null(literal.Error);
            Assert.Equal(1, literal.Count);
            Assert.Equal("one two 1\nthird one", literal.Text);

            var regexMatch = GlobalSearchService.SearchInText("b.co", "a1 b2", @"(\w)(\d)", new SearchOptions { UseRegex = true });
            Assert.Equal(2, regexMatch.Matches.Count);
            var regex = GlobalSearchService.ReplaceMatchInText(
                "a1 b2", @"(\w)(\d)", "$2$1", new SearchOptions { UseRegex = true }, regexMatch.Matches[1].Offset);
            Assert.Null(regex.Error);
            Assert.Equal(1, regex.Count);
            Assert.Equal("a1 2b", regex.Text);

            var stale = GlobalSearchService.ReplaceMatchInText("one two one", "one", "x", new SearchOptions(), 1);
            Assert.NotNull(stale.Error);
            Assert.Equal(0, stale.Count);
            Assert.Equal("one two one", stale.Text);

            var invalidOffset = GlobalSearchService.ReplaceMatchInText("one two one", "one", "x", new SearchOptions(), 999);
            Assert.NotNull(invalidOffset.Error);
            Assert.Equal(0, invalidOffset.Count);
            Assert.Equal("one two one", invalidOffset.Text);
        }

        [Fact]
        public void R917_QuickOpenService_RecentPathsBoostAndEmptyQueryList()
        {
            var baseDir = Path.Combine(Path.GetTempPath(), "proj");
            var files = new[]
            {
                Path.Combine(baseDir, "Form1.co"),
                Path.Combine(baseDir, "Form2.co"),
                Path.Combine(baseDir, "Program.co"),
            };
            var recent = new List<string> { files[1] };

            var empty = QuickOpenService.Filter(files, "", baseDir, 100, recent);
            Assert.Equal(3, empty.Count);
            Assert.Equal(files[1], empty[0].FilePath);

            var formQuery = QuickOpenService.Filter(files, "form", baseDir, 100, recent);
            Assert.Equal(new[] { files[1], files[0] }, formQuery.Select(m => m.FilePath).ToArray());

            var withoutRecent = QuickOpenService.Filter(files, "form", baseDir);
            Assert.Equal(files[0], withoutRecent[0].FilePath);
        }

        [Fact]
        public void R917_WatchItemViewModel_EditExpressionAndFormatting()
        {
            var watch = new WatchItemViewModel("a");
            Assert.Equal("a", watch.Expression);
            Assert.Equal("（未求值）", watch.DisplayValue);

            watch.SetResult(5);
            Assert.Equal("5", watch.DisplayValue);
            Assert.False(watch.HasError);

            watch.SetError("未找到变量：a");
            Assert.True(watch.HasError);
            Assert.Contains("未找到变量", watch.DisplayValue);

            watch.UpdateExpression("a + 1");
            Assert.Equal("a + 1", watch.Expression);
            Assert.False(watch.HasError);
            Assert.Equal("（未求值）", watch.DisplayValue);
        }
    }
}
