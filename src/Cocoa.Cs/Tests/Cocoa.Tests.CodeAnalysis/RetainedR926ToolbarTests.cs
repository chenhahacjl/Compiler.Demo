using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Cocoa.IDE.Models;
using Cocoa.IDE.Toolbar;
using Xunit;

namespace Cocoa.Tests.CodeAnalysis
{
    /// <summary>
    /// R9.26 可扩展工具栏模型：
    /// 1) 内置项默认显隐/顺序/分组与扩展隐藏项；
    /// 2) 显隐/切换/上移下移/重排/重置与事件语义；
    /// 3) 外部工具命令增删改、校验、克隆隔离与工具栏项联动；
    /// 4) 保存状态合并、非法外部工具/未知 id 容错、IdeSettings JSON 往返与 ApplyState；
    /// 5) 运行期 RegisterItem/UnregisterItem 扩展注册及未注册扩展状态暂存恢复。
    /// </summary>
    public class RetainedR926ToolbarTests
    {
        private static IReadOnlyList<ToolbarItemDefinition> BuiltIns => ToolbarDefaults.CreateBuiltIns();

        private static readonly string[] DefaultVisibleIds =
        {
            "newproject", "openfile", "opensolution",
            "undo", "redo",
            "cut", "copy", "paste",
            "build", "run", "debug", "stop",
            "config", "startargs",
        };

        [Fact]
        public void R926_ToolbarDefaults_OrderingVisibilityKindsAndGroups()
        {
            var model = new ToolbarModel(BuiltIns);

            Assert.Equal(23, model.Entries.Count);
            Assert.Equal(DefaultVisibleIds, model.VisibleEntries.Select(e => e.Definition.Id));
            Assert.Equal(new[] { "文件", "历史", "剪贴", "生成", "配置" },
                DistinctConsecutiveGroups(model.VisibleEntries));
            Assert.Empty(model.CustomCommands);

            Assert.False(model.IsVisible("save"));
            var save = model.TryGet("save")!;
            Assert.False(save.Visible);
            Assert.Equal(ToolbarItemKind.Button, save.Definition.Kind);
            Assert.Equal("文件", save.Definition.Group);
            Assert.Equal("Save", save.Definition.IconKey);
            Assert.Equal("Save", save.Definition.CommandId);
            Assert.Equal(3, save.Order);

            Assert.False(model.IsVisible("rebuild"));
            Assert.False(model.IsVisible("findinfiles"));
            Assert.False(model.IsVisible("bookmark"));
            Assert.False(model.IsVisible("designer"));

            var config = model.TryGet("config")!;
            Assert.True(config.Visible);
            Assert.Equal(ToolbarItemKind.BuildConfiguration, config.Definition.Kind);
            Assert.Equal("配置:", config.Definition.Title);
            Assert.Equal("配置", config.Definition.Group);

            var startArgs = model.TryGet("startargs")!;
            Assert.Equal(ToolbarItemKind.Text, startArgs.Definition.Kind);
            Assert.Equal("startargs", startArgs.Definition.CommandId);

            Assert.Null(model.TryGet("missing"));
            Assert.False(model.IsVisible("missing"));
            Assert.Null(model.TryGetCustomCommand("missing"));
        }

        [Fact]
        public void R926_ToolbarVisibilityMoveReorderAndReset()
        {
            var model = new ToolbarModel(BuiltIns);
            var events = 0;
            model.Changed += () => events++;

            Assert.True(model.SetVisible("save", true));
            Assert.Equal(1, events);
            Assert.Equal("save", model.VisibleEntries[3].Definition.Id);
            Assert.False(model.SetVisible("save", true));
            Assert.Equal(1, events);

            Assert.True(model.Toggle("bookmark"));
            Assert.Equal(2, events);
            Assert.Equal("bookmark", model.VisibleEntries[13].Definition.Id);
            Assert.True(model.Toggle("bookmark"));
            Assert.Equal(3, events);
            Assert.False(model.IsVisible("bookmark"));

            Assert.True(model.Toggle("save"));
            Assert.Equal(4, events);
            Assert.False(model.IsVisible("save"));

            Assert.False(model.Toggle("missing"));
            Assert.False(model.SetVisible("missing", true));
            Assert.Equal(4, events);

            // 上移/下移：跨过隐藏项按全部条目顺序移动，并规范化 Order 为连续 0..N-1。
            Assert.True(model.Move("openfile", -1));
            Assert.Equal(5, events);
            Assert.Equal(new[] { "openfile", "newproject" }, model.Entries.Take(2).Select(e => e.Definition.Id));
            Assert.Equal(Enumerable.Range(0, model.Entries.Count), model.Entries.Select(e => e.Order));

            Assert.False(model.Move("openfile", -5));
            Assert.Equal(5, events);
            Assert.True(model.Move("openfile", 1));
            Assert.Equal(6, events);
            Assert.Equal(new[] { "newproject", "openfile" }, model.Entries.Take(2).Select(e => e.Definition.Id));

            Assert.True(model.Move("newproject", 999));
            Assert.Equal(7, events);
            Assert.Equal("newproject", model.Entries[^1].Definition.Id);

            Assert.True(model.Reorder("startargs", 0));
            Assert.Equal(8, events);
            Assert.Equal("startargs", model.Entries[0].Definition.Id);
            Assert.Equal(Enumerable.Range(0, model.Entries.Count), model.Entries.Select(e => e.Order));

            // 隐藏项也可以调整顺序（工具栏本身仍只显示可见项）。
            Assert.True(model.Move("save", -999));
            Assert.Equal(9, events);
            Assert.Equal("save", model.Entries[0].Definition.Id);
            Assert.False(model.IsVisible("save"));
            Assert.NotEqual("save", model.VisibleEntries[0].Definition.Id);

            Assert.False(model.Move("missing", 1));
            Assert.False(model.Reorder("missing", 0));
            Assert.Equal(9, events);

            model.Reset();
            Assert.Equal(10, events);
            Assert.Equal(DefaultVisibleIds, model.VisibleEntries.Select(e => e.Definition.Id));
            Assert.Equal(0, model.TryGet("newproject")!.Order);
            Assert.Equal(22, model.TryGet("startargs")!.Order);
            Assert.False(model.IsVisible("save"));

            // Reset 始终通知（即使已是默认布局）。
            model.Reset();
            Assert.Equal(11, events);
        }

        [Fact]
        public void R926_ToolbarCustomCommands_CrudAndValidation()
        {
            var model = new ToolbarModel(BuiltIns);
            var events = 0;
            model.Changed += () => events++;

            Assert.Null(model.UpsertCustomCommand(null, out var error));
            Assert.False(string.IsNullOrEmpty(error));
            Assert.Null(model.UpsertCustomCommand(new ToolbarCustomCommand { Title = "  ", Command = "notepad.exe" }, out error));
            Assert.False(string.IsNullOrEmpty(error));
            Assert.Null(model.UpsertCustomCommand(new ToolbarCustomCommand { Title = "记事本", Command = "  " }, out error));
            Assert.False(string.IsNullOrEmpty(error));
            Assert.Equal(0, events);

            var id = model.UpsertCustomCommand(new ToolbarCustomCommand
            {
                Title = " 记事本 ",
                Command = " notepad.exe ",
                Arguments = " a.txt ",
                WorkingDirectory = " C:\\Temp ",
                Tooltip = " 记事本打开 ",
            }, out error);
            Assert.Null(error);
            Assert.Equal("custom-1", id);
            Assert.Equal(1, events);

            var command = model.TryGetCustomCommand(id!)!;
            Assert.Equal("记事本", command.Title);
            Assert.Equal("notepad.exe", command.Command);
            Assert.Equal("a.txt", command.Arguments);
            Assert.Equal("C:\\Temp", command.WorkingDirectory);
            Assert.Equal("记事本打开", command.Tooltip);

            var entry = model.TryGet(id!)!;
            Assert.True(entry.Visible);
            Assert.Equal(ToolbarItemKind.CustomTool, entry.Definition.Kind);
            Assert.Equal(ToolbarModel.CustomGroup, entry.Definition.Group);
            Assert.Equal("记事本", entry.Definition.Title);
            Assert.Equal("记事本打开", entry.Definition.Tooltip);
            Assert.Equal("Tool", entry.Definition.IconKey);
            Assert.NotNull(entry.CustomCommand);
            Assert.Equal(id, model.VisibleEntries[^1].Definition.Id);
            Assert.Equal(24, model.Entries.Count);

            // 对外返回的副本不可反向修改模型。
            command.Title = "被改动";
            ((ToolbarCustomCommand)model.CustomCommands[0]).Title = "被改动";
            Assert.Equal("记事本", model.TryGetCustomCommand(id!)!.Title);

            // 更新保留原 id、显隐与顺序；空提示回退默认值。
            var updatedId = model.UpsertCustomCommand(new ToolbarCustomCommand
            {
                Id = id!,
                Title = "新记事本",
                Command = "cmd.exe",
                Arguments = "/c echo hi",
            }, out error);
            Assert.Equal(id, updatedId);
            Assert.Null(error);
            Assert.Equal(2, events);
            var updated = model.TryGet(id!)!;
            Assert.Equal("新记事本", updated.Definition.Title);
            Assert.Equal("外部工具：新记事本", updated.Definition.Tooltip);
            Assert.Equal("cmd.exe", updated.CustomCommand!.Command);
            Assert.Equal("/c echo hi", updated.CustomCommand.Arguments);
            Assert.True(updated.Visible);

            Assert.True(model.SetVisible(id!, false));
            Assert.Equal(3, events);
            var orderBefore = model.TryGet(id!)!.Order;
            Assert.Equal(id, model.UpsertCustomCommand(new ToolbarCustomCommand
            {
                Id = id!,
                Title = "改名",
                Command = "cmd.exe",
            }, out error));
            Assert.Equal(4, events);
            Assert.False(model.IsVisible(id!));
            Assert.Equal(orderBefore, model.TryGet(id!)!.Order);
            Assert.Equal("改名", model.TryGet(id!)!.Definition.Title);

            // id 与内置项冲突时拒绝。
            Assert.Null(model.UpsertCustomCommand(new ToolbarCustomCommand
            {
                Id = "newproject",
                Title = "重复",
                Command = "x.exe",
            }, out error));
            Assert.False(string.IsNullOrEmpty(error));
            Assert.Equal(4, events);
            Assert.Equal("新建项目", model.TryGet("newproject")!.Definition.Title);

            var id2 = model.UpsertCustomCommand(new ToolbarCustomCommand
            {
                Title = "工具2",
                Command = "x.exe",
            }, out error);
            Assert.Equal("custom-2", id2);
            Assert.Null(error);
            Assert.Equal(5, events);

            Assert.True(model.RemoveCustomCommand(id));
            Assert.Equal(6, events);
            Assert.Null(model.TryGet(id!));
            Assert.Null(model.TryGetCustomCommand(id));
            Assert.False(model.RemoveCustomCommand(id));
            Assert.Equal(6, events);
            Assert.NotNull(model.TryGet(id2!));

            Assert.True(model.RemoveCustomCommand(id2));
            Assert.Equal(7, events);
            Assert.Empty(model.CustomCommands);
            Assert.Equal(23, model.Entries.Count);
        }

        [Fact]
        public void R926_ToolbarStateJsonMergeApplyAndResetKeepsCustomTools()
        {
            var model = new ToolbarModel(BuiltIns);
            model.SetVisible("save", true);
            model.SetVisible("build", false);
            var customId = model.UpsertCustomCommand(new ToolbarCustomCommand
            {
                Title = "外部A",
                Command = "cmd.exe",
                Arguments = "/c echo a",
                WorkingDirectory = "C:\\Windows",
                Tooltip = "提示A",
            }, out var error)!;
            Assert.Null(error);
            Assert.True(model.Move(customId, -2));

            var state = model.ToState();
            Assert.Equal(24, state.Items.Count);
            Assert.Single(state.CustomCommands);

            var options = new JsonSerializerOptions { WriteIndented = true };
            var settings = new IdeSettings { Toolbar = state, ThemeVariant = "Light" };
            var json = JsonSerializer.Serialize(settings, options);
            Assert.Contains("\"CustomCommands\"", json);
            Assert.Contains("cmd.exe", json);

            var loaded = JsonSerializer.Deserialize<IdeSettings>(json, options)!;
            Assert.Equal("Light", loaded.ThemeVariant);
            Assert.NotNull(loaded.Toolbar);
            var restored = new ToolbarModel(BuiltIns, loaded.Toolbar);
            AssertSameToolbar(model, restored);
            Assert.True(restored.IsVisible("save"));
            Assert.False(restored.IsVisible("build"));
            Assert.Equal("外部A", restored.TryGetCustomCommand(customId)!.Title);

            // 非法外部工具/重复 id/与内置项冲突 id 跳过；未知项暂存不显示，不影响内置项默认值。
            var noisy = new ToolbarState
            {
                Items = new List<ToolbarItemState>
                {
                    new() { Id = "ghost", Visible = true, Order = 0 },
                    new() { Id = "save", Visible = true, Order = 5 },
                },
                CustomCommands = new List<ToolbarCustomCommand>
                {
                    new() { Id = "bad1", Title = "", Command = "x.exe" },
                    new() { Id = "bad2", Title = "T", Command = "" },
                    new() { Id = "newproject", Title = "冲突", Command = "x.exe" },
                    new() { Id = "custom-ok", Title = "外部B", Command = "notepad.exe", Arguments = "b.txt" },
                    new() { Id = "custom-ok", Title = "重复", Command = "x.exe" },
                },
            };
            var merged = new ToolbarModel(BuiltIns, noisy);
            Assert.Null(merged.TryGet("ghost"));
            Assert.True(merged.IsVisible("save"));
            Assert.Equal(5, merged.TryGet("save")!.Order);
            Assert.True(merged.IsVisible("build"));
            Assert.Single(merged.CustomCommands);
            Assert.Equal("外部B", merged.TryGetCustomCommand("custom-ok")!.Title);
            Assert.NotNull(merged.TryGet("custom-ok"));

            // ApplyState 用工作副本覆盖（删除外部工具、修改显隐/顺序）。
            var working = new ToolbarModel(model.BaseDefinitions, model.ToState());
            Assert.True(working.RemoveCustomCommand(customId));
            Assert.True(working.SetVisible("openfile", false));
            model.ApplyState(working.ToState());
            Assert.False(model.IsVisible("openfile"));
            Assert.Empty(model.CustomCommands);
            Assert.Null(model.TryGetCustomCommand(customId));
            Assert.True(model.IsVisible("save"));

            // 默认设置、JSON 中 Toolbar 为 null 时安全回退。
            Assert.NotNull(new IdeSettings().Toolbar);
            var nullSettings = JsonSerializer.Deserialize<IdeSettings>("{\"Toolbar\":null}", options)!;
            Assert.Null(nullSettings.Toolbar);
            var safe = new ToolbarModel(BuiltIns, nullSettings.Toolbar);
            Assert.Equal(DefaultVisibleIds, safe.VisibleEntries.Select(e => e.Definition.Id));

            // Reset 保留外部工具定义，并将其恢复为可见且排在末尾的默认位置。
            var resetModel = new ToolbarModel(BuiltIns);
            var resetCustomId = resetModel.UpsertCustomCommand(new ToolbarCustomCommand
            {
                Title = "保留工具",
                Command = "notepad.exe",
            }, out _)!;
            Assert.True(resetModel.Reorder(resetCustomId, 0));
            Assert.True(resetModel.SetVisible(resetCustomId, false));
            resetModel.Reset();
            Assert.True(resetModel.IsVisible(resetCustomId));
            Assert.Equal(resetCustomId, resetModel.VisibleEntries[^1].Definition.Id);
            Assert.Equal("保留工具", resetModel.TryGetCustomCommand(resetCustomId)!.Title);
        }

        [Fact]
        public void R926_ToolbarRegisterExtensionAndPendingStateRestore()
        {
            var model = new ToolbarModel(BuiltIns);
            var events = 0;
            model.Changed += () => events++;

            var hello = new ToolbarItemDefinition(
                "exthello", "扩展命令", ToolbarItemKind.Text, "扩展", "运行扩展", null, "SayHi", 4, true);
            var hidden = new ToolbarItemDefinition(
                "exthidden", "隐藏扩展", ToolbarItemKind.Button, "扩展", "提示", "M2 2H22V22H2Z", "ExtHidden", 30, false);

            Assert.True(model.RegisterItem(hello));
            Assert.Equal(1, events);
            Assert.True(model.TryGet("exthello")!.Visible);
            Assert.Equal("SayHi", model.TryGet("exthello")!.Definition.CommandId);
            Assert.Equal("exthello", model.VisibleEntries[3].Definition.Id);

            Assert.False(model.RegisterItem(hello with { Title = "重复" }));
            Assert.False(model.RegisterItem(new ToolbarItemDefinition("", "空", ToolbarItemKind.Button, "扩展")));
            Assert.Equal(1, events);

            Assert.True(model.RegisterItem(hidden));
            Assert.Equal(2, events);
            Assert.False(model.IsVisible("exthidden"));
            Assert.Equal("扩展", model.TryGet("exthidden")!.Definition.Group);
            Assert.True(model.SetVisible("exthidden", true));
            Assert.Equal(3, events);
            Assert.Equal("exthidden", model.VisibleEntries[^1].Definition.Id);

            // 模拟重启：先把包含扩展项状态的快照交给尚只注册内置项的新模型。
            var state = model.ToState();
            var fresh = new ToolbarModel(BuiltIns, state);
            Assert.Null(fresh.TryGet("exthello"));
            Assert.Null(fresh.TryGet("exthidden"));
            Assert.Equal(DefaultVisibleIds, fresh.VisibleEntries.Select(e => e.Definition.Id));

            // 扩展重新注册后恢复上次保存的显隐/顺序（含隐藏扩展被用户打开后的状态）。
            Assert.True(fresh.RegisterItem(hello));
            Assert.True(fresh.RegisterItem(hidden));
            Assert.True(fresh.IsVisible("exthidden"));
            Assert.Equal(4, fresh.TryGet("exthello")!.Order);
            Assert.Equal(30, fresh.TryGet("exthidden")!.Order);
            Assert.Equal("exthidden", fresh.VisibleEntries[^1].Definition.Id);

            // 未注册扩展的状态继续保留在快照中；注销扩展后从快照移除。
            var savedAgain = fresh.ToState();
            var third = new ToolbarModel(BuiltIns, savedAgain);
            Assert.Equal(DefaultVisibleIds, third.VisibleEntries.Select(e => e.Definition.Id));
            Assert.True(third.RegisterItem(hello));
            Assert.Equal(4, third.TryGet("exthello")!.Order);
            Assert.True(third.UnregisterItem("exthello"));
            Assert.False(third.UnregisterItem("exthello"));
            Assert.False(third.UnregisterItem("missing"));
            Assert.Null(third.TryGet("exthello"));
            Assert.DoesNotContain(third.ToState().Items, i => i.Id == "exthello");
            Assert.Contains(third.ToState().Items, i => i.Id == "exthidden");

            // Reset 清除尚未注册的扩展暂存状态，扩展重新注册时回到默认位置。
            var fourth = new ToolbarModel(BuiltIns, savedAgain);
            fourth.Reset();
            Assert.True(fourth.RegisterItem(hello));
            Assert.Equal(24, fourth.Entries.Count); // 23 内置 + exthello
            Assert.True(fourth.IsVisible("exthello"));
            Assert.Equal(4, fourth.TryGet("exthello")!.Order);
            Assert.True(fourth.RegisterItem(hidden));
            Assert.False(fourth.IsVisible("exthidden")); // Reset 后隐藏扩展的暂存“已显示”状态被清除
        }

        private static string[] DistinctConsecutiveGroups(IReadOnlyList<ToolbarEntry> entries)
        {
            var groups = new List<string>();
            foreach (var entry in entries)
            {
                if (groups.Count == 0 || !string.Equals(groups[^1], entry.Definition.Group, StringComparison.Ordinal))
                    groups.Add(entry.Definition.Group);
            }
            return groups.ToArray();
        }

        private static void AssertSameToolbar(ToolbarModel expected, ToolbarModel actual)
        {
            var expectedEntries = expected.Entries;
            var actualEntries = actual.Entries;
            Assert.Equal(expectedEntries.Select(e => e.Definition.Id), actualEntries.Select(e => e.Definition.Id));
            for (var i = 0; i < expectedEntries.Count; i++)
            {
                Assert.Equal(expectedEntries[i].Definition.Title, actualEntries[i].Definition.Title);
                Assert.Equal(expectedEntries[i].Definition.Kind, actualEntries[i].Definition.Kind);
                Assert.Equal(expectedEntries[i].Definition.Group, actualEntries[i].Definition.Group);
                Assert.Equal(expectedEntries[i].Definition.Tooltip, actualEntries[i].Definition.Tooltip);
                Assert.Equal(expectedEntries[i].Definition.IconKey, actualEntries[i].Definition.IconKey);
                Assert.Equal(expectedEntries[i].Definition.CommandId, actualEntries[i].Definition.CommandId);
                Assert.Equal(expectedEntries[i].Visible, actualEntries[i].Visible);
                Assert.Equal(expectedEntries[i].Order, actualEntries[i].Order);
            }

            var expectedCustom = expected.CustomCommands;
            var actualCustom = actual.CustomCommands;
            Assert.Equal(expectedCustom.Count, actualCustom.Count);
            for (var i = 0; i < expectedCustom.Count; i++)
            {
                Assert.Equal(expectedCustom[i].Id, actualCustom[i].Id);
                Assert.Equal(expectedCustom[i].Title, actualCustom[i].Title);
                Assert.Equal(expectedCustom[i].Command, actualCustom[i].Command);
                Assert.Equal(expectedCustom[i].Arguments, actualCustom[i].Arguments);
                Assert.Equal(expectedCustom[i].WorkingDirectory, actualCustom[i].WorkingDirectory);
                Assert.Equal(expectedCustom[i].Tooltip, actualCustom[i].Tooltip);
            }
        }
    }
}
