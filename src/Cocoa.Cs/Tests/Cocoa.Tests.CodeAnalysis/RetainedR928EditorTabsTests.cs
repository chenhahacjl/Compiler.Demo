using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Cocoa.IDE.Models;
using Cocoa.IDE.ViewModels;
using Xunit;

namespace Cocoa.Tests.CodeAnalysis
{
    /// <summary>
    /// R9.28 编辑器标签组/预览标签/会话恢复：
    /// 1) 标签组默认不变量、拆分/移动/激活/关闭组与扁平 Tabs 镜像；
    /// 2) 预览标签原位替换、固定、编辑/保存自动固定与跨组隔离；
    /// 3) 关闭组/关闭其它标签的脏标签确认与取消；
    /// 4) 会话快照捕获/恢复（组顺序/活动组/活动标签/预览/光标/组标题）、缺失文件跳过与 JSON 往返。
    /// </summary>
    public class RetainedR928EditorTabsTests
    {
        [Fact]
        public void R928_TabGroups_SplitMoveActivateAndClose()
        {
            using var ws = new TempWorkspace("a.co", "b.co", "c.co", "d.co");
            var tabs = new EditorTabsViewModel();
            try
            {
                Assert.Single(tabs.Groups);
                Assert.False(tabs.HasMultipleGroups);
                Assert.Same(tabs.Groups[0], tabs.ActiveGroup);
                Assert.Equal("group-1", tabs.Groups[0].Id);
                Assert.Equal("组 1", tabs.Groups[0].Title);
                Assert.Null(tabs.ActiveTab);

                var a = tabs.OpenFile(ws.File("a.co"));
                var b = tabs.OpenFile(ws.File("b.co"));
                Assert.Equal(new[] { a, b }, tabs.Groups[0].Tabs);
                Assert.Equal(new[] { a, b }, tabs.Tabs);
                Assert.Same(b, tabs.ActiveTab);
                Assert.Same(b, tabs.ActiveGroup!.ActiveTab);

                // 拆分当前标签到新组：源组保留（即使变空），新组含原标签并成为活动组
                var group2 = tabs.SplitActiveTabToNewGroup();
                Assert.Equal(2, tabs.Groups.Count);
                Assert.True(tabs.HasMultipleGroups);
                Assert.Equal(new[] { a }, tabs.Groups[0].Tabs);
                Assert.Same(a, tabs.Groups[0].ActiveTab); // 源组活动标签回落到相邻的 a
                Assert.Equal(new[] { b }, group2.Tabs);
                Assert.Same(group2, tabs.ActiveGroup);
                Assert.Same(b, tabs.ActiveTab);
                Assert.Equal(new[] { a, b }, tabs.Tabs);

                // 新建并激活空组，打开文件进入该组
                var group3 = tabs.CreateGroup(activate: true);
                Assert.Equal(3, tabs.Groups.Count);
                Assert.Same(group3, tabs.ActiveGroup);
                Assert.Null(tabs.ActiveTab);
                var c = tabs.OpenFile(ws.File("c.co"));
                Assert.Equal(new[] { c }, group3.Tabs);
                Assert.Same(c, tabs.ActiveTab);

                // 移动标签到另一组并激活它
                Assert.True(tabs.MoveTabToGroup(a, group2));
                Assert.Same(group2, tabs.ActiveGroup);
                Assert.Same(a, tabs.ActiveTab);
                Assert.Equal(new[] { b, a }, group2.Tabs);
                Assert.Equal(new[] { c }, group3.Tabs);
                // 扁平镜像仍包含全部标签
                Assert.Equal(new[] { a, b, c }, tabs.Tabs.OrderBy(t => t.FileName).ToArray());

                // 切换到记住活动标签的组
                tabs.ActivateGroup(group3);
                Assert.Same(group3, tabs.ActiveGroup);
                Assert.Same(c, tabs.ActiveTab);
                Assert.True(group3.IsActive);
                Assert.False(group2.IsActive);

                // 激活组内非活动标签
                var group2First = group2.Tabs[0];
                tabs.Activate(group2First);
                Assert.Same(group2, tabs.ActiveGroup);
                Assert.Same(group2First, tabs.ActiveTab);

                // 关闭组内最后一个标签会关闭该组并切换到邻近组
                tabs.ActivateGroup(group3);
                tabs.CloseTab(c);
                Assert.Single(tabs.Groups);
                Assert.DoesNotContain(group3, tabs.Groups);
                Assert.Same(group2, tabs.ActiveGroup);
                Assert.Same(group2.ActiveTab, tabs.ActiveTab);

                // 仅剩一个组时 CloseGroup 不生效
                tabs.CloseGroup(tabs.Groups[0]);
                Assert.Single(tabs.Groups);

                // 重新拆出一个组并关闭另一组：标签从扁平集合移除并回退到剩余组
                var extra = tabs.SplitTabToNewGroup(tabs.Groups[0].Tabs[0]);
                Assert.Equal(2, tabs.Groups.Count);
                var toClose = tabs.Groups.First(g => !ReferenceEquals(g, tabs.ActiveGroup));
                var closedTabs = toClose.Tabs.ToList();
                tabs.CloseGroup(toClose);
                Assert.Single(tabs.Groups);
                Assert.Same(extra, tabs.ActiveGroup);
                Assert.False(tabs.HasMultipleGroups);
                foreach (var closed in closedTabs)
                    Assert.DoesNotContain(closed, tabs.Tabs);

                // 向活动组添加外部已有标签（浮窗交还）不切换活动标签
                var d = new EditorTabViewModel(ws.File("d.co"));
                var activeBefore = tabs.ActiveTab;
                tabs.AddExistingTab(d);
                Assert.Contains(d, tabs.Tabs);
                Assert.Contains(d, tabs.ActiveGroup!.Tabs);
                Assert.Same(activeBefore, tabs.ActiveTab);

                // 全部关闭后保留一个空活动组
                tabs.CloseAll();
                Assert.Single(tabs.Groups);
                Assert.Empty(tabs.Tabs);
                Assert.Empty(tabs.Groups[0].Tabs);
                Assert.Null(tabs.ActiveTab);
                Assert.Same(tabs.Groups[0], tabs.ActiveGroup);
            }
            finally
            {
                tabs.DisposeSet();
            }
        }

        [Fact]
        public void R928_PreviewTabs_ReplacePinOnEditSaveAndGroupIsolation()
        {
            using var ws = new TempWorkspace("a.co", "b.co", "c.co", "d.co", "e.co", "f.co", "g.co");
            var tabs = new EditorTabsViewModel();
            try
            {
                // 首个预览标签
                var a = tabs.OpenFile(ws.File("a.co"), preview: true);
                Assert.True(a.IsPreview);
                Assert.Same(a, tabs.ActiveTab);

                // 再次预览打开：原位替换当前组旧预览标签
                var b = tabs.OpenFile(ws.File("b.co"), preview: true);
                Assert.True(b.IsPreview);
                Assert.Equal(new[] { b }, tabs.Groups[0].Tabs);
                Assert.Equal(new[] { b }, tabs.Tabs);
                Assert.DoesNotContain(a, tabs.Tabs);
                Assert.Same(b, tabs.ActiveTab);

                // 普通方式打开第三个文件：保留预览标签并激活普通标签
                var c = tabs.OpenFile(ws.File("c.co"));
                Assert.False(c.IsPreview);
                Assert.Equal(new[] { b, c }, tabs.Groups[0].Tabs);
                Assert.Same(c, tabs.ActiveTab);

                // 预览标签插在中间：替换后保持原索引
                tabs.CloseAll();
                var x = tabs.OpenFile(ws.File("a.co"));
                var y = tabs.OpenFile(ws.File("b.co"), preview: true);
                var z = tabs.OpenFile(ws.File("c.co"));
                var w = tabs.OpenFile(ws.File("d.co"), preview: true);
                Assert.Equal(new[] { x, w, z }, tabs.Groups[0].Tabs);
                Assert.True(w.IsPreview);
                Assert.Same(w, tabs.ActiveTab);
                Assert.DoesNotContain(y, tabs.Tabs);

                // 普通方式重新打开预览标签会固定它
                tabs.OpenFile(ws.File("d.co"));
                Assert.False(w.IsPreview);
                Assert.Same(w, tabs.ActiveTab);

                // 预览打开已存在的普通标签：保持普通并激活
                tabs.OpenFile(ws.File("a.co"), preview: true);
                Assert.False(x.IsPreview);
                Assert.Same(x, tabs.ActiveTab);

                // 双击/显式固定
                var p = tabs.OpenFile(ws.File("e.co"), preview: true);
                Assert.True(p.IsPreview);
                Assert.Equal(new[] { x, w, z, p }, tabs.Groups[0].Tabs);
                tabs.PinPreview(p);
                Assert.False(p.IsPreview);

                // 编辑预览标签内容自动固定
                var p2 = tabs.OpenFile(ws.File("e.co"), preview: true); // 已打开：仍是普通
                Assert.False(p2.IsPreview);
                tabs.CloseTab(p2);
                var p3 = tabs.OpenFile(ws.File("e.co"), preview: true);
                Assert.True(p3.IsPreview);
                p3.Content = "// edited";
                Assert.True(p3.IsModified);
                Assert.False(p3.IsPreview);

                // 保存也固定预览标签
                tabs.CloseTab(p3);
                var p4 = tabs.OpenFile(ws.File("e.co"), preview: true);
                Assert.True(p4.IsPreview);
                p4.MarkSaved();
                Assert.False(p4.IsPreview);
                Assert.False(p4.IsModified);

                // 跨组隔离：只替换活动组中的预览标签
                tabs.OpenFile(ws.File("c.co")); // 固定 c
                var groupB = tabs.SplitTabToNewGroup(tabs.Tabs.First(t => t.FileName == "c.co"));
                Assert.Equal(2, tabs.Groups.Count);
                var otherGroup = tabs.Groups.First(g => !ReferenceEquals(g, groupB));

                var previewOther = otherGroup.Tabs.FirstOrDefault(t => t.IsPreview);
                Assert.Null(previewOther); // 另一组无预览标签
                var pB1 = tabs.OpenFile(ws.File("f.co"), preview: true);
                Assert.True(pB1.IsPreview);
                Assert.Contains(pB1, groupB.Tabs);
                var pB2 = tabs.OpenFile(ws.File("g.co"), preview: true);
                Assert.True(pB2.IsPreview);
                Assert.DoesNotContain(pB1, groupB.Tabs);
                Assert.Contains(pB2, groupB.Tabs);
                // 另一组的标签不受影响
                Assert.Contains(otherGroup.Tabs, t => t.FileName == "d.co" && !t.IsPreview);
            }
            finally
            {
                tabs.DisposeSet();
            }
        }

        [Fact]
        public async Task R928_RequestCloseGroupAndOthers_ConfirmSemantics()
        {
            using var ws = new TempWorkspace("a.co", "b.co", "c.co", "d.co");
            var tabs = new EditorTabsViewModel();
            try
            {
                var a = tabs.OpenFile(ws.File("a.co"));
                var b = tabs.OpenFile(ws.File("b.co"));
                var c = tabs.OpenFile(ws.File("c.co"));
                var group2 = tabs.SplitTabToNewGroup(c);
                var group1 = tabs.Groups.First(g => !ReferenceEquals(g, group2));

                // 关闭其它标签：取消则保留其它标签
                tabs.ActivateGroup(group1);
                tabs.Activate(b);
                a.Content = "// dirty";
                // b 非脏，a 脏：先关闭 a 时取消应保留 a
                var confirmCalls = 0;
                tabs.ConfirmClose = _ => { confirmCalls++; return Task.FromResult(false); };
                await tabs.RequestCloseOtherTabsAsync(b);
                Assert.True(confirmCalls >= 1);
                Assert.Contains(a, group1.Tabs);
                Assert.Contains(b, group1.Tabs);

                // 确认后关闭组内其它标签（保留当前 b）
                tabs.ConfirmClose = _ => Task.FromResult(true);
                await tabs.RequestCloseOtherTabsAsync(b);
                Assert.Equal(new[] { b }, group1.Tabs);
                Assert.DoesNotContain(a, tabs.Tabs);

                // 关闭标签组：脏标签取消保留整组
                tabs.ActivateGroup(group2);
                c.Content = "// dirty group";
                tabs.ConfirmClose = _ => Task.FromResult(false);
                await tabs.RequestCloseGroupAsync(group2);
                Assert.Contains(group2, tabs.Groups);
                Assert.Contains(c, group2.Tabs);

                // 确认后关闭组，回退到另一组
                tabs.ConfirmClose = _ => Task.FromResult(true);
                await tabs.RequestCloseGroupAsync(group2);
                Assert.Single(tabs.Groups);
                Assert.Same(group1, tabs.ActiveGroup);
                Assert.Same(b, tabs.ActiveTab);
                Assert.DoesNotContain(c, tabs.Tabs);
            }
            finally
            {
                tabs.DisposeSet();
            }
        }

        [Fact]
        public void R928_SessionCaptureRestore_GroupOrderPreviewCursorsAndMissingFiles()
        {
            using var ws = new TempWorkspace("a.co", "b.co", "c.co");
            var tabs = new EditorTabsViewModel();
            try
            {
                var a = tabs.OpenFile(ws.File("a.co"));
                var b = tabs.OpenFile(ws.File("b.co"));
                var group2 = tabs.SplitTabToNewGroup(b);
                var group1 = tabs.Groups.First(g => !ReferenceEquals(g, group2));

                tabs.ActivateGroup(group1);
                var c = tabs.OpenFile(ws.File("c.co"), preview: true);
                a.CursorLine = 5;
                a.CursorColumn = 2;
                c.CursorLine = 9;
                c.CursorColumn = 4;
                tabs.Activate(a); // 活动组 group1 活动标签 a；c 保持预览但非活动

                var state = tabs.CaptureSession(@"C:\demo\App.cosln");
                Assert.Equal(@"C:\demo\App.cosln", state.SolutionPath);
                Assert.Equal(group1.Id, state.ActiveGroupId);
                Assert.False(state.IsEmpty);
                Assert.Equal(2, state.Groups.Count);

                var sGroup1 = state.Groups[0];
                Assert.Equal(group1.Id, sGroup1.Id);
                Assert.Equal("组 1", sGroup1.Title);
                Assert.Equal(0, sGroup1.ActiveTabIndex);
                Assert.Equal(new[] { ws.File("a.co"), ws.File("c.co") },
                    sGroup1.Tabs.Select(t => t.FilePath).ToArray());
                Assert.False(sGroup1.Tabs[0].IsPreview);
                Assert.Equal(5, sGroup1.Tabs[0].CursorLine);
                Assert.Equal(2, sGroup1.Tabs[0].CursorColumn);
                Assert.True(sGroup1.Tabs[1].IsPreview);
                Assert.Equal(9, sGroup1.Tabs[1].CursorLine);
                Assert.Equal(4, sGroup1.Tabs[1].CursorColumn);

                var sGroup2 = state.Groups[1];
                Assert.Equal(group2.Id, sGroup2.Id);
                Assert.Equal(new[] { ws.File("b.co") }, sGroup2.Tabs.Select(t => t.FilePath).ToArray());

                // IdeSettings JSON 往返
                var settings = new IdeSettings { EditorSession = state };
                var json = JsonSerializer.Serialize(settings);
                var loaded = JsonSerializer.Deserialize<IdeSettings>(json);
                Assert.NotNull(loaded);
                var restoredState = loaded!.EditorSession;
                Assert.Equal(state.SolutionPath, restoredState.SolutionPath);
                Assert.Equal(2, restoredState.Groups.Count);

                // 恢复会话：组、标签顺序、活动组/标签、预览与光标均还原
                var restored = new EditorTabsViewModel();
                try
                {
                    var count = restored.RestoreSession(restoredState);
                    Assert.Equal(3, count);
                    Assert.Equal(2, restored.Groups.Count);
                    Assert.Equal("组 1", restored.Groups[0].Title);
                    Assert.Equal("组 2", restored.Groups[1].Title);
                    Assert.Equal(new[] { "a.co", "c.co" }, restored.Groups[0].Tabs.Select(t => t.FileName).ToArray());
                    Assert.Equal(new[] { "b.co" }, restored.Groups[1].Tabs.Select(t => t.FileName).ToArray());

                    var ra = restored.Groups[0].Tabs[0];
                    var rc = restored.Groups[0].Tabs[1];
                    var rb = restored.Groups[1].Tabs[0];
                    Assert.False(ra.IsPreview);
                    Assert.Equal(5, ra.CursorLine);
                    Assert.Equal(2, ra.CursorColumn);
                    Assert.True(rc.IsPreview);
                    Assert.Equal(9, rc.CursorLine);
                    Assert.Equal(4, rc.CursorColumn);
                    Assert.False(rb.IsPreview);

                    Assert.Same(restored.Groups[0], restored.ActiveGroup);
                    Assert.Same(ra, restored.ActiveTab);
                    Assert.Same(rb, restored.Groups[1].ActiveTab);
                    Assert.Equal(new[] { ra, rc, rb }, restored.Tabs);
                }
                finally
                {
                    restored.DisposeSet();
                }

                // 缺失文件跳过：活动索引指向缺失项时回落到后续有效标签
                var withMissing = new EditorSessionState
                {
                    ActiveGroupId = "g1",
                    Groups = new List<EditorSessionGroup>
                    {
                        new()
                        {
                            Id = "g1",
                            Title = "自定义组",
                            ActiveTabIndex = 0,
                            Tabs = new List<EditorSessionTab>
                            {
                                new() { FilePath = ws.File("missing.co") },
                                new() { FilePath = ws.File("a.co"), CursorLine = 3, CursorColumn = 7 },
                                new() { FilePath = ws.File("b.co") },
                            },
                        },
                        new()
                        {
                            Id = "g2",
                            Title = "全缺失组",
                            Tabs = new List<EditorSessionTab>
                            {
                                new() { FilePath = ws.File("gone.co") },
                            },
                        },
                    },
                };

                var restored2 = new EditorTabsViewModel();
                try
                {
                    var count = restored2.RestoreSession(withMissing);
                    Assert.Equal(2, count);
                    Assert.Single(restored2.Groups);
                    Assert.Equal("自定义组", restored2.Groups[0].Title);
                    Assert.Equal(new[] { "a.co", "b.co" }, restored2.Groups[0].Tabs.Select(t => t.FileName).ToArray());
                    Assert.Equal("a.co", restored2.ActiveTab!.FileName);
                    Assert.Equal(3, restored2.ActiveTab.CursorLine);
                    Assert.Equal(7, restored2.ActiveTab.CursorColumn);
                    Assert.Same(restored2.Groups[0], restored2.ActiveGroup);
                }
                finally
                {
                    restored2.DisposeSet();
                }

                // 空会话 / 全缺失：返回 0 且保持单个空活动组
                var restored3 = new EditorTabsViewModel();
                try
                {
                    Assert.Equal(0, restored3.RestoreSession(new EditorSessionState()));
                    Assert.Single(restored3.Groups);
                    Assert.Null(restored3.ActiveTab);
                    Assert.True(new EditorSessionState().IsEmpty);

                    var allMissing = new EditorSessionState
                    {
                        Groups = new List<EditorSessionGroup>
                        {
                            new()
                            {
                                Tabs = new List<EditorSessionTab>
                                {
                                    new() { FilePath = ws.File("none.co") },
                                },
                            },
                        },
                    };
                    Assert.Equal(0, restored3.RestoreSession(allMissing));
                    Assert.Single(restored3.Groups);
                    Assert.Empty(restored3.Tabs);
                    Assert.Null(restored3.ActiveTab);
                }
                finally
                {
                    restored3.DisposeSet();
                }
            }
            finally
            {
                tabs.DisposeSet();
            }
        }

        private sealed class TempWorkspace : IDisposable
        {
            private readonly string _dir;

            public TempWorkspace(params string[] files)
            {
                _dir = Path.Combine(Path.GetTempPath(), "cocoa-r928-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(_dir);
                foreach (var file in files)
                    System.IO.File.WriteAllText(Path.Combine(_dir, file), $"// {file}\n");
            }

            public string File(string name) => Path.Combine(_dir, name);

            public void Dispose()
            {
                try { Directory.Delete(_dir, recursive: true); }
                catch { /* 临时目录清理失败忽略 */ }
            }
        }
    }
}
