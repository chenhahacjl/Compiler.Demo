using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cocoa.IDE.Docking;

/// <summary>工具窗口停靠区域（中央文档区固定不可停靠）。</summary>
[JsonConverter(typeof(DockSideJsonConverter))]
public enum DockSide
{
    Left,
    Top,
    Right,
    Bottom,
}

/// <summary>
/// 容错枚举转换器：合法值按字符串（不区分大小写）读写；未知/非法值返回未定义枚举，
/// 由 <see cref="DockLayout"/> 合并设置时忽略并保留默认所在侧，避免手改设置文件导致整个设置回退。
/// </summary>
public sealed class DockSideJsonConverter : JsonConverter<DockSide>
{
    public override DockSide Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var text = reader.GetString()?.Trim();
            if (!string.IsNullOrEmpty(text) && !int.TryParse(text, out _) &&
                Enum.TryParse<DockSide>(text, ignoreCase: true, out var side) &&
                Enum.IsDefined(side))
            {
                return side;
            }
            return (DockSide)(-1);
        }

        reader.Skip();
        return (DockSide)(-1);
    }

    public override void Write(Utf8JsonWriter writer, DockSide value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToString());
}

/// <summary>工具窗口默认定义（注册时由宿主提供，不写入设置文件）。</summary>
public sealed record DockItemDefinition(
    string Id,
    string Title,
    DockSide DefaultSide,
    int DefaultOrder,
    bool DefaultVisible = true,
    bool DefaultActive = false);

/// <summary>单个工具窗口的持久化布局状态。</summary>
public sealed class DockItemState
{
    public string Id { get; set; } = "";

    public string Title { get; set; } = "";

    public DockSide Side { get; set; } = DockSide.Left;

    public bool Visible { get; set; } = true;

    public int Order { get; set; }

    public bool IsActive { get; set; }
}

/// <summary>写入 settings.json 的停靠布局快照。</summary>
public sealed class DockLayoutState
{
    public List<DockItemState> Items { get; set; } = new();

    public double LeftWidth { get; set; } = DockLayout.DefaultLeftWidth;

    public double TopHeight { get; set; } = DockLayout.DefaultTopHeight;

    public double RightWidth { get; set; } = DockLayout.DefaultRightWidth;

    public double BottomHeight { get; set; } = DockLayout.DefaultBottomHeight;
}

/// <summary>
/// IDE 自研停靠布局模型（纯逻辑，便于单元测试）：工具窗口可停靠到左/上/右/下四侧，
/// 每侧按 Order 形成页签组并维护唯一活动页签；中央文档区不参与停靠。
/// 支持显隐、移动、关闭、分组激活、尺寸变化、重置与设置快照往返。
/// </summary>
public sealed class DockLayout
{
    public const double DefaultLeftWidth = 280;
    public const double DefaultRightWidth = 300;
    public const double DefaultTopHeight = 160;
    public const double DefaultBottomHeight = 180;
    public const double MinHorizontal = 140;
    public const double MaxHorizontal = 600;
    public const double MinVertical = 100;
    public const double MaxVertical = 480;

    private readonly List<DockItemState> _items = new();
    private readonly List<DockItemState> _defaults = new();
    private readonly Dictionary<string, DockItemState> _lookup = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>任意状态变化（显隐/激活/停靠/尺寸/重置）；宿主据此重绘并同步菜单。</summary>
    public event Action? Changed;

    public DockLayout(IEnumerable<DockItemDefinition> definitions, DockLayoutState? saved = null)
    {
        ArgumentNullException.ThrowIfNull(definitions);

        foreach (var def in definitions)
        {
            if (def == null || string.IsNullOrWhiteSpace(def.Id) || _lookup.ContainsKey(def.Id))
                continue;

            var side = Enum.IsDefined(def.DefaultSide) ? def.DefaultSide : DockSide.Left;
            var state = new DockItemState
            {
                Id = def.Id,
                Title = string.IsNullOrWhiteSpace(def.Title) ? def.Id : def.Title,
                Side = side,
                Visible = def.DefaultVisible,
                Order = def.DefaultOrder,
                IsActive = def.DefaultActive,
            };
            _defaults.Add(Clone(state));
            _items.Add(state);
            _lookup[state.Id] = state;
        }

        LeftWidth = DefaultLeftWidth;
        TopHeight = DefaultTopHeight;
        RightWidth = DefaultRightWidth;
        BottomHeight = DefaultBottomHeight;
        ApplySaved(saved);
        EnsureActiveCore();
    }

    public IReadOnlyList<DockItemState> Items => _items;

    public double LeftWidth { get; private set; }

    public double TopHeight { get; private set; }

    public double RightWidth { get; private set; }

    public double BottomHeight { get; private set; }

    public DockItemState? TryGet(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return _lookup.TryGetValue(id, out var item) ? item : null;
    }

    public bool IsVisible(string id) => TryGet(id)?.Visible == true;

    /// <summary>某一侧当前可见的工具窗口（按 Order 升序，Order 相同保持注册顺序）。</summary>
    public IReadOnlyList<DockItemState> ItemsOn(DockSide side)
        => OrderedOn(side).Where(i => i.Visible).ToList();

    /// <summary>某一侧当前活动页签；该侧无可见窗口时为 null。</summary>
    public DockItemState? ActiveItem(DockSide side)
    {
        var visible = ItemsOn(side);
        return visible.FirstOrDefault(i => i.IsActive) ?? visible.FirstOrDefault();
    }

    /// <summary>显示工具窗口（默认同时激活为该侧当前页签）。</summary>
    public bool Show(string id, bool activate = true)
    {
        var item = TryGet(id);
        if (item == null) return false;

        var changed = !item.Visible;
        item.Visible = true;
        if (activate && !item.IsActive)
        {
            foreach (var other in _items)
            {
                if (other.Side == item.Side)
                    other.IsActive = false;
            }
            item.IsActive = true;
            changed = true;
        }

        EnsureActiveCore();
        if (changed)
            Notify();
        return changed;
    }

    /// <summary>隐藏/关闭工具窗口；若它是活动页签则自动激活同侧下一个可见窗口。</summary>
    public bool Hide(string id)
    {
        var item = TryGet(id);
        if (item == null || !item.Visible) return false;

        item.Visible = false;
        item.IsActive = false;
        EnsureActiveCore();
        Notify();
        return true;
    }

    public bool Toggle(string id) => IsVisible(id) ? Hide(id) : Show(id);

    public bool SetVisible(string id, bool visible) => visible ? Show(id) : Hide(id);

    /// <summary>激活为所在侧的当前页签；隐藏的窗口会被重新显示。</summary>
    public bool Activate(string id)
    {
        var item = TryGet(id);
        if (item == null) return false;

        var changed = false;
        if (!item.Visible)
        {
            item.Visible = true;
            changed = true;
        }

        if (!item.IsActive || OrderedOn(item.Side).Any(i => i.Visible && i.IsActive && !ReferenceEquals(i, item)))
        {
            foreach (var other in _items)
            {
                if (other.Side == item.Side)
                    other.IsActive = false;
            }
            item.IsActive = true;
            changed = true;
        }

        EnsureActiveCore();
        if (changed)
            Notify();
        return true;
    }

    /// <summary>
    /// 将工具窗口停靠到指定侧（默认追加到该侧末尾），并激活为该侧当前页签。
    /// <paramref name="index"/> 为目标侧（不含自身）排序列表中的插入位置；-1 表示末尾。
    /// </summary>
    public bool Dock(string id, DockSide side, int index = -1)
    {
        var item = TryGet(id);
        if (item == null || !Enum.IsDefined(side)) return false;

        var oldSide = item.Side;
        var remaining = oldSide != side
            ? OrderedOn(oldSide).Where(i => !ReferenceEquals(i, item)).ToList()
            : null;
        var target = OrderedOn(side).Where(i => !ReferenceEquals(i, item)).ToList();
        var insertAt = index < 0 ? target.Count : Math.Clamp(index, 0, target.Count);
        target.Insert(insertAt, item);

        item.Side = side;
        item.Visible = true;
        for (var i = 0; i < target.Count; i++)
            target[i].Order = i;

        if (remaining != null)
        {
            for (var i = 0; i < remaining.Count; i++)
                remaining[i].Order = i;
            foreach (var old in _items)
            {
                if (old.Side == oldSide)
                    old.IsActive = false;
            }
        }

        foreach (var other in target)
            other.IsActive = false;
        item.IsActive = true;

        EnsureActiveCore();
        Notify();
        return true;
    }

    /// <summary>当前侧尺寸（左/右为宽度，上/下为高度）。</summary>
    public double GetSideSize(DockSide side) => side switch
    {
        DockSide.Left => LeftWidth,
        DockSide.Right => RightWidth,
        DockSide.Top => TopHeight,
        _ => BottomHeight,
    };

    /// <summary>设置停靠侧尺寸并钳制到允许范围；值未变化时不触发事件。</summary>
    public bool SetSideSize(DockSide side, double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return false;

        switch (side)
        {
            case DockSide.Left:
            {
                var clamped = Math.Clamp(value, MinHorizontal, MaxHorizontal);
                if (Math.Abs(clamped - LeftWidth) < 0.01) return false;
                LeftWidth = clamped;
                break;
            }
            case DockSide.Right:
            {
                var clamped = Math.Clamp(value, MinHorizontal, MaxHorizontal);
                if (Math.Abs(clamped - RightWidth) < 0.01) return false;
                RightWidth = clamped;
                break;
            }
            case DockSide.Top:
            {
                var clamped = Math.Clamp(value, MinVertical, MaxVertical);
                if (Math.Abs(clamped - TopHeight) < 0.01) return false;
                TopHeight = clamped;
                break;
            }
            case DockSide.Bottom:
            {
                var clamped = Math.Clamp(value, MinVertical, MaxVertical);
                if (Math.Abs(clamped - BottomHeight) < 0.01) return false;
                BottomHeight = clamped;
                break;
            }
            default:
                return false;
        }

        Notify();
        return true;
    }

    /// <summary>恢复全部工具窗口的默认所在侧/顺序/显隐/激活页签及默认尺寸。</summary>
    public void Reset()
    {
        LeftWidth = DefaultLeftWidth;
        TopHeight = DefaultTopHeight;
        RightWidth = DefaultRightWidth;
        BottomHeight = DefaultBottomHeight;

        _items.Clear();
        _lookup.Clear();
        foreach (var def in _defaults)
        {
            var copy = Clone(def);
            _items.Add(copy);
            _lookup[copy.Id] = copy;
        }

        EnsureActiveCore();
        Notify();
    }

    /// <summary>生成可写入设置文件的快照（含工具窗口与四侧尺寸）。</summary>
    public DockLayoutState ToState() => new()
    {
        Items = _items.Select(Clone).ToList(),
        LeftWidth = LeftWidth,
        TopHeight = TopHeight,
        RightWidth = RightWidth,
        BottomHeight = BottomHeight,
    };

    private void ApplySaved(DockLayoutState? saved)
    {
        if (saved == null) return;

        if (saved.Items != null)
        {
            foreach (var entry in saved.Items)
            {
                if (entry == null) continue;
                var item = TryGet(entry.Id);
                if (item == null) continue;
                if (Enum.IsDefined(entry.Side))
                    item.Side = entry.Side;
                item.Visible = entry.Visible;
                item.Order = entry.Order;
                item.IsActive = entry.IsActive;
            }
        }

        if (IsFinitePositive(saved.LeftWidth))
            LeftWidth = Math.Clamp(saved.LeftWidth, MinHorizontal, MaxHorizontal);
        if (IsFinitePositive(saved.TopHeight))
            TopHeight = Math.Clamp(saved.TopHeight, MinVertical, MaxVertical);
        if (IsFinitePositive(saved.RightWidth))
            RightWidth = Math.Clamp(saved.RightWidth, MinHorizontal, MaxHorizontal);
        if (IsFinitePositive(saved.BottomHeight))
            BottomHeight = Math.Clamp(saved.BottomHeight, MinVertical, MaxVertical);
    }

    private static bool IsFinitePositive(double value)
        => !double.IsNaN(value) && !double.IsInfinity(value) && value > 0;

    private IEnumerable<DockItemState> OrderedOn(DockSide side)
        => _items.Where(i => i.Side == side).OrderBy(i => i.Order);

    /// <summary>维持不变量：隐藏项不处于激活态；每个有可见项的侧恰好一个活动页签。</summary>
    private void EnsureActiveCore()
    {
        foreach (var side in Enum.GetValues<DockSide>())
        {
            var ordered = OrderedOn(side).ToList();
            foreach (var hidden in ordered.Where(i => !i.Visible))
                hidden.IsActive = false;

            var visible = ordered.Where(i => i.Visible).ToList();
            if (visible.Count == 0) continue;

            var active = visible.FirstOrDefault(i => i.IsActive) ?? visible[0];
            foreach (var item in visible)
                item.IsActive = ReferenceEquals(item, active);
        }
    }

    private static DockItemState Clone(DockItemState source) => new()
    {
        Id = source.Id,
        Title = source.Title,
        Side = source.Side,
        Visible = source.Visible,
        Order = source.Order,
        IsActive = source.IsActive,
    };

    private void Notify() => Changed?.Invoke();
}
