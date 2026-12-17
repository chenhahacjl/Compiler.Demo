using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Avalonia.Input;
using Cocoa.IDE.Keybindings;
using Cocoa.IDE.Models;
using Xunit;

namespace Cocoa.Tests.CodeAnalysis
{
    /// <summary>
    /// R9.27 可自定义键位纯逻辑模型：
    /// 1) 内置默认键位、规范化与解析（别名/和弦/非法格式/修饰键过滤）；
    /// 2) 修改/禁用/冲突检测/未变化与事件语义；
    /// 3) 单条与全部恢复默认、仅保存自定义覆盖的 ToState；
    /// 4) 保存状态合并、未知 id/非法值容错、ApplyState 替换；
    /// 5) IdeSettings.Keybindings JSON 往返与 KeybindingRuntime。
    /// </summary>
    public class RetainedR927KeybindingTests
    {
        private static IReadOnlyList<KeybindingDefinition> BuiltIns => KeybindingDefaults.CreateBuiltIns();

        private static KeybindingModel NewModel(KeybindingState? saved = null)
            => new(BuiltIns, saved);

        [Fact]
        public void R927_Defaults_NormalizedUniqueAndParsable()
        {
            var definitions = BuiltIns;
            Assert.True(definitions.Count >= 30);

            // 命令 id 唯一
            Assert.Equal(definitions.Count, definitions.Select(d => d.CommandId).Distinct(StringComparer.OrdinalIgnoreCase).Count());

            // 非空默认键位规范化后保持不变，且无重复占用
            var gestures = new List<string>();
            foreach (var definition in definitions)
            {
                Assert.False(string.IsNullOrWhiteSpace(definition.DisplayName));
                Assert.False(string.IsNullOrWhiteSpace(definition.Category));
                Assert.True(KeybindingModel.TryNormalizeGesture(definition.DefaultGesture, out var normalizedDefault));
                Assert.Equal(definition.DefaultGesture, normalizedDefault);
                if (normalizedDefault.Length > 0) gestures.Add(normalizedDefault);
            }
            Assert.Equal(gestures.Count, gestures.Distinct(StringComparer.OrdinalIgnoreCase).Count());

            var model = NewModel();
            Assert.Equal(definitions.Count, model.Entries.Count);
            Assert.All(model.Entries, e => Assert.False(e.IsCustomized));
            Assert.Equal("Ctrl+Shift+N", model.GetGesture("file.newproject"));
            Assert.Equal("Ctrl+K,C", model.GetGesture("edit.commentselection"));
            Assert.Equal("Ctrl+K,U", model.GetGesture("edit.uncommentselection"));
            Assert.Equal("Ctrl+K,D", model.GetGesture("edit.formatdocument"));
            Assert.Equal("Ctrl+Shift+P", model.GetGesture("edit.quickopen.alt"));
            Assert.Null(model.GetGesture("missing.command"));
            Assert.Null(model.TryGet(" "));

            // 规范化：大小写/别名/空白/和弦
            Assert.True(KeybindingModel.TryNormalizeGesture("ctrl+shift+n", out var normalized));
            Assert.Equal("Ctrl+Shift+N", normalized);
            Assert.True(KeybindingModel.TryNormalizeGesture("control+o", out normalized));
            Assert.Equal("Ctrl+O", normalized);
            Assert.True(KeybindingModel.TryNormalizeGesture(" esc ", out normalized));
            Assert.Equal("Escape", normalized);
            Assert.True(KeybindingModel.TryNormalizeGesture("alt+del", out normalized));
            Assert.Equal("Alt+Delete", normalized);
            Assert.True(KeybindingModel.TryNormalizeGesture("ctrl+k, c", out normalized));
            Assert.Equal("Ctrl+K,C", normalized);
            Assert.True(KeybindingModel.TryNormalizeGesture("  ", out normalized));
            Assert.Equal("", normalized);

            // 非法格式
            Assert.False(KeybindingModel.TryNormalizeGesture("Ctrl+", out _));
            Assert.False(KeybindingModel.TryNormalizeGesture("Foo+Bar", out _));
            Assert.False(KeybindingModel.TryNormalizeGesture("Ctrl+Shift", out _));
            Assert.False(KeybindingModel.TryNormalizeGesture("Ctrl+A,B,C", out _));
            Assert.False(KeybindingModel.TryNormalizeGesture("Ctrl+K,", out _));
            Assert.False(KeybindingModel.TryNormalizeGesture("123", out _));

            // 单段解析（用于 Avalonia KeyGesture）
            Assert.True(KeybindingModel.TryParseGesture("Ctrl+Shift+P", out var key, out var modifiers));
            Assert.Equal(Key.P, key);
            Assert.Equal(KeyModifiers.Control | KeyModifiers.Shift, modifiers);
            Assert.False(KeybindingModel.TryParseGesture("Ctrl+K,C", out _, out _));
            Assert.False(KeybindingModel.TryParseGesture("", out _, out _));
        }

        [Fact]
        public void R927_SetGesture_EventsConflictAndDisable()
        {
            var model = NewModel();
            var changed = 0;
            model.Changed += () => changed++;

            // 修改为新的可用键位
            Assert.True(model.TrySetGesture("file.save", "ctrl+alt+s", out var error));
            Assert.Null(error);
            Assert.Equal(1, changed);
            Assert.Equal("Ctrl+Alt+S", model.GetGesture("file.save"));
            Assert.True(model.TryGet("file.save")!.IsCustomized);

            // 相同值：无变化、无事件、无错误
            Assert.False(model.TrySetGesture("file.save", "Ctrl+Alt+S", out error));
            Assert.Null(error);
            Assert.Equal(1, changed);

            // 非法格式：报错、不修改、不触发事件
            Assert.False(model.TrySetGesture("file.save", "Ctrl+", out error));
            Assert.NotNull(error);
            Assert.Equal("Ctrl+Alt+S", model.GetGesture("file.save"));
            Assert.Equal(1, changed);

            // 未知命令
            Assert.False(model.TrySetGesture("missing.command", "Ctrl+M", out error));
            Assert.NotNull(error);
            Assert.Equal(1, changed);

            // 与其它命令冲突（不区分大小写）：报错并指出冲突命令名
            var conflict = model.FindConflict("file.save", "f6");
            Assert.NotNull(conflict);
            Assert.Equal("build.build", conflict!.CommandId);
            Assert.False(model.TrySetGesture("file.save", "F6", out error));
            Assert.Contains("生成", error);
            Assert.Equal("Ctrl+Alt+S", model.GetGesture("file.save"));
            Assert.Equal(1, changed);

            // 自身原键位不算冲突
            Assert.Null(model.FindConflict("build.build", "F6"));
            Assert.False(model.TrySetGesture("build.build", "F6", out error));
            Assert.Null(error);

            // 禁用（空字符串）释放原键位
            Assert.True(model.TrySetGesture("debug.start", "", out error));
            Assert.Null(error);
            Assert.Equal(2, changed);
            Assert.Equal("", model.GetGesture("debug.start"));
            Assert.True(model.TryGet("debug.start")!.IsCustomized);
            Assert.Null(model.FindConflict("build.run", "F5"));
            Assert.False(model.TrySetGesture("debug.start", "", out error));
            Assert.Null(error);
            Assert.Equal(2, changed);

            // 其它命令可以占用已释放的 F5
            Assert.True(model.SetGesture("build.run", "F5"));
            Assert.Equal(3, changed);
            Assert.Equal("F5", model.GetGesture("build.run"));

            // 和弦键同样可修改并参与冲突检测
            Assert.True(model.SetGesture("edit.commentselection", "ctrl+k,ctrl+m"));
            Assert.Equal("Ctrl+K,Ctrl+M", model.GetGesture("edit.commentselection"));
            Assert.False(model.TrySetGesture("edit.uncommentselection", "Ctrl+K,Ctrl+M", out error));
            Assert.Equal("注释选中行", model.TryGet("edit.commentselection")!.Definition.DisplayName);
            Assert.Contains("注释选中行", error);
        }

        [Fact]
        public void R927_ResetAndState_OnlyCustomizedPersisted()
        {
            var model = NewModel();
            var changed = 0;
            model.Changed += () => changed++;

            Assert.False(model.Reset("file.save"));
            Assert.False(model.Reset("missing.command"));
            Assert.False(model.ResetAll());
            Assert.Equal(0, changed);
            Assert.Empty(ToStateJson(model));

            Assert.True(model.SetGesture("file.save", "Ctrl+Alt+S"));
            Assert.True(model.SetGesture("debug.stepinto", ""));
            Assert.True(model.SetGesture("edit.peekdefinition", "Alt+P"));

            var state = model.ToState();
            Assert.Equal(3, state.Bindings.Count);
            Assert.Equal("Ctrl+Alt+S", state.Bindings["file.save"]);
            Assert.Equal("", state.Bindings["debug.stepinto"]);
            Assert.Equal("Alt+P", state.Bindings["edit.peekdefinition"]);
            Assert.DoesNotContain("file.openfile", state.Bindings.Keys);

            // 单条恢复默认
            Assert.True(model.Reset("file.save"));
            Assert.False(model.Reset("file.save"));
            Assert.Equal("Ctrl+S", model.GetGesture("file.save"));
            Assert.False(model.TryGet("file.save")!.IsCustomized);
            Assert.Equal(2, model.ToState().Bindings.Count);

            // 全部恢复默认
            Assert.True(model.ResetAll());
            Assert.All(model.Entries, e => Assert.False(e.IsCustomized));
            Assert.Empty(model.ToState().Bindings);
            Assert.False(model.ResetAll());
        }

        [Fact]
        public void R927_SavedState_MergeIgnoredAndApplyState()
        {
            var saved = new KeybindingState();
            saved.Bindings["FILE.SAVE"] = "ctrl+alt+s";
            saved.Bindings["edit.gotodefinition"] = "ctrl+t";
            saved.Bindings["debug.togglebreakpoint"] = "";       // 禁用
            saved.Bindings["unknown.command"] = "Ctrl+Q";        // 未知 id 忽略
            saved.Bindings["file.openfile"] = "Ctrl+??";         // 非法值忽略
            saved.Bindings["  "] = "Ctrl+M";                     // 空白 id 忽略

            var model = NewModel(saved);
            Assert.Equal("Ctrl+Alt+S", model.GetGesture("file.save"));
            Assert.Equal("Ctrl+T", model.GetGesture("edit.gotodefinition"));
            Assert.Equal("", model.GetGesture("debug.togglebreakpoint"));
            Assert.Equal("Ctrl+O", model.GetGesture("file.openfile"));
            Assert.Equal(3, model.ToState().Bindings.Count);

            // ApplyState 替换而不是叠加
            var next = new KeybindingState();
            next.Bindings["file.save"] = "Ctrl+Alt+X";
            var changed = 0;
            model.Changed += () => changed++;
            model.ApplyState(next);
            Assert.Equal(1, changed);
            Assert.Equal("Ctrl+Alt+X", model.GetGesture("file.save"));
            Assert.Equal("F12", model.GetGesture("edit.gotodefinition"));
            Assert.Equal("F9", model.GetGesture("debug.togglebreakpoint"));
            Assert.Single(model.ToState().Bindings);

            model.ApplyState(null);
            Assert.Equal(2, changed);
            Assert.Empty(model.ToState().Bindings);

            // null/空字典容错
            var nullBindings = new KeybindingState { Bindings = null! };
            var fallback = NewModel(nullBindings);
            Assert.All(fallback.Entries, e => Assert.False(e.IsCustomized));
        }

        [Fact]
        public void R927_IdeSettingsJsonRoundTrip_AndRuntime()
        {
            var settings = new IdeSettings();
            settings.Keybindings.Bindings["file.save"] = "Ctrl+Alt+S";
            settings.Keybindings.Bindings["debug.togglebreakpoint"] = "";
            settings.Keybindings.Bindings["edit.commentselection"] = "Ctrl+K,Ctrl+M";

            var json = JsonSerializer.Serialize(settings);
            var restored = JsonSerializer.Deserialize<IdeSettings>(json);
            Assert.NotNull(restored);
            Assert.Equal(3, restored!.Keybindings.Bindings.Count);
            Assert.Equal("Ctrl+Alt+S", restored.Keybindings.Bindings["file.save"]);
            Assert.Equal("", restored.Keybindings.Bindings["debug.togglebreakpoint"]);
            Assert.Equal("Ctrl+K,Ctrl+M", restored.Keybindings.Bindings["edit.commentselection"]);

            var model = NewModel(restored.Keybindings);
            Assert.Equal("Ctrl+Alt+S", model.GetGesture("file.save"));
            Assert.Equal("", model.GetGesture("debug.togglebreakpoint"));
            Assert.Equal("Ctrl+K,Ctrl+M", model.GetGesture("edit.commentselection"));

            var previous = KeybindingRuntime.Current;
            try
            {
                KeybindingRuntime.Current = model;
                Assert.Same(model, KeybindingRuntime.Current);
            }
            finally
            {
                KeybindingRuntime.Current = previous;
            }
        }

        [Fact]
        public void R927_FormatGesture_KeyModifiersAndModifierKeys()
        {
            Assert.True(KeybindingModel.IsModifierKey(Key.LeftCtrl));
            Assert.True(KeybindingModel.IsModifierKey(Key.RightShift));
            Assert.True(KeybindingModel.IsModifierKey(Key.LeftAlt));
            Assert.False(KeybindingModel.IsModifierKey(Key.A));
            Assert.False(KeybindingModel.IsModifierKey(Key.F12));

            Assert.Equal("Ctrl+Shift+N", KeybindingModel.FormatGesture(Key.N, KeyModifiers.Control | KeyModifiers.Shift));
            Assert.Equal("Alt+F12", KeybindingModel.FormatGesture(Key.F12, KeyModifiers.Alt));
            Assert.Equal("F9", KeybindingModel.FormatGesture(Key.F9, KeyModifiers.None));
            Assert.Equal("Ctrl+Space", KeybindingModel.FormatGesture(Key.Space, KeyModifiers.Control));
            Assert.Equal("", KeybindingModel.FormatGesture(Key.LeftCtrl, KeyModifiers.Control));
            Assert.Equal("", KeybindingModel.FormatGesture(default, KeyModifiers.None));
        }

        private static string[] ToStateJson(KeybindingModel model)
            => model.ToState().Bindings.Keys.ToArray();
    }
}
