#nullable enable

using System;
using System.Collections.Generic;

namespace Share.Conversation.Rendering.Surface;

/// <summary>载体能力位（状态层可用的视觉通道；缺通道必须显式降级记账，禁静默丢像素）。</summary>
/// <param name="SupportsTransform">是否允许位移/缩放的呈现级变换。</param>
/// <param name="SupportsRing">是否允许绘制焦点/选中环。</param>
public sealed record VisualCapabilities(bool SupportsTransform = true, bool SupportsRing = true)
{
    /// <summary>两通道齐备（HTML 状态层）。</summary>
    public static readonly VisualCapabilities Full = new();

    /// <summary>仅属性色通道（WinForms 属性面：无环、无变换）。</summary>
    public static readonly VisualCapabilities PropertyOnly = new(false, false);

    /// <summary>按载体 id 取能力位（未登记 ⇒ 全能力，调用方须自行声明真实能力）。</summary>
    /// <param name="carrierId">载体 id。</param>
    public static VisualCapabilities ForCarrier(string? carrierId) => carrierId switch
    {
        "winforms" => PropertyOnly,
        _ => Full,
    };
}

/// <summary>合并器输出：生效状态（单值）+ 可叠加集（按优先级序）+ 降级原因（null = 未降级）。</summary>
/// <param name="Effective">生效状态（载体 <c>data-state</c> 单值）。</param>
/// <param name="States">可叠加状态集（按 §4.1 优先级序；含生效状态）。</param>
/// <param name="DegradationReason">降级原因码（如 <see cref="VisualStateResolver.NoTransform"/>）；null = 未降级。</param>
public sealed record ResolvedVisualState(
    VisualState Effective,
    IReadOnlyList<VisualState> States,
    string? DegradationReason)
{
    /// <summary>是否非默认态。</summary>
    public bool HasState => Effective != VisualState.Idle;

    /// <summary>生效状态 id（默认态 ⇒ null）。</summary>
    public string? PrimaryId => VisualStateIds.Attribute(Effective);

    /// <summary>可叠加集 id（空白分隔；默认态 ⇒ 空串）。</summary>
    public string StackedIds
    {
        get
        {
            if (States.Count == 0) return string.Empty;
            var ids = new string[States.Count];
            for (var i = 0; i < States.Count; i++) ids[i] = VisualStateIds.Of(States[i]);
            return string.Join(" ", ids);
        }
    }

    /// <summary>默认态（无输入时的兜底输出）。</summary>
    public static ResolvedVisualState None { get; } =
        new(VisualState.Idle, Array.Empty<VisualState>(), null);
}

/// <summary>
/// 状态合并器（**唯一裁决点**）：指针层 + 语义层 + 载体能力 → 生效状态。
/// <para>规则表顺序求值、首个命中即返回；载体只实现一个投影函数，不自裁决。</para>
/// <para>纪律：本类纯函数，零 IO、零刷新、零缓存——调用方不得把它的输出接进刷新链路。</para>
/// </summary>
public static class VisualStateResolver
{
    /// <summary>降级原因：载体不支持变换（pressed 只保留墨/阴影差）。</summary>
    public const string NoTransform = "no-transform";

    /// <summary>降级原因：载体不支持环（focus/selected 只保留墨差）。</summary>
    public const string NoRing = "no-ring";

    /// <summary>合并两层状态（9 行优先级表；见 03 文档 §4.1）。</summary>
    /// <param name="pointer">指针层（按位组合）。</param>
    /// <param name="semantic">语义层。</param>
    /// <param name="capabilities">载体能力位（null ⇒ 全能力）。</param>
    public static ResolvedVisualState Resolve(
        PointerPhase pointer,
        SemanticState semantic,
        VisualCapabilities? capabilities = null)
    {
        var caps = capabilities ?? VisualCapabilities.Full;
        var hover = (pointer & PointerPhase.Hover) != 0 || (pointer & PointerPhase.Pressed) != 0;
        var focus = (pointer & PointerPhase.FocusVisible) != 0;
        var selected = (semantic & SemanticState.Selected) != 0;

        VisualState effective;
        var states = new List<VisualState>(3);

        if ((semantic & SemanticState.Disabled) != 0)
        {
            // 1 禁用压倒一切指针态（灰化图标连按下都不响应）。
            effective = VisualState.Disabled;
            states.Add(VisualState.Disabled);
        }
        else if ((semantic & SemanticState.Loading) != 0)
        {
            // 2 加载中可显示 hover，但不显示 pressed。
            effective = VisualState.Loading;
            states.Add(VisualState.Loading);
            if (hover) states.Add(VisualState.Hover);
        }
        else if ((semantic & SemanticState.Error) != 0)
        {
            // 3 错误优先于选中。
            effective = VisualState.Error;
            states.Add(VisualState.Error);
            if (hover) states.Add(VisualState.Hover);
        }
        else if ((semantic & SemanticState.Unknown) != 0)
        {
            // 4 事实缺失：显式占位，禁空/禁 0。
            effective = VisualState.Unknown;
            states.Add(VisualState.Unknown);
        }
        else if ((pointer & PointerPhase.Pressed) != 0)
        {
            // 5 按下不丢选中（选中项按下 = pressed 造型 + selected 墨）。
            effective = VisualState.Pressed;
            states.Add(VisualState.Pressed);
            if (selected) states.Add(VisualState.Selected);
            if (focus) states.Add(VisualState.Focus);
        }
        else if (selected)
        {
            // 6 选中。
            effective = VisualState.Selected;
            states.Add(VisualState.Selected);
            if (hover) states.Add(VisualState.Hover);
            if (focus) states.Add(VisualState.Focus);
        }
        else if (focus)
        {
            // 7 焦点与悬停可叠加，视觉不互相覆盖。
            effective = VisualState.Focus;
            states.Add(VisualState.Focus);
            if (hover) states.Add(VisualState.Hover);
        }
        else if (hover)
        {
            // 8 悬停。
            effective = VisualState.Hover;
            states.Add(VisualState.Hover);
        }
        else
        {
            // 9 其余。
            effective = VisualState.Idle;
        }

        var reason = effective switch
        {
            VisualState.Pressed when !caps.SupportsTransform => NoTransform,
            VisualState.Focus when !caps.SupportsRing => NoRing,
            VisualState.Selected when !caps.SupportsRing => NoRing,
            _ => null,
        };

        return states.Count == 0
            ? ResolvedVisualState.None
            : new ResolvedVisualState(effective, states, reason);
    }
}

/// <summary>
/// 节点态（<see cref="UiNodeState"/>）→ 两层状态的唯一映射：节点态只表达语义/指针的**声明值**，
/// 运行期高频指针态必须由载体本地产生，不得经节点态回灌。
/// </summary>
public static class UiNodeVisualStates
{
    /// <summary>节点态 → 指针层。</summary>
    /// <param name="state">节点态。</param>
    public static PointerPhase PointerOf(UiNodeState state) => state switch
    {
        UiNodeState.Hover => PointerPhase.Hover,
        UiNodeState.Pressed => PointerPhase.Pressed,
        UiNodeState.Focus => PointerPhase.FocusVisible,
        _ => PointerPhase.Idle,
    };

    /// <summary>节点态 → 语义层。</summary>
    /// <param name="state">节点态。</param>
    public static SemanticState SemanticOf(UiNodeState state) => state switch
    {
        UiNodeState.Selected => SemanticState.Selected,
        UiNodeState.Disabled => SemanticState.Disabled,
        UiNodeState.Loading => SemanticState.Loading,
        UiNodeState.Error => SemanticState.Error,
        UiNodeState.Unknown => SemanticState.Unknown,
        _ => SemanticState.None,
    };

    /// <summary>节点态 → 合并结果（载体投影的唯一入口）。</summary>
    /// <param name="state">节点态。</param>
    /// <param name="capabilities">载体能力位（null ⇒ 全能力）。</param>
    public static ResolvedVisualState Resolve(UiNodeState state, VisualCapabilities? capabilities = null)
        => VisualStateResolver.Resolve(PointerOf(state), SemanticOf(state), capabilities);

    /// <summary>
    /// 声明面的状态覆盖键（仅既有声明方言：<c>closed</c>/<c>disabled</c>）。
    /// <para>与 <see cref="VisualStateIds"/> 分离：前者是声明槽覆盖键，后者是载体状态词；混用会让声明静默失效。</para>
    /// </summary>
    /// <param name="state">节点态。</param>
    public static string? ThemeStateIdOf(UiNodeState state) => state switch
    {
        UiNodeState.Closed => "closed",
        UiNodeState.Disabled => VisualStateIds.Disabled,
        _ => null,
    };
}
