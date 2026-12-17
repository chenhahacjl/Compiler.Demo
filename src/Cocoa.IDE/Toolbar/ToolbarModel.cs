using System.Text.Json.Serialization;

namespace Cocoa.IDE.Toolbar;

/// <summary>工具栏项渲染类型（内置图标按钮、文字按钮、生成配置下拉与外部工具）。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ToolbarItemKind
{
    Button,
    Text,
    BuildConfiguration,
    CustomTool,
}

/// <summary>工具栏项定义（由内置项或扩展注册提供；不写入设置文件）。</summary>
public sealed record ToolbarItemDefinition(
    string Id,
    string Title,
    ToolbarItemKind Kind,
    string Group,
    string Tooltip = "",
    string? IconKey = null,
    string? CommandId = null,
    int DefaultOrder = 0,
    bool DefaultVisible = true);

/// <summary>用户添加的外部工具命令（点击工具栏按钮启动可执行文件/命令）。</summary>
public sealed class ToolbarCustomCommand
{
    public string Id { get; set; } = "";

    public string Title { get; set; } = "";

    public string Command { get; set; } = "";

    public string Arguments { get; set; } = "";

    public string WorkingDirectory { get; set; } = "";

    public string Tooltip { get; set; } = "";
}

/// <summary>单个工具栏项的持久化状态（显隐与排序）。</summary>
public sealed class ToolbarItemState
{
    public string Id { get; set; } = "";

    public bool Visible { get; set; } = true;

    public int Order { get; set; }
}

/// <summary>写入 settings.json 的工具栏快照（项状态 + 自定义外部工具）。</summary>
public sealed class ToolbarState
{
    public List<ToolbarItemState> Items { get; set; } = new();

    public List<ToolbarCustomCommand> CustomCommands { get; set; } = new();
}

/// <summary>工具栏模型快照的一条记录（定义 + 当前显隐/顺序 + 外部工具定义）。</summary>
public sealed record ToolbarEntry(
    ToolbarItemDefinition Definition,
    bool Visible,
    int Order,
    ToolbarCustomCommand? CustomCommand);

/// <summary>
/// R9.26：可扩展 IDE 工具栏模型（纯逻辑，便于单元测试）。
/// 内置/扩展定义按 DefaultOrder 稳定排序，用户可显隐、上移/下移、重置并持久化；
/// 支持运行期 <see cref="RegisterItem"/> 注册扩展项，以及增删改外部工具命令（随设置保存）。
/// </summary>
public sealed class ToolbarModel
{
    public const string CustomGroup = "自定义工具";
    private const int CustomDefaultOrderBase = 1000;

    private readonly List<ToolbarItemDefinition> _baseDefinitions = new();
    private readonly List<ToolbarCustomCommand> _customCommands = new();
    private readonly List<string> _definitionOrder = new();
    private readonly Dictionary<string, ToolbarItemDefinition> _definitionLookup = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ToolbarCustomCommand> _customLookup = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ToolbarItemState> _states = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ToolbarItemState> _pendingStates = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>任意显隐/排序/重置/注册/外部工具变化；宿主据此重建工具栏并保存设置。</summary>
    public event Action? Changed;

    public ToolbarModel(IEnumerable<ToolbarItemDefinition> definitions, ToolbarState? saved = null)
    {
        ArgumentNullException.ThrowIfNull(definitions);

        foreach (var definition in definitions)
        {
            var normalized = NormalizeDefinition(definition);
            if (normalized == null) continue;
            if (_baseDefinitions.Any(d => string.Equals(d.Id, normalized.Id, StringComparison.OrdinalIgnoreCase)))
                continue;
            _baseDefinitions.Add(normalized);
        }

        LoadState(saved);
    }

    /// <summary>基础定义（内置项 + 运行期注册的扩展项，不含外部工具）；自定义对话框用它构建工作副本。</summary>
    public IReadOnlyList<ToolbarItemDefinition> BaseDefinitions => _baseDefinitions.ToList();

    /// <summary>外部工具定义副本（按添加/加载顺序）。</summary>
    public IReadOnlyList<ToolbarCustomCommand> CustomCommands => _customCommands.Select(CloneCustom).ToList();

    /// <summary>全部工具栏项（含隐藏项），按 Order 升序，相同 Order 保持定义顺序。</summary>
    public IReadOnlyList<ToolbarEntry> Entries => BuildEntries(visibleOnly: false);

    /// <summary>当前可见的工具栏项（按 Order 升序）。</summary>
    public IReadOnlyList<ToolbarEntry> VisibleEntries => BuildEntries(visibleOnly: true);

    public ToolbarEntry? TryGet(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var key = id.Trim();
        if (!_states.TryGetValue(key, out var state)) return null;
        var definition = _definitionLookup[key];
        _customLookup.TryGetValue(key, out var custom);
        return new ToolbarEntry(definition, state.Visible, state.Order, custom != null ? CloneCustom(custom) : null);
    }

    public bool IsVisible(string id) => TryGet(id)?.Visible == true;

    public ToolbarCustomCommand? TryGetCustomCommand(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return _customLookup.TryGetValue(id.Trim(), out var custom) ? CloneCustom(custom) : null;
    }

    /// <summary>显示或隐藏工具栏项；状态未变化时不触发事件。</summary>
    public bool SetVisible(string? id, bool visible)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        if (!_states.TryGetValue(id.Trim(), out var state) || state.Visible == visible) return false;
        state.Visible = visible;
        Notify();
        return true;
    }

    public bool Toggle(string? id)
    {
        var entry = TryGet(id);
        return entry != null && SetVisible(entry.Definition.Id, !entry.Visible);
    }

    /// <summary>将工具栏项移动指定偏移位置（负数上移/正数下移），越界钳制到两端。</summary>
    public bool Move(string? id, int delta)
    {
        if (delta == 0 || string.IsNullOrWhiteSpace(id)) return false;
        var ordered = OrderedStates();
        var current = ordered.FindIndex(s => string.Equals(s.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
        if (current < 0) return false;
        var target = Math.Clamp(current + delta, 0, ordered.Count - 1);
        if (target == current) return false;
        return ReorderCore(id, target);
    }

    /// <summary>将工具栏项移动到指定索引（0 为最前），重新编号全部项。</summary>
    public bool Reorder(string? id, int newIndex)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        var ordered = OrderedStates();
        var current = ordered.FindIndex(s => string.Equals(s.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
        if (current < 0) return false;
        var target = Math.Clamp(newIndex, 0, ordered.Count - 1);
        if (target == current) return false;
        return ReorderCore(id, target);
    }

    private bool ReorderCore(string id, int target)
    {
        var ordered = OrderedStates();
        var current = ordered.FindIndex(s => string.Equals(s.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
        if (current < 0) return false;
        var moved = ordered[current];
        ordered.RemoveAt(current);
        ordered.Insert(target, moved);
        for (var i = 0; i < ordered.Count; i++)
            ordered[i].Order = i;
        Notify();
        return true;
    }

    /// <summary>恢复全部工具栏项默认显隐/顺序（外部工具定义保留，并在末尾恢复默认可用状态）。</summary>
    public void Reset()
    {
        _pendingStates.Clear();
        foreach (var id in _definitionOrder)
        {
            var definition = _definitionLookup[id];
            var state = _states[id];
            state.Visible = definition.DefaultVisible;
            state.Order = definition.DefaultOrder;
        }
        Notify();
    }

    /// <summary>重新应用一份设置快照（基定义与已注册扩展保留，外部工具按快照重建）。</summary>
    public void ApplyState(ToolbarState? state)
    {
        LoadState(state);
        Notify();
    }

    public ToolbarState ToState()
    {
        var items = Entries.Select(e => new ToolbarItemState
        {
            Id = e.Definition.Id,
            Visible = e.Visible,
            Order = e.Order,
        }).ToList();

        // 尚未注册的扩展项状态保留在快照中，扩展下次注册时可恢复用户上次的显隐/顺序。
        foreach (var pending in _pendingStates.Values.OrderBy(s => s.Order))
        {
            items.Add(new ToolbarItemState
            {
                Id = pending.Id,
                Visible = pending.Visible,
                Order = pending.Order,
            });
        }

        return new ToolbarState
        {
            Items = items,
            CustomCommands = _customCommands.Select(CloneCustom).ToList(),
        };
    }

    /// <summary>运行期注册扩展工具栏项（重复 id 或空 id 返回 false）；若保存状态中有该 id 则恢复其显隐/顺序。</summary>
    public bool RegisterItem(ToolbarItemDefinition definition)
    {
        var normalized = NormalizeDefinition(definition);
        if (normalized == null) return false;
        if (_definitionLookup.ContainsKey(normalized.Id) || _states.ContainsKey(normalized.Id))
            return false;

        _baseDefinitions.Add(normalized);
        _definitionOrder.Add(normalized.Id);
        _definitionLookup[normalized.Id] = normalized;
        ToolbarItemState state;
        if (_pendingStates.Remove(normalized.Id, out var pending))
        {
            state = new ToolbarItemState
            {
                Id = normalized.Id,
                Visible = pending.Visible,
                Order = pending.Order,
            };
        }
        else
        {
            state = new ToolbarItemState
            {
                Id = normalized.Id,
                Visible = normalized.DefaultVisible,
                Order = normalized.DefaultOrder,
            };
        }
        _states[normalized.Id] = state;
        Notify();
        return true;
    }

    /// <summary>移除运行期注册的扩展项（外部工具需通过 <see cref="RemoveCustomCommand"/> 删除）。</summary>
    public bool UnregisterItem(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        var key = id.Trim();
        if (_customLookup.ContainsKey(key)) return false;
        if (!_baseDefinitions.Any(d => string.Equals(d.Id, key, StringComparison.OrdinalIgnoreCase)))
            return false;

        _baseDefinitions.RemoveAll(d => string.Equals(d.Id, key, StringComparison.OrdinalIgnoreCase));
        _definitionOrder.RemoveAll(x => string.Equals(x, key, StringComparison.OrdinalIgnoreCase));
        _definitionLookup.Remove(key);
        _states.Remove(key);
        Notify();
        return true;
    }

    /// <summary>
    /// 新增或更新外部工具命令。Id 为空时自动生成 custom-N；
    /// 成功返回实际 id，失败返回 null 并通过 error 给出中文原因。
    /// </summary>
    public string? UpsertCustomCommand(ToolbarCustomCommand? command, out string? error)
    {
        error = null;
        if (command == null)
        {
            error = "工具定义为空。";
            return null;
        }

        var title = (command.Title ?? "").Trim();
        if (title.Length == 0)
        {
            error = "请输入工具标题。";
            return null;
        }
        var executable = (command.Command ?? "").Trim();
        if (executable.Length == 0)
        {
            error = "请输入可执行文件或命令。";
            return null;
        }

        var id = (command.Id ?? "").Trim();
        var arguments = (command.Arguments ?? "").Trim();
        var workingDirectory = (command.WorkingDirectory ?? "").Trim();
        var tooltip = (command.Tooltip ?? "").Trim();

        if (id.Length > 0 && _customLookup.TryGetValue(id, out var existing))
        {
            var updated = new ToolbarCustomCommand
            {
                Id = existing.Id,
                Title = title,
                Command = executable,
                Arguments = arguments,
                WorkingDirectory = workingDirectory,
                Tooltip = tooltip,
            };
            var index = _customCommands.FindIndex(c => string.Equals(c.Id, existing.Id, StringComparison.OrdinalIgnoreCase));
            if (index >= 0) _customCommands[index] = updated;
            _customLookup[existing.Id] = updated;

            var oldDefinition = _definitionLookup[existing.Id];
            _definitionLookup[existing.Id] = oldDefinition with
            {
                Title = updated.Title,
                Tooltip = string.IsNullOrWhiteSpace(updated.Tooltip) ? $"外部工具：{updated.Title}" : updated.Tooltip,
            };
            Notify();
            return existing.Id;
        }

        if (id.Length == 0)
            id = GenerateCustomId();
        else if (_definitionLookup.ContainsKey(id) || _pendingStates.ContainsKey(id))
        {
            error = $"工具栏项 id “{id}” 已被占用。";
            return null;
        }

        var created = new ToolbarCustomCommand
        {
            Id = id,
            Title = title,
            Command = executable,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            Tooltip = tooltip,
        };
        AddCustomEntry(created, CustomDefaultOrderBase + _customCommands.Count);
        _states[created.Id].Order = NextOrder();
        Notify();
        return created.Id;
    }

    public bool RemoveCustomCommand(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        var key = id.Trim();
        if (!_customLookup.TryGetValue(key, out var existing)) return false;

        _customLookup.Remove(existing.Id);
        _customCommands.RemoveAll(c => string.Equals(c.Id, existing.Id, StringComparison.OrdinalIgnoreCase));
        _definitionLookup.Remove(existing.Id);
        _definitionOrder.RemoveAll(x => string.Equals(x, existing.Id, StringComparison.OrdinalIgnoreCase));
        _states.Remove(existing.Id);
        Notify();
        return true;
    }

    private void LoadState(ToolbarState? saved)
    {
        _definitionOrder.Clear();
        _definitionLookup.Clear();
        _customCommands.Clear();
        _customLookup.Clear();
        _states.Clear();
        _pendingStates.Clear();

        foreach (var definition in _baseDefinitions)
            AddBaseEntry(definition);

        if (saved?.CustomCommands != null)
        {
            foreach (var raw in saved.CustomCommands)
            {
                var custom = NormalizeCustom(raw);
                if (custom == null) continue;
                if (_states.ContainsKey(custom.Id)) continue;
                AddCustomEntry(custom, CustomDefaultOrderBase + _customCommands.Count);
            }
        }

        if (saved?.Items != null)
        {
            foreach (var entry in saved.Items)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.Id)) continue;
                var key = entry.Id.Trim();
                if (_states.TryGetValue(key, out var state))
                {
                    state.Visible = entry.Visible;
                    state.Order = entry.Order;
                }
                else
                {
                    _pendingStates[key] = new ToolbarItemState
                    {
                        Id = key,
                        Visible = entry.Visible,
                        Order = entry.Order,
                    };
                }
            }
        }
    }

    private void AddBaseEntry(ToolbarItemDefinition definition)
    {
        _definitionOrder.Add(definition.Id);
        _definitionLookup[definition.Id] = definition;
        _states[definition.Id] = new ToolbarItemState
        {
            Id = definition.Id,
            Visible = definition.DefaultVisible,
            Order = definition.DefaultOrder,
        };
    }

    private void AddCustomEntry(ToolbarCustomCommand custom, int defaultOrder)
    {
        var definition = new ToolbarItemDefinition(
            custom.Id,
            custom.Title,
            ToolbarItemKind.CustomTool,
            CustomGroup,
            string.IsNullOrWhiteSpace(custom.Tooltip) ? $"外部工具：{custom.Title}" : custom.Tooltip,
            IconKey: "Tool",
            CommandId: null,
            DefaultOrder: defaultOrder,
            DefaultVisible: true);

        _definitionOrder.Add(definition.Id);
        _definitionLookup[definition.Id] = definition;
        _customCommands.Add(custom);
        _customLookup[definition.Id] = custom;
        _states[definition.Id] = new ToolbarItemState
        {
            Id = definition.Id,
            Visible = definition.DefaultVisible,
            Order = defaultOrder,
        };
    }

    private List<ToolbarEntry> BuildEntries(bool visibleOnly)
    {
        var entries = new List<ToolbarEntry>(_definitionOrder.Count);
        foreach (var state in OrderedStates())
        {
            if (visibleOnly && !state.Visible) continue;
            var definition = _definitionLookup[state.Id];
            _customLookup.TryGetValue(state.Id, out var custom);
            entries.Add(new ToolbarEntry(definition, state.Visible, state.Order, custom != null ? CloneCustom(custom) : null));
        }
        return entries;
    }

    private List<ToolbarItemState> OrderedStates()
    {
        var position = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < _definitionOrder.Count; i++)
            position[_definitionOrder[i]] = i;

        return _states.Values
            .OrderBy(s => s.Order)
            .ThenBy(s => position.TryGetValue(s.Id, out var index) ? index : int.MaxValue)
            .ToList();
    }

    private int NextOrder() => _states.Count == 0 ? 0 : _states.Values.Max(s => s.Order) + 1;

    private string GenerateCustomId()
    {
        for (var n = 1; ; n++)
        {
            var id = "custom-" + n;
            if (!_states.ContainsKey(id) && !_pendingStates.ContainsKey(id))
                return id;
        }
    }

    private static ToolbarItemDefinition? NormalizeDefinition(ToolbarItemDefinition? definition)
    {
        if (definition == null || string.IsNullOrWhiteSpace(definition.Id)) return null;
        var id = definition.Id.Trim();
        var title = string.IsNullOrWhiteSpace(definition.Title) ? id : definition.Title.Trim();
        var group = string.IsNullOrWhiteSpace(definition.Group) ? "其他" : definition.Group.Trim();
        var tooltip = string.IsNullOrWhiteSpace(definition.Tooltip) ? title : definition.Tooltip.Trim();
        var commandId = string.IsNullOrWhiteSpace(definition.CommandId) ? null : definition.CommandId.Trim();
        var iconKey = string.IsNullOrWhiteSpace(definition.IconKey) ? null : definition.IconKey.Trim();
        return definition with
        {
            Id = id,
            Title = title,
            Group = group,
            Tooltip = tooltip,
            CommandId = commandId,
            IconKey = iconKey,
        };
    }

    private static ToolbarCustomCommand? NormalizeCustom(ToolbarCustomCommand? raw)
    {
        if (raw == null) return null;
        var id = (raw.Id ?? "").Trim();
        var title = (raw.Title ?? "").Trim();
        var command = (raw.Command ?? "").Trim();
        if (id.Length == 0 || title.Length == 0 || command.Length == 0) return null;
        return new ToolbarCustomCommand
        {
            Id = id,
            Title = title,
            Command = command,
            Arguments = (raw.Arguments ?? "").Trim(),
            WorkingDirectory = (raw.WorkingDirectory ?? "").Trim(),
            Tooltip = (raw.Tooltip ?? "").Trim(),
        };
    }

    private static ToolbarCustomCommand CloneCustom(ToolbarCustomCommand source) => new()
    {
        Id = source.Id,
        Title = source.Title,
        Command = source.Command,
        Arguments = source.Arguments,
        WorkingDirectory = source.WorkingDirectory,
        Tooltip = source.Tooltip,
    };

    private void Notify() => Changed?.Invoke();
}
