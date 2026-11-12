#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Share.Conversation.Rendering.Surface;

/// <summary>载体通道：一个槽位在该载体上「怎么落地」（显式登记，禁默认桶）。</summary>
public enum ComponentChannel
{
    /// <summary>未声明通道（可见缺口，非静默）。</summary>
    Unsupported = 0,

    /// <summary>CSS 变量（html 声明驱动）。</summary>
    CssVar,

    /// <summary>控件属性（WinForms 声明驱动）。</summary>
    Property,

    /// <summary>材质槽/层栈（载体壳承担，组件只给级别）。</summary>
    Material,

    /// <summary>绘制层承担（圆角等，不走属性通道）。</summary>
    Shape,

    /// <summary>自绘（owner-draw 用当前令牌画内容）。</summary>
    Paint,
}

/// <summary>组件缺口（显式未支持）：槽位/载体/原因码三元组，可计数。</summary>
/// <param name="ComponentId">组件 id。</param>
/// <param name="CarrierId">载体 id。</param>
/// <param name="Slot">槽位名。</param>
/// <param name="Channel">声明的通道。</param>
/// <param name="Reason">原因码（gap-*）。</param>
public sealed record ComponentGap(string ComponentId, string CarrierId, string Slot, ComponentChannel Channel, string Reason);

/// <summary>
/// 组件契约（L3）：**唯一组件标识** + 载体结构 + 槽位（token 引用）+ 状态 + 显式缺口。
/// <para>声明侧（<c>ui_part_*</c>）与原生族规格（<see cref="SurfaceControlFamilySpec"/>）共用同一 id 空间，
/// 因此「改一个令牌全局生效」在结构上成立：两载体读的是同一份描述符。</para>
/// </summary>
public sealed class ComponentDescriptor
{
    internal ComponentDescriptor(
        string id,
        string kind,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> carriers,
        IReadOnlyDictionary<string, string> slots,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> states,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, ComponentChannel>> channels,
        IReadOnlyList<ComponentGap> gaps,
        string nativeTypeKey,
        string materialSlot)
    {
        Id = id;
        Kind = kind;
        Carriers = carriers;
        Slots = slots;
        States = states;
        Channels = channels;
        Gaps = gaps;
        NativeTypeKey = nativeTypeKey;
        MaterialSlot = materialSlot;
    }

    /// <summary>组件 id（两载体共用）。</summary>
    public string Id { get; }

    /// <summary>来源类别（role/cell/class；原生未声明形态 ⇒ <c>native</c>）。</summary>
    public string Kind { get; }

    /// <summary>载体 id → 结构属性。</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Carriers { get; }

    /// <summary>槽位 → token id（组件契约的取值面）。</summary>
    public IReadOnlyDictionary<string, string> Slots { get; }

    /// <summary>状态 → 槽位覆盖（token id）。</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> States { get; }

    /// <summary>载体 id → （槽位 → 通道）。</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, ComponentChannel>> Channels { get; }

    /// <summary>显式缺口（未声明/不可承载；可计数）。</summary>
    public IReadOnlyList<ComponentGap> Gaps { get; }

    /// <summary>原生控件类型键（非原生组件 ⇒ 空）。</summary>
    public string NativeTypeKey { get; }

    /// <summary>材质槽（原生族声明；非原生 ⇒ 空）。</summary>
    public string MaterialSlot { get; }

    /// <summary>该载体上该槽位的通道（未登记 ⇒ <see cref="ComponentChannel.Unsupported"/>）。</summary>
    /// <param name="carrierId">载体 id。</param>
    /// <param name="slot">槽位名。</param>
    public ComponentChannel ChannelOf(string carrierId, string slot)
        => Channels.TryGetValue(carrierId, out var map) && map.TryGetValue(slot, out var channel)
            ? channel
            : ComponentChannel.Unsupported;

    /// <summary>两载体是否是同一组件（id 相等 + 至少一个载体结构对得上）。</summary>
    /// <param name="carrierId">载体 id。</param>
    public bool HasCarrier(string carrierId) => Carriers.ContainsKey(carrierId);
}

/// <summary>
/// 组件目录（**唯一组件标识空间**）：声明单元与原生族规格按 id 合并，缺口集中登记。
/// <para>合并规则：同 id ⇒ 一份描述符（声明给槽位/状态，原生给类型键与通道），不再两套 id 各说一套。</para>
/// </summary>
public sealed class ComponentCatalog
{
    private readonly Dictionary<string, ComponentDescriptor> _byId;

    private ComponentCatalog(Dictionary<string, ComponentDescriptor> byId, IReadOnlyList<ComponentGap> gaps)
    {
        _byId = byId;
        Gaps = gaps;
    }

    /// <summary>全部组件（id 有序）。</summary>
    public IReadOnlyCollection<ComponentDescriptor> Components
        => _byId.Values.OrderBy(component => component.Id, StringComparer.Ordinal).ToArray();

    /// <summary>全部显式缺口（声明 + 原生）。</summary>
    public IReadOnlyList<ComponentGap> Gaps { get; }

    /// <summary>取组件（未登记 ⇒ null）。</summary>
    /// <param name="id">组件 id。</param>
    public ComponentDescriptor? For(string? id)
        => id is { Length: > 0 } && _byId.TryGetValue(id, out var component) ? component : null;

    /// <summary>原生控件类型 → 组件 id（**唯一映射点**：运行时识别只到这里）。</summary>
    /// <param name="controlTypeKey">控件类型键（如 <c>Button</c> / <c>button</c>）。</param>
    public string? ComponentIdOfControl(string? controlTypeKey)
        => SurfaceControlFamilyRegistry.For(controlTypeKey)?.ComponentId;

    /// <summary>按声明 + 原生族构建目录。</summary>
    /// <param name="ui">UI 声明。</param>
    public static ComponentCatalog Build(UiDeclaration ui)
    {
        ArgumentNullException.ThrowIfNull(ui);

        var byId = new Dictionary<string, ComponentDescriptor>(StringComparer.Ordinal);
        var gaps = new List<ComponentGap>();

        foreach (var name in ui.PartNames)
        {
            var part = ui.Part(name);
            if (part is null) continue;

            var channels = new Dictionary<string, IReadOnlyDictionary<string, ComponentChannel>>(StringComparer.Ordinal);
            foreach (var carrierId in part.Carriers.Keys)
            {
                var map = new Dictionary<string, ComponentChannel>(StringComparer.Ordinal);
                foreach (var slot in part.Slots.Keys)
                {
                    var channel = ChannelOfBinding(ui.Slot(slot), carrierId);
                    map[slot] = channel;
                    if (channel == ComponentChannel.Unsupported)
                    {
                        gaps.Add(new ComponentGap(part.Name, carrierId, slot, channel, "channel-undeclared"));
                    }
                }

                channels[carrierId] = map;
            }

            byId[part.Name] = new ComponentDescriptor(
                part.Name, part.Kind, part.Carriers, part.Slots, part.States, channels,
                Array.Empty<ComponentGap>(), string.Empty, string.Empty);
        }

        foreach (var family in SurfaceControlFamilyRegistry.Families)
        {
            var id = family.ComponentId;
            if (id.Length == 0) continue;

            var nativeChannels = new Dictionary<string, ComponentChannel>(StringComparer.Ordinal)
            {
                ["surface"] = ComponentChannel.Material,
                ["text"] = family.Strategy == SurfaceStrategy.OwnerDrawContainer
                    ? ComponentChannel.Paint
                    : ComponentChannel.Property,
                ["muted"] = ComponentChannel.Property,
                ["accent"] = ComponentChannel.Property,
                ["border"] = ComponentChannel.Material,
                ["radius"] = ComponentChannel.Shape,
                ["pad"] = ComponentChannel.Property,
                ["gap"] = ComponentChannel.Unsupported,
                ["font"] = ComponentChannel.Property,
                ["size"] = ComponentChannel.Property,
            };

            var familyGaps = new List<ComponentGap>();
            foreach (var pair in nativeChannels)
            {
                if (pair.Value != ComponentChannel.Unsupported) continue;
                familyGaps.Add(new ComponentGap(id, "winforms", pair.Key, pair.Value, "layout-intent"));
            }

            if (byId.TryGetValue(id, out var declared))
            {
                // 同 id = 同一组件：声明给结构与槽位，原生族给类型键与材质槽；通道取并集（声明优先）。
                var merged = new Dictionary<string, IReadOnlyDictionary<string, ComponentChannel>>(declared.Channels, StringComparer.Ordinal)
                {
                    ["winforms"] = MergeChannel(declared.Channels, nativeChannels),
                };
                var mergedCarriers = new Dictionary<string, IReadOnlyDictionary<string, string>>(declared.Carriers, StringComparer.Ordinal)
                {
                    ["winforms"] = declared.Carriers.TryGetValue("winforms", out var structure)
                        ? structure
                        : new Dictionary<string, string>(StringComparer.Ordinal) { ["control"] = family.TypeKey },
                };

                byId[id] = new ComponentDescriptor(
                    id, declared.Kind, mergedCarriers, declared.Slots, declared.States, merged,
                    declared.Gaps.Concat(familyGaps).ToArray(), family.TypeKey, family.MaterialSlot);
            }
            else
            {
                byId[id] = new ComponentDescriptor(
                    id, "native",
                    new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal)
                    {
                        ["winforms"] = new Dictionary<string, string>(StringComparer.Ordinal) { ["control"] = family.TypeKey },
                    },
                    new Dictionary<string, string>(StringComparer.Ordinal),
                    new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal),
                    new Dictionary<string, IReadOnlyDictionary<string, ComponentChannel>>(StringComparer.Ordinal)
                    {
                        ["winforms"] = nativeChannels,
                    },
                    familyGaps, family.TypeKey, family.MaterialSlot);
            }

            gaps.AddRange(familyGaps);
        }

        return new ComponentCatalog(byId, gaps);
    }

    /// <summary>槽位绑定 → 通道（声明面唯一判据；bind=none 是有意不支持，仍属显式登记）。</summary>
    private static ComponentChannel ChannelOfBinding(UiSlotSpec? slot, string carrierId)
    {
        if (slot is null || !slot.Bindings.TryGetValue(carrierId, out var binding)) return ComponentChannel.Unsupported;
        return binding.Bind switch
        {
            "cssvar" => ComponentChannel.CssVar,
            "prop" => ComponentChannel.Property,
            "none" => ComponentChannel.Unsupported,
            _ => ComponentChannel.Unsupported,
        };
    }

    private static IReadOnlyDictionary<string, ComponentChannel> MergeChannel(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, ComponentChannel>> declared,
        IReadOnlyDictionary<string, ComponentChannel> native)
    {
        var map = new Dictionary<string, ComponentChannel>(native, StringComparer.Ordinal);
        if (!declared.TryGetValue("winforms", out var declaredWinForms)) return map;

        foreach (var pair in declaredWinForms) map[pair.Key] = pair.Value;
        return map;
    }
}
