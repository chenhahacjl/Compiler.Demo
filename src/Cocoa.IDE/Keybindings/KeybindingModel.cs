using Avalonia.Input;

namespace Cocoa.IDE.Keybindings;

/// <summary>键位命令定义（由内置命令或扩展提供；不写入设置文件）。</summary>
public sealed record KeybindingDefinition(
    string CommandId,
    string DisplayName,
    string DefaultGesture,
    string Category);

/// <summary>单个命令的当前键位快照。</summary>
public sealed record KeybindingEntry(KeybindingDefinition Definition, string Gesture)
{
    public bool IsCustomized => !KeybindingModel.GestureEquals(Gesture, Definition.DefaultGesture);
}

/// <summary>写入 settings.json 的键位覆盖（命令 id → 规范化快捷键；空字符串表示禁用）。</summary>
public sealed class KeybindingState
{
    public Dictionary<string, string> Bindings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>当前生效键位模型（供浮窗等读取）。</summary>
public static class KeybindingRuntime
{
    public static KeybindingModel? Current { get; set; }
}

/// <summary>
/// R9.27：可自定义键位模型（纯逻辑，便于单元测试）。
/// 内置默认键位；支持修改/禁用/恢复默认/全部重置、规范化、冲突检测、和弦键（Ctrl+K,C）与 JSON 往返。
/// </summary>
public sealed class KeybindingModel
{
    private readonly List<KeybindingDefinition> _definitions = new();
    private readonly Dictionary<string, KeybindingDefinition> _lookup = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _gestures = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>任意键位变化；宿主据此刷新 Window.KeyBindings 并保存设置。</summary>
    public event Action? Changed;

    public KeybindingModel(IEnumerable<KeybindingDefinition> definitions, KeybindingState? saved = null)
    {
        ArgumentNullException.ThrowIfNull(definitions);

        foreach (var definition in definitions)
        {
            if (definition == null || string.IsNullOrWhiteSpace(definition.CommandId)) continue;
            var commandId = definition.CommandId.Trim();
            if (_lookup.ContainsKey(commandId)) continue;

            var defaultGesture = TryNormalizeGesture(definition.DefaultGesture, out var normalized) && normalized.Length > 0
                ? normalized
                : "";
            var normalizedDefinition = definition with
            {
                CommandId = commandId,
                DisplayName = string.IsNullOrWhiteSpace(definition.DisplayName) ? commandId : definition.DisplayName.Trim(),
                Category = string.IsNullOrWhiteSpace(definition.Category) ? "其他" : definition.Category.Trim(),
                DefaultGesture = defaultGesture,
            };
            _definitions.Add(normalizedDefinition);
            _lookup[commandId] = normalizedDefinition;
            _gestures[commandId] = defaultGesture;
        }

        ApplySaved(saved);
    }

    /// <summary>全部命令及当前键位（按定义顺序）。</summary>
    public IReadOnlyList<KeybindingEntry> Entries =>
        _definitions.Select(d => new KeybindingEntry(d, _gestures[d.CommandId])).ToList();

    public KeybindingEntry? TryGet(string? commandId)
    {
        if (string.IsNullOrWhiteSpace(commandId)) return null;
        var key = commandId.Trim();
        return _lookup.TryGetValue(key, out var definition)
            ? new KeybindingEntry(definition, _gestures[definition.CommandId])
            : null;
    }

    public string? GetGesture(string? commandId) => TryGet(commandId)?.Gesture;

    public KeybindingDefinition? FindConflict(string? commandId, string? gesture)
    {
        if (!TryNormalizeGesture(gesture, out var normalized) || normalized.Length == 0)
            return null;

        foreach (var definition in _definitions)
        {
            if (commandId != null &&
                string.Equals(definition.CommandId, commandId.Trim(), StringComparison.OrdinalIgnoreCase))
                continue;
            if (GestureEquals(_gestures[definition.CommandId], normalized))
                return definition;
        }
        return null;
    }

    /// <summary>
    /// 设置某命令快捷键（规范化后保存）。格式无效或与其它命令冲突时返回 false 并通过 error 说明原因；
    /// 值未变化时返回 false 且 error 为 null。
    /// </summary>
    public bool TrySetGesture(string? commandId, string? gesture, out string? error)
    {
        error = null;
        var entry = TryGet(commandId);
        if (entry == null)
        {
            error = "未知的快捷键命令。";
            return false;
        }

        if (!TryNormalizeGesture(gesture, out var normalized))
        {
            error = "快捷键格式无效；示例：Ctrl+Shift+N，和弦键如 Ctrl+K,C。";
            return false;
        }

        if (normalized.Length > 0)
        {
            var conflict = FindConflict(entry.Definition.CommandId, normalized);
            if (conflict != null)
            {
                error = $"快捷键已被“{conflict.DisplayName}”占用。";
                return false;
            }
        }

        if (GestureEquals(entry.Gesture, normalized))
            return false;

        _gestures[entry.Definition.CommandId] = normalized;
        Changed?.Invoke();
        return true;
    }

    public bool SetGesture(string? commandId, string? gesture) => TrySetGesture(commandId, gesture, out _);

    /// <summary>恢复单个命令默认键位；已为默认时返回 false 且不触发事件。</summary>
    public bool Reset(string? commandId)
    {
        var entry = TryGet(commandId);
        if (entry == null) return false;
        if (GestureEquals(entry.Gesture, entry.Definition.DefaultGesture)) return false;
        _gestures[entry.Definition.CommandId] = entry.Definition.DefaultGesture;
        Changed?.Invoke();
        return true;
    }

    /// <summary>恢复全部命令默认键位；有变化时触发事件。</summary>
    public bool ResetAll()
    {
        var changed = false;
        foreach (var definition in _definitions)
        {
            if (GestureEquals(_gestures[definition.CommandId], definition.DefaultGesture)) continue;
            _gestures[definition.CommandId] = definition.DefaultGesture;
            changed = true;
        }
        if (changed)
            Changed?.Invoke();
        return changed;
    }

    /// <summary>用保存快照替换当前覆盖并触发事件（用于自定义对话框“确定”后应用）。</summary>
    public void ApplyState(KeybindingState? state)
    {
        ApplySaved(state);
        Changed?.Invoke();
    }

    /// <summary>只保存与默认值不同的覆盖（含空字符串禁用）。</summary>
    public KeybindingState ToState()
    {
        var state = new KeybindingState();
        foreach (var definition in _definitions)
        {
            var gesture = _gestures[definition.CommandId];
            if (!GestureEquals(gesture, definition.DefaultGesture))
                state.Bindings[definition.CommandId] = gesture;
        }
        return state;
    }

    private void ApplySaved(KeybindingState? state)
    {
        foreach (var definition in _definitions)
            _gestures[definition.CommandId] = definition.DefaultGesture;

        if (state?.Bindings == null) return;
        foreach (var pair in state.Bindings)
        {
            if (string.IsNullOrWhiteSpace(pair.Key)) continue;
            var commandId = pair.Key.Trim();
            if (!_lookup.ContainsKey(commandId)) continue;
            if (!TryNormalizeGesture(pair.Value, out var normalized)) continue;
            _gestures[commandId] = normalized;
        }
    }

    public static bool GestureEquals(string? left, string? right)
        => string.Equals(left ?? "", right ?? "", StringComparison.OrdinalIgnoreCase);

    public static bool IsModifierKey(Key key)
    {
        var name = key.ToString();
        return name is "LeftCtrl" or "RightCtrl" or "LeftShift" or "RightShift"
            or "LeftAlt" or "RightAlt" or "LWin" or "RWin"
            or "LeftWindows" or "RightWindows" or "None";
    }

    /// <summary>把按键事件转为规范化字符串（如 Ctrl+Shift+N、F5、Ctrl+K）；修饰键或未知键返回空串。</summary>
    public static string FormatGesture(Key key, KeyModifiers modifiers)
    {
        if (key == default || IsModifierKey(key)) return "";
        var name = key.ToString();
        if (string.IsNullOrWhiteSpace(name)) return "";

        var parts = new List<string>(4);
        if ((modifiers & KeyModifiers.Control) != 0) parts.Add("Ctrl");
        if ((modifiers & KeyModifiers.Shift) != 0) parts.Add("Shift");
        if ((modifiers & KeyModifiers.Alt) != 0) parts.Add("Alt");
        parts.Add(name);
        return string.Join("+", parts);
    }

    /// <summary>容错规范化快捷键字符串：支持单组合键与两段和弦（Ctrl+K,C）；空文本表示禁用。</summary>
    public static bool TryNormalizeGesture(string? text, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(text)) return true;

        var steps = text.Split(',');
        if (steps.Length == 0 || steps.Length > 2) return false;
        var normalizedSteps = new List<string>(steps.Length);
        foreach (var step in steps)
        {
            if (!TryNormalizeStep(step, out var normalizedStep)) return false;
            normalizedSteps.Add(normalizedStep);
        }
        normalized = string.Join(",", normalizedSteps);
        return true;
    }

    /// <summary>解析单段组合键（用于 Avalonia Window.KeyBindings；和弦键返回 false）。</summary>
    public static bool TryParseGesture(string? gesture, out Key key, out KeyModifiers modifiers)
    {
        key = default;
        modifiers = KeyModifiers.None;
        if (string.IsNullOrWhiteSpace(gesture) || gesture.Contains(',')) return false;
        return TryParseStep(gesture, out key, out modifiers, out _);
    }

    private static bool TryNormalizeStep(string rawStep, out string normalized)
    {
        normalized = "";
        if (!TryParseStep(rawStep, out var key, out var modifiers, out var canonicalKey)) return false;
        var parts = new List<string>(4);
        if ((modifiers & KeyModifiers.Control) != 0) parts.Add("Ctrl");
        if ((modifiers & KeyModifiers.Shift) != 0) parts.Add("Shift");
        if ((modifiers & KeyModifiers.Alt) != 0) parts.Add("Alt");
        parts.Add(canonicalKey);
        normalized = string.Join("+", parts);
        return true;
    }

    private static bool TryParseStep(string rawStep, out Key key, out KeyModifiers modifiers, out string canonicalKey)
    {
        key = default;
        modifiers = KeyModifiers.None;
        canonicalKey = "";
        if (string.IsNullOrWhiteSpace(rawStep)) return false;

        var tokens = rawStep.Split('+');
        if (tokens.Length == 0) return false;
        for (var i = 0; i < tokens.Length - 1; i++)
        {
            var token = tokens[i].Trim();
            if (token.Length == 0) return false;
            if (token.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("Control", StringComparison.OrdinalIgnoreCase))
                modifiers |= KeyModifiers.Control;
            else if (token.Equals("Shift", StringComparison.OrdinalIgnoreCase))
                modifiers |= KeyModifiers.Shift;
            else if (token.Equals("Alt", StringComparison.OrdinalIgnoreCase))
                modifiers |= KeyModifiers.Alt;
            else
                return false;
        }

        var keyToken = tokens[^1].Trim();
        if (keyToken.Length == 0 || int.TryParse(keyToken, out _)) return false;
        if (KeyAliases.TryGetValue(keyToken, out var alias))
            keyToken = alias;
        if (!Enum.TryParse<Key>(keyToken, ignoreCase: true, out var parsedKey)) return false;
        if (!Enum.IsDefined(parsedKey) || parsedKey == default || IsModifierKey(parsedKey)) return false;

        key = parsedKey;
        canonicalKey = parsedKey.ToString();
        return true;
    }

    private static readonly Dictionary<string, string> KeyAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Esc"] = "Escape",
        ["Return"] = "Enter",
        ["Del"] = "Delete",
        ["Ins"] = "Insert",
        ["PgUp"] = "PageUp",
        ["PgDn"] = "PageDown",
        ["Spacebar"] = "Space",
    };
}
