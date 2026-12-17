using System.Collections;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Cocoa.IDE.Keybindings;
using Cocoa.IDE.Services;
using Cocoa.IDE.ViewModels;

namespace Cocoa.IDE;

// R9.27：可自定义键位绑定（设置持久化；动态重建 Window.KeyBindings，编辑器快捷键同步模型）。
public partial class MainWindow : Window
{
    private KeybindingModel _keybindingModel = null!;

    private void SetupKeybindings()
    {
        _keybindingModel = new KeybindingModel(KeybindingDefaults.CreateBuiltIns(), SettingsService.Current.Settings.Keybindings);
        KeybindingRuntime.Current = _keybindingModel;
        _keybindingModel.Changed += OnKeybindingsChanged;
        ApplyKeybindings();
    }

    private void OnKeybindingsChanged()
    {
        ApplyKeybindings();
        SaveKeybindings();
    }

    private void SaveKeybindings()
    {
        if (_keybindingModel == null) return;
        SettingsService.Current.Settings.Keybindings = _keybindingModel.ToState();
        SettingsService.Current.Save();
    }

    private void ApplyKeybindings()
    {
        KeyBindings.Clear();
        foreach (var entry in _keybindingModel.Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Gesture) || entry.Gesture.Contains(',')) continue;
            if (!KeybindingModel.TryParseGesture(entry.Gesture, out var key, out var modifiers)) continue;
            var command = ResolveKeybindingCommand(entry.Definition.CommandId);
            if (command == null) continue;
            KeyBindings.Add(new Avalonia.Input.KeyBinding
            {
                Gesture = new KeyGesture(key, modifiers),
                Command = command,
            });
        }
        Pane.Keybindings = _keybindingModel;
        SyncKeybindingMenu();
    }

    private readonly Dictionary<string, string> _menuHeaderBase = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>同步菜单中的快捷键提示（命令绑定菜单 + 编辑器 Click 菜单），跟随自定义键位变化。</summary>
    private void SyncKeybindingMenu()
    {
        var byCommand = new Dictionary<ICommand, string>();
        foreach (var entry in _keybindingModel.Entries)
        {
            var command = ResolveKeybindingCommand(entry.Definition.CommandId);
            if (command != null && !byCommand.ContainsKey(command))
                byCommand[command] = entry.Definition.CommandId;
        }

        if (MainMenu != null)
            SyncCommandMenuItems(MainMenu.Items, byCommand);

        SyncClickGestureItem(PeekDefinitionItem, "edit.peekdefinition", "查看定义 (Peek)");
        SyncClickGestureItem(FindReferencesItem, "edit.findreferences", "查找所有引用");
        SyncClickGestureItem(RenameSymbolItem, "edit.renamesymbol", "重命名符号…");
        SyncClickGestureItem(CommentSelectionItem, "edit.commentselection", "注释选中行");
        SyncClickGestureItem(UncommentSelectionItem, "edit.uncommentselection", "取消注释选中行");
        SyncClickGestureItem(FormatDocumentItem, "edit.formatdocument", "格式化文档");
    }

    private void SyncCommandMenuItems(IEnumerable? items, Dictionary<ICommand, string> byCommand)
    {
        if (items == null) return;
        foreach (var raw in items)
        {
            if (raw is not MenuItem item) continue;
            if (item.Command != null && byCommand.TryGetValue(item.Command, out var commandId))
            {
                var gesture = _keybindingModel.GetGesture(commandId) ?? "";
                item.InputGesture = KeybindingModel.TryParseGesture(gesture, out var key, out var modifiers)
                    ? new KeyGesture(key, modifiers)
                    : null;
            }
            SyncCommandMenuItems(item.Items as IEnumerable, byCommand);
        }
    }

    private void SyncClickGestureItem(MenuItem? item, string commandId, string baseHeader)
    {
        if (item == null) return;
        if (!_menuHeaderBase.TryGetValue(commandId, out var text))
        {
            text = baseHeader;
            _menuHeaderBase[commandId] = text;
        }

        var gesture = _keybindingModel.GetGesture(commandId) ?? "";
        if (KeybindingModel.TryParseGesture(gesture, out var key, out var modifiers))
        {
            item.InputGesture = new KeyGesture(key, modifiers);
            item.Header = text;
        }
        else
        {
            item.InputGesture = null;
            item.Header = gesture.Length > 0 ? $"{text} ({gesture.Replace(",", ", ")})" : text;
        }
    }

    private ICommand? ResolveKeybindingCommand(string commandId) => commandId switch
    {
        "file.newproject" => ViewModel.NewProjectCommand,
        "file.openfile" => ViewModel.OpenFileCommand,
        "file.opensolution" => ViewModel.OpenSolutionPickerCommand,
        "file.save" => ViewModel.SaveCommand,
        "file.saveall" => ViewModel.SaveAllCommand,
        "file.closetab" => ViewModel.CloseTabCommand,
        "edit.find" => ViewModel.FindCommand,
        "edit.findinfiles" => ViewModel.FindInFilesCommand,
        "edit.replaceinfiles" => ViewModel.ReplaceInFilesCommand,
        "edit.quickopen" => ViewModel.QuickOpenCommand,
        "edit.quickopen.alt" => ViewModel.QuickOpenCommand,
        "edit.gotoline" => ViewModel.GoToLineCommand,
        "nav.back" => ViewModel.NavigateBackCommand,
        "nav.forward" => ViewModel.NavigateForwardCommand,
        "edit.togglebookmark" => ViewModel.ToggleBookmarkCommand,
        "edit.nextbookmark" => ViewModel.NextBookmarkCommand,
        "edit.previousbookmark" => ViewModel.PreviousBookmarkCommand,
        "build.build" => ViewModel.BuildCommand,
        "build.run" => ViewModel.RunCommand,
        "debug.start" => ViewModel.DebugStartCommand,
        "debug.stepover" => ViewModel.DebugStepOverCommand,
        "debug.stepinto" => ViewModel.DebugStepIntoCommand,
        "debug.stepout" => ViewModel.DebugStepOutCommand,
        "debug.togglebreakpoint" => ViewModel.ToggleBreakpointCommand,
        "view.toggledesigner" => ViewModel.ToggleDesignerCommand,
        _ => null,
    };

    private async void OnKeybindingsCustomizeClick(object? sender, RoutedEventArgs e)
    {
        var dialog = new KeybindingDialog(_keybindingModel.ToState());
        var ok = await dialog.ShowDialog<bool?>(this);
        if (ok == true && dialog.ResultState != null)
        {
            _keybindingModel.ApplyState(dialog.ResultState);
            ViewModel.StatusBar.StatusText = "键盘快捷方式已更新";
        }
    }
}
