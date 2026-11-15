#nullable enable

using System;
using System.Collections.Generic;
using Modules.Node.Frame;
using Share.Conversation.Presentation;

namespace Share.Conversation.Rendering;

/// <summary>
/// 帧语义策略（**唯一注入面**）：分类（kind→角色标识/徽标）+ 分组文案 + 呈现声明。
/// <para>
/// 结构词（<see cref="FrameRoleIds"/>）与序列计划（<see cref="FrameSequencer{T}"/>）已下沉 <c>Modules.Node.Frame</c>；
/// 分组文案（<see cref="FrameGroupLabels"/>）与组合机制（<see cref="FrameSemantics"/>）已下沉
/// <c>Modules.Frameworks.SurfaceCompose</c>；本类只把「产品声明」绑定成框架可直接消费的三元组。
/// </para>
/// </summary>
/// <param name="Kinds">kind → 角色/徽标（组内分组与徽标；不决定呈现身份）。</param>
/// <param name="Labels">分组文案。</param>
/// <param name="Presentation">呈现声明（产品策略：类清单 + 事实映射；框架零词表）。</param>
public sealed record FramePolicy(
    IReadOnlyDictionary<string, FrameRoleSpec> Kinds,
    FrameGroupLabels Labels,
    PresentationDeclaration Presentation)
{
    /// <summary>未登记 kind ⇒ 普通帧（可见、不丢弃）。</summary>
    public string RoleOf(string? kind)
        => kind is not null && Kinds.TryGetValue(kind, out var spec) ? spec.RoleId : FrameRoleIds.Plain;

    /// <summary>未登记徽标 ⇒ null（模板回退显示 kind）。</summary>
    public string? BadgeOf(string? kind)
        => kind is not null && Kinds.TryGetValue(kind, out var spec) ? spec.Badge : null;

    /// <summary>是否过程文本（可用于组内计数与角标；不决定呈现身份）。</summary>
    public bool IsTrace(string? kind) => RoleOf(kind) == FrameRoleIds.Trace;
}
