using System;
using System.Collections.Generic;

namespace Modules.Node.Frame;

/// <summary>帧编辑动作集（声明授予；框架只携带位掩码）。</summary>
[Flags]
public enum FrameEditAction
{
    /// <summary>无可编辑动作（纯只读）。</summary>
    None = 0,

    /// <summary>文本槽可改（走覆写通道）。</summary>
    Text = 1,

    /// <summary>条目可禁用。</summary>
    Disable = 2,

    /// <summary>条目可重跑。</summary>
    Rerun = 4,
}

/// <summary>
/// 帧类别策略（声明投影）：角色 + 徽标 + 文本槽名 + 取值字段 + 可编辑动作集。
/// <para>零 UI 文案、零领域分支：宿主把声明行投影成本记录后注入。</para>
/// </summary>
/// <param name="Kind">类别键（声明主键）。</param>
/// <param name="RoleId">链角色（<see cref="FrameRoleIds"/> 受控词）。</param>
/// <param name="Badge">徽标（可空；渲染须走 loc，不直接上屏）。</param>
/// <param name="Slot">文本槽名（该类别可见文本的槽，如 <c>text</c>/<c>input</c>/<c>output</c>）。</param>
/// <param name="ValueField">取值字段名（宿主载荷字段名；由宿主投影的字段袋解析）。</param>
/// <param name="Actions">可编辑动作集。</param>
public sealed record FrameKindPolicy(
    string Kind,
    string RoleId,
    string? Badge,
    string Slot,
    string ValueField,
    FrameEditAction Actions);

/// <summary>
/// 帧编辑策略（**唯一策略载体**）：kind → <see cref="FrameKindPolicy"/>；未登记走缺省行。
/// <para>缺省可跑：缺省槽 = <c>text</c>、缺省动作 = <see cref="FrameEditAction.None"/>（可见只读）。</para>
/// </summary>
public sealed class FrameEditPolicy
{
    private readonly IReadOnlyDictionary<string, FrameKindPolicy> _byKind;
    private readonly FrameKindPolicy _default;
    private readonly IReadOnlyList<string> _slots;

    /// <param name="policies">声明行（同 kind 后写覆盖前写）。</param>
    /// <param name="defaultSlot">缺省文本槽名。</param>
    /// <param name="defaultActions">缺省动作集。</param>
    public FrameEditPolicy(
        IEnumerable<FrameKindPolicy> policies,
        string defaultSlot = "text",
        FrameEditAction defaultActions = FrameEditAction.None)
    {
        ArgumentNullException.ThrowIfNull(policies);
        var map = new Dictionary<string, FrameKindPolicy>(StringComparer.Ordinal);
        var slots = new List<string>();
        foreach (var policy in policies)
        {
            if (policy is null || string.IsNullOrWhiteSpace(policy.Kind)) continue;
            map[policy.Kind!] = policy;
            if (!string.IsNullOrWhiteSpace(policy.Slot) && !slots.Contains(policy.Slot!)) slots.Add(policy.Slot!);
        }

        if (!slots.Contains(defaultSlot)) slots.Add(defaultSlot);
        _byKind = map;
        _slots = slots;
        _default = new FrameKindPolicy(string.Empty, FrameRoleIds.Plain, null, defaultSlot, defaultSlot, defaultActions);
    }

    /// <summary>空策略（缺省可跑）。</summary>
    public static FrameEditPolicy Empty { get; } = new(Array.Empty<FrameKindPolicy>());

    /// <summary>合法文本槽集合（声明去重；含缺省槽）。</summary>
    public IReadOnlyList<string> Slots => _slots;

    /// <summary>kind → 角色表（供链基座注入；同源来自本策略）。</summary>
    public IReadOnlyDictionary<string, FrameRoleSpec> Roles
    {
        get
        {
            var map = new Dictionary<string, FrameRoleSpec>(StringComparer.Ordinal);
            foreach (var pair in _byKind)
            {
                map[pair.Key] = new FrameRoleSpec(pair.Value.Kind, pair.Value.RoleId, pair.Value.Badge);
            }

            return map;
        }
    }

    /// <summary>解析策略行（未登记 ⇒ 缺省行，可见只读）。</summary>
    public FrameKindPolicy Resolve(string? kind)
        => kind is not null && _byKind.TryGetValue(kind, out var policy) ? policy : _default;

    /// <summary>动作集是否授予指定动作。</summary>
    public static bool Allows(FrameKindPolicy policy, FrameEditAction action)
        => policy is not null && (policy.Actions & action) == action;
}
