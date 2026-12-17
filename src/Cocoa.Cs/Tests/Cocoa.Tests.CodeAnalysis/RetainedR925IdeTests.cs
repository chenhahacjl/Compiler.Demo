using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Cocoa.IDE.Docking;
using Cocoa.IDE.Models;
using Xunit;

namespace Cocoa.Tests.CodeAnalysis
{
    /// <summary>
    /// R9.25 自研停靠外壳模型：
    /// 1) 默认工具窗口位置/顺序/活动页签与四侧默认尺寸；
    /// 2) 合并 settings.json 保存状态（标题以注册定义为准、丢弃未知 id、校验枚举与尺寸钳制）；
    /// 3) 显隐/切换/激活始终满足「每个有可见项的侧恰好一个活动页签、隐藏项不激活」；
    /// 4) 跨侧停靠/指定索引/尾插、离开侧活动页签回退与尺寸重置；
    /// 5) 四侧尺寸钳制、无效数值拒绝与重置；
    /// 6) DockLayoutState / IdeSettings 的 JSON 往返。
    /// </summary>
    public class RetainedR925IdeTests
    {
        private static readonly DockItemDefinition[] Definitions =
        {
            new("explorer", "解决方案资源管理器", DockSide.Left, 0, true, true),
            new("toolbox", "工具箱", DockSide.Left, 1),
            new("properties", "属性", DockSide.Right, 0, true, true),
            new("output", "输出", DockSide.Bottom, 0, true, true),
            new("errors", "错误列表", DockSide.Bottom, 1),
            new("locals", "局部变量", DockSide.Bottom, 2),
        };

        [Fact]
        public void R925_DockLayout_DefaultsAndOrdering()
        {
            var layout = new DockLayout(Definitions);

            Assert.Equal(6, layout.Items.Count);
            Assert.Null(layout.TryGet("missing"));
            Assert.Equal("工具箱", layout.TryGet("toolbox")?.Title);
            Assert.Equal(280, layout.LeftWidth);
            Assert.Equal(300, layout.RightWidth);
            Assert.Equal(160, layout.TopHeight);
            Assert.Equal(180, layout.BottomHeight);

            var left = layout.ItemsOn(DockSide.Left);
            Assert.Equal(new[] { "explorer", "toolbox" }, left.Select(i => i.Id));
            Assert.True(left[0].IsActive);
            Assert.False(left[1].IsActive);
            Assert.Equal("explorer", layout.ActiveItem(DockSide.Left)?.Id);

            var right = layout.ItemsOn(DockSide.Right);
            Assert.Equal(new[] { "properties" }, right.Select(i => i.Id));
            Assert.True(right[0].IsActive);

            var bottom = layout.ItemsOn(DockSide.Bottom);
            Assert.Equal(new[] { "output", "errors", "locals" }, bottom.Select(i => i.Id));
            Assert.Equal(new[] { true, false, false }, bottom.Select(i => i.IsActive));
            Assert.Equal("output", layout.ActiveItem(DockSide.Bottom)?.Id);

            Assert.Empty(layout.ItemsOn(DockSide.Top));
            Assert.Null(layout.ActiveItem(DockSide.Top));
            Assert.All(layout.Items, i => Assert.True(layout.IsVisible(i.Id)));
            AssertInvariant(layout);
        }

        [Fact]
        public void R925_DockLayout_MergeSavedStateAndValidate()
        {
            var saved = new DockLayoutState
            {
                LeftWidth = 999,
                RightWidth = 50,
                TopHeight = -5,
                BottomHeight = 250.5,
                Items = new List<DockItemState>
                {
                    new() { Id = "explorer", Side = DockSide.Left, Visible = true, Order = 0, IsActive = false },
                    new() { Id = "toolbox", Title = "旧工具箱", Side = DockSide.Right, Visible = true, Order = 0, IsActive = true },
                    new() { Id = "properties", Title = "旧属性", Side = DockSide.Left, Visible = true, Order = 1, IsActive = true },
                    new() { Id = "output", Side = DockSide.Bottom, Visible = false, Order = 2, IsActive = true },
                    new() { Id = "errors", Side = DockSide.Bottom, Visible = true, Order = 1, IsActive = true },
                    new() { Id = "locals", Side = (DockSide)42, Visible = true, Order = 1, IsActive = false },
                    new() { Id = "ghost", Side = DockSide.Left, Visible = true, Order = 0, IsActive = true },
                },
            };

            var layout = new DockLayout(Definitions, saved);

            Assert.Equal(6, layout.Items.Count);
            Assert.Null(layout.TryGet("ghost"));
            // 标题由注册定义决定，不采用设置文件中的旧标题。
            Assert.Equal("工具箱", layout.TryGet("toolbox")?.Title);
            Assert.Equal("属性", layout.TryGet("properties")?.Title);

            // 尺寸：过大钳制到上限，过小正值钳制到下限，非正/负数忽略（保留默认）。
            Assert.Equal(DockLayout.MaxHorizontal, layout.LeftWidth);
            Assert.Equal(DockLayout.MinHorizontal, layout.RightWidth);
            Assert.Equal(DockLayout.DefaultTopHeight, layout.TopHeight);
            Assert.Equal(250.5, layout.BottomHeight);

            // 保存的右侧/左侧移动与活动页签生效。
            Assert.Equal(new[] { "explorer", "properties" }, layout.ItemsOn(DockSide.Left).Select(i => i.Id));
            Assert.False(layout.TryGet("explorer")!.IsActive);
            Assert.Equal("properties", layout.ActiveItem(DockSide.Left)?.Id);
            Assert.Equal(new[] { "toolbox" }, layout.ItemsOn(DockSide.Right).Select(i => i.Id));
            Assert.Equal("toolbox", layout.ActiveItem(DockSide.Right)?.Id);

            // 底部：同 Order 按注册顺序稳定排序；隐藏项即使保存为活动也会被清除；非法枚举侧保持默认侧。
            Assert.Equal(new[] { "errors", "locals" }, layout.ItemsOn(DockSide.Bottom).Select(i => i.Id));
            Assert.Equal("errors", layout.ActiveItem(DockSide.Bottom)?.Id);
            var output = layout.TryGet("output")!;
            Assert.False(output.Visible);
            Assert.False(output.IsActive);
            Assert.Equal(2, output.Order);
            Assert.Equal(DockSide.Bottom, layout.TryGet("locals")!.Side);
            Assert.False(layout.TryGet("locals")!.IsActive);
            AssertInvariant(layout);
        }

        [Fact]
        public void R925_DockLayout_ShowHideActivateInvariants()
        {
            var layout = new DockLayout(Definitions);
            var events = 0;
            layout.Changed += () => events++;

            Assert.True(layout.Hide("output"));
            Assert.Equal(1, events);
            Assert.False(layout.IsVisible("output"));
            Assert.False(layout.TryGet("output")!.IsActive);
            Assert.Equal("errors", layout.ActiveItem(DockSide.Bottom)?.Id);
            AssertInvariant(layout);

            Assert.False(layout.Hide("output"));
            Assert.Equal(1, events);

            Assert.True(layout.Activate("locals"));
            Assert.Equal(2, events);
            Assert.Equal("locals", layout.ActiveItem(DockSide.Bottom)?.Id);
            Assert.False(layout.TryGet("errors")!.IsActive);
            AssertInvariant(layout);

            // 已激活项再次激活不触发变化。
            Assert.True(layout.Activate("locals"));
            Assert.Equal(2, events);

            Assert.True(layout.Hide("locals"));
            Assert.Equal(3, events);
            Assert.Equal("errors", layout.ActiveItem(DockSide.Bottom)?.Id);

            Assert.True(layout.Hide("errors"));
            Assert.Equal(4, events);
            Assert.Null(layout.ActiveItem(DockSide.Bottom));
            AssertInvariant(layout);

            // 某侧无可见项时以 activate=false 显示，仍会自动成为该侧唯一活动页签。
            Assert.True(layout.Show("output", activate: false));
            Assert.Equal(5, events);
            Assert.True(layout.TryGet("output")!.IsActive);
            Assert.False(layout.Show("output"));
            Assert.Equal(5, events);
            AssertInvariant(layout);

            Assert.True(layout.Toggle("errors"));
            Assert.Equal(6, events);
            Assert.Equal("errors", layout.ActiveItem(DockSide.Bottom)?.Id);
            Assert.False(layout.TryGet("output")!.IsActive);
            AssertInvariant(layout);

            Assert.True(layout.Toggle("errors"));
            Assert.Equal(7, events);
            Assert.False(layout.IsVisible("errors"));
            Assert.Equal("output", layout.ActiveItem(DockSide.Bottom)?.Id);
            AssertInvariant(layout);

            Assert.True(layout.SetVisible("locals", true));
            Assert.Equal(8, events);
            Assert.Equal("locals", layout.ActiveItem(DockSide.Bottom)?.Id);
            Assert.False(layout.TryGet("output")!.IsActive);
            Assert.False(layout.SetVisible("locals", true));
            Assert.Equal(8, events);

            Assert.True(layout.SetVisible("locals", false));
            Assert.Equal(9, events);
            Assert.Equal("output", layout.ActiveItem(DockSide.Bottom)?.Id);
            AssertInvariant(layout);

            // 在已有活动页签的侧以 activate=false 显示：保持原活动项。
            Assert.True(layout.Show("locals", activate: false));
            Assert.Equal(10, events);
            Assert.True(layout.TryGet("locals")!.Visible);
            Assert.False(layout.TryGet("locals")!.IsActive);
            Assert.Equal("output", layout.ActiveItem(DockSide.Bottom)?.Id);
            AssertInvariant(layout);

            Assert.True(layout.Show("errors"));
            Assert.Equal(11, events);
            Assert.Equal("errors", layout.ActiveItem(DockSide.Bottom)?.Id);
            Assert.False(layout.TryGet("locals")!.IsActive);

            // 隐藏的活动项回退到排序最靠前的可见项（output 的 Order=0 先于 locals）。
            Assert.True(layout.Hide("errors"));
            Assert.Equal(12, events);
            Assert.Equal("output", layout.ActiveItem(DockSide.Bottom)?.Id);
            Assert.False(layout.TryGet("locals")!.IsActive);
            AssertInvariant(layout);

            Assert.False(layout.Show("missing"));
            Assert.False(layout.Hide("missing"));
            Assert.False(layout.Toggle("missing"));
            Assert.False(layout.Activate("missing"));
            Assert.False(layout.SetVisible("missing", true));
            Assert.Equal(12, events);
        }

        [Fact]
        public void R925_DockLayout_DockMovesReordersAndKeepsInvariant()
        {
            var layout = new DockLayout(Definitions);
            var events = 0;
            layout.Changed += () => events++;

            // 跨侧尾插并激活；离开侧有可见项时回退到首个可见项。
            Assert.True(layout.Dock("output", DockSide.Right));
            Assert.Equal(1, events);
            var right = layout.ItemsOn(DockSide.Right);
            Assert.Equal(new[] { "properties", "output" }, right.Select(i => i.Id));
            Assert.False(right[0].IsActive);
            Assert.True(right[1].IsActive);
            Assert.Equal("output", layout.ActiveItem(DockSide.Right)?.Id);
            var bottom = layout.ItemsOn(DockSide.Bottom);
            Assert.Equal(new[] { "errors", "locals" }, bottom.Select(i => i.Id));
            Assert.Equal("errors", layout.ActiveItem(DockSide.Bottom)?.Id);
            Assert.True(layout.TryGet("output")!.Visible);
            AssertInvariant(layout);

            // 指定索引插入（目标侧不含自身）：插到最前后重新编号。
            Assert.True(layout.Dock("toolbox", DockSide.Right, 0));
            Assert.Equal(2, events);
            var right2 = layout.ItemsOn(DockSide.Right);
            Assert.Equal(new[] { "toolbox", "properties", "output" }, right2.Select(i => i.Id));
            Assert.Equal(new[] { true, false, false }, right2.Select(i => i.IsActive));
            Assert.Equal("toolbox", layout.ActiveItem(DockSide.Right)?.Id);
            Assert.Equal("explorer", layout.ActiveItem(DockSide.Left)?.Id);
            AssertInvariant(layout);

            // 索引越界钳制到末尾；底部离开 output 后回退 errors，再离开 errors 后回退 locals。
            Assert.True(layout.Dock("errors", DockSide.Left, 99));
            Assert.Equal(3, events);
            var left = layout.ItemsOn(DockSide.Left);
            Assert.Equal(new[] { "explorer", "errors" }, left.Select(i => i.Id));
            Assert.False(left[0].IsActive);
            Assert.True(left[1].IsActive);
            Assert.Equal("errors", layout.ActiveItem(DockSide.Left)?.Id);
            Assert.Equal(new[] { "locals" }, layout.ItemsOn(DockSide.Bottom).Select(i => i.Id));
            Assert.Equal("locals", layout.ActiveItem(DockSide.Bottom)?.Id);
            AssertInvariant(layout);

            // 同侧重新排序：插到首位。
            Assert.True(layout.Dock("errors", DockSide.Left, 0));
            Assert.Equal(4, events);
            var left2 = layout.ItemsOn(DockSide.Left);
            Assert.Equal(new[] { "errors", "explorer" }, left2.Select(i => i.Id));
            Assert.Equal(new[] { true, false }, left2.Select(i => i.IsActive));
            AssertInvariant(layout);

            // 负数索引视为末尾。
            Assert.True(layout.Dock("explorer", DockSide.Left, -5));
            Assert.Equal(5, events);
            var left3 = layout.ItemsOn(DockSide.Left);
            Assert.Equal(new[] { "errors", "explorer" }, left3.Select(i => i.Id));
            Assert.Equal(new[] { false, true }, left3.Select(i => i.IsActive));
            AssertInvariant(layout);

            // 隐藏项停靠到空侧会重新显示并激活；原所在侧/目标侧活动页签保持不变量。
            var layout2 = new DockLayout(Definitions);
            var events2 = 0;
            layout2.Changed += () => events2++;
            Assert.True(layout2.Hide("toolbox"));
            Assert.Equal(1, events2);
            Assert.False(layout2.TryGet("toolbox")!.Visible);

            Assert.True(layout2.Dock("toolbox", DockSide.Top));
            Assert.Equal(2, events2);
            var toolbox = layout2.TryGet("toolbox")!;
            Assert.Equal(DockSide.Top, toolbox.Side);
            Assert.True(toolbox.Visible);
            Assert.True(toolbox.IsActive);
            Assert.Equal("toolbox", layout2.ActiveItem(DockSide.Top)?.Id);
            Assert.Equal("explorer", layout2.ActiveItem(DockSide.Left)?.Id);

            Assert.True(layout2.Dock("output", DockSide.Right));
            Assert.Equal(3, events2);
            Assert.Equal("output", layout2.ActiveItem(DockSide.Right)?.Id);
            Assert.Equal("errors", layout2.ActiveItem(DockSide.Bottom)?.Id);

            // 隐藏新移动到右侧的活动项后，右侧回退到剩余可见项 properties。
            Assert.True(layout2.Hide("output"));
            Assert.Equal(4, events2);
            Assert.False(layout2.TryGet("output")!.Visible);
            Assert.False(layout2.TryGet("output")!.IsActive);
            Assert.Equal("properties", layout2.ActiveItem(DockSide.Right)?.Id);
            Assert.True(layout2.TryGet("properties")!.IsActive);
            AssertInvariant(layout2);

            Assert.False(layout2.Dock("missing", DockSide.Left));
            Assert.False(layout2.Dock("output", (DockSide)77));
            Assert.Equal(4, events2);
        }

        [Fact]
        public void R925_DockLayout_SizesResetAndEvents()
        {
            var layout = new DockLayout(Definitions);
            var events = 0;
            layout.Changed += () => events++;

            Assert.True(layout.SetSideSize(DockSide.Left, 333.3));
            Assert.Equal(1, events);
            Assert.Equal(333.3, layout.GetSideSize(DockSide.Left), 3);
            Assert.Equal(333.3, layout.LeftWidth, 3);

            Assert.False(layout.SetSideSize(DockSide.Left, 333.3));
            Assert.Equal(1, events);

            Assert.True(layout.SetSideSize(DockSide.Left, 10));
            Assert.Equal(DockLayout.MinHorizontal, layout.LeftWidth);
            Assert.True(layout.SetSideSize(DockSide.Left, 9999));
            Assert.Equal(DockLayout.MaxHorizontal, layout.LeftWidth);
            Assert.True(layout.SetSideSize(DockSide.Right, 10));
            Assert.Equal(DockLayout.MinHorizontal, layout.RightWidth);
            Assert.True(layout.SetSideSize(DockSide.Top, 10));
            Assert.Equal(DockLayout.MinVertical, layout.TopHeight);
            Assert.True(layout.SetSideSize(DockSide.Top, 9999));
            Assert.Equal(DockLayout.MaxVertical, layout.TopHeight);
            Assert.True(layout.SetSideSize(DockSide.Bottom, 9999));
            Assert.Equal(DockLayout.MaxVertical, layout.BottomHeight);
            Assert.True(layout.SetSideSize(DockSide.Bottom, -3));
            Assert.Equal(DockLayout.MinVertical, layout.BottomHeight);
            Assert.Equal(8, events);

            // 非有限值直接拒绝且不改动/不触发事件。
            var bottomBefore = layout.BottomHeight;
            Assert.False(layout.SetSideSize(DockSide.Bottom, double.NaN));
            Assert.False(layout.SetSideSize(DockSide.Bottom, double.PositiveInfinity));
            Assert.False(layout.SetSideSize(DockSide.Bottom, double.NegativeInfinity));
            Assert.Equal(bottomBefore, layout.BottomHeight);
            Assert.Equal(8, events);

            // 修改位置/显隐/激活后重置：全部恢复默认位置、顺序、显隐、活动页签与尺寸。
            Assert.True(layout.Dock("toolbox", DockSide.Right));
            Assert.True(layout.Hide("output"));
            Assert.True(layout.Activate("locals"));
            Assert.Equal(11, events);

            layout.Reset();
            Assert.Equal(12, events);
            Assert.Equal(DockLayout.DefaultLeftWidth, layout.LeftWidth);
            Assert.Equal(DockLayout.DefaultRightWidth, layout.RightWidth);
            Assert.Equal(DockLayout.DefaultTopHeight, layout.TopHeight);
            Assert.Equal(DockLayout.DefaultBottomHeight, layout.BottomHeight);

            Assert.Equal(new[] { "explorer", "toolbox" }, layout.ItemsOn(DockSide.Left).Select(i => i.Id));
            Assert.False(layout.TryGet("toolbox")!.IsActive);
            Assert.Equal("explorer", layout.ActiveItem(DockSide.Left)?.Id);
            Assert.Equal(new[] { "properties" }, layout.ItemsOn(DockSide.Right).Select(i => i.Id));
            Assert.Equal("properties", layout.ActiveItem(DockSide.Right)?.Id);
            Assert.Equal(new[] { "output", "errors", "locals" }, layout.ItemsOn(DockSide.Bottom).Select(i => i.Id));
            Assert.Equal("output", layout.ActiveItem(DockSide.Bottom)?.Id);
            Assert.True(layout.TryGet("output")!.Visible);
            AssertInvariant(layout);
        }

        [Fact]
        public void R925_DockLayout_StateJsonRoundtripAndSettings()
        {
            var layout = new DockLayout(Definitions);
            layout.Dock("toolbox", DockSide.Right);
            layout.Hide("errors");
            layout.SetSideSize(DockSide.Left, 321);
            layout.SetSideSize(DockSide.Top, 222);

            // 快照与模型隔离。
            var snapshot = layout.ToState();
            snapshot.Items.First(i => i.Id == "toolbox").Visible = false;
            snapshot.LeftWidth = 1;
            Assert.True(layout.TryGet("toolbox")!.Visible);
            Assert.Equal(321, layout.LeftWidth);

            var state = layout.ToState();
            var options = new JsonSerializerOptions { WriteIndented = true };
            var json = JsonSerializer.Serialize(state, options);
            Assert.Contains("\"Side\": \"Right\"", json);
            Assert.Contains("\"LeftWidth\": 321", json);

            var restored = JsonSerializer.Deserialize<DockLayoutState>(json, options)!;
            AssertSameState(layout, new DockLayout(Definitions, restored));

            // IdeSettings 整体 JSON 往返后合并回模型保持一致。
            var settings = new IdeSettings
            {
                ThemeVariant = "Light",
                EditorFontSize = 15,
                DockLayout = state,
            };
            var settingsJson = JsonSerializer.Serialize(settings, options);
            var loaded = JsonSerializer.Deserialize<IdeSettings>(settingsJson, options)!;
            Assert.Equal("Light", loaded.ThemeVariant);
            Assert.Equal(15, loaded.EditorFontSize);
            Assert.NotNull(loaded.DockLayout);
            AssertSameState(layout, new DockLayout(Definitions, loaded.DockLayout));

            // 默认设置与空/缺失状态安全回退到注册默认布局。
            Assert.NotNull(new IdeSettings().DockLayout);
            AssertSameState(new DockLayout(Definitions), new DockLayout(Definitions, new DockLayoutState()));
            var nullSettings = JsonSerializer.Deserialize<IdeSettings>("{\"DockLayout\":null}", options)!;
            Assert.Null(nullSettings.DockLayout);
            AssertSameState(new DockLayout(Definitions), new DockLayout(Definitions, nullSettings.DockLayout));

            // 非法侧名容错为未定义枚举并保留默认侧，大小写不敏感合法侧名正常解析。
            var tolerant = JsonSerializer.Deserialize<DockLayoutState>(
                "{\"Items\":[{\"Id\":\"locals\",\"Side\":\"Bogus\",\"Visible\":false,\"Order\":1}," +
                "{\"Id\":\"toolbox\",\"Side\":\"right\",\"Visible\":true,\"Order\":0,\"IsActive\":true}]}",
                options)!;
            Assert.False(Enum.IsDefined(tolerant.Items[0].Side));
            Assert.Equal(DockSide.Right, tolerant.Items[1].Side);
            var merged = new DockLayout(Definitions, tolerant);
            Assert.Equal(DockSide.Bottom, merged.TryGet("locals")!.Side);
            Assert.False(merged.TryGet("locals")!.Visible);
            Assert.Equal(DockSide.Right, merged.TryGet("toolbox")!.Side);
            Assert.Equal("toolbox", merged.ActiveItem(DockSide.Right)?.Id);
            AssertInvariant(merged);
        }

        private static void AssertSameState(DockLayout expected, DockLayout actual)
        {
            Assert.Equal(expected.LeftWidth, actual.LeftWidth, 6);
            Assert.Equal(expected.RightWidth, actual.RightWidth, 6);
            Assert.Equal(expected.TopHeight, actual.TopHeight, 6);
            Assert.Equal(expected.BottomHeight, actual.BottomHeight, 6);
            Assert.Equal(expected.Items.Select(i => i.Id), actual.Items.Select(i => i.Id));
            foreach (var item in expected.Items)
            {
                var other = actual.TryGet(item.Id);
                Assert.NotNull(other);
                Assert.Equal(item.Title, other!.Title);
                Assert.Equal(item.Side, other.Side);
                Assert.Equal(item.Visible, other.Visible);
                Assert.Equal(item.Order, other.Order);
                Assert.Equal(item.IsActive, other.IsActive);
            }
            AssertInvariant(actual);
        }

        private static void AssertInvariant(DockLayout layout)
        {
            foreach (var side in Enum.GetValues<DockSide>())
            {
                var visible = layout.ItemsOn(side);
                Assert.Equal(visible.Count == 0 ? 0 : 1, visible.Count(i => i.IsActive));
                Assert.All(visible, i => Assert.True(i.Visible));
                Assert.DoesNotContain(layout.Items, i => i.Side == side && !i.Visible && i.IsActive);

                var active = layout.ActiveItem(side);
                if (visible.Count == 0)
                    Assert.Null(active);
                else
                    Assert.Same(visible.Single(i => i.IsActive), active);
            }
        }
    }
}
