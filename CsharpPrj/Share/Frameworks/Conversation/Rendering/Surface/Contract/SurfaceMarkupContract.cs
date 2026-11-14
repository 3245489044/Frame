#nullable enable

using System;
using System.Collections.Generic;

namespace Share.Conversation.Rendering.Surface.Contract;

/// <summary>
/// 标记契约（**DOM 与 CSS 共用同一份名字**）：模板不再手写材质类，投影器不再猜「页面里应该有什么」。
/// <para>唯一发射属性 = <see cref="SurfaceMarkupEmitter.AttributeName"/>；值 = 槽名。</para>
/// </summary>
/// <param name="SlotToAttribute">槽 → <c>data-surface</c> 值（缺省 = 槽名）。</param>
/// <param name="SlotToClass">槽 → 可选材质类（<c>material-&lt;id&gt;</c>，增强面，不替代标记）。</param>
/// <param name="RequiredAttributes">必带属性名（空 ⇒ 只要求 <c>data-surface</c>）。</param>
public sealed record SurfaceMarkupContract(
    IReadOnlyDictionary<string, string> SlotToAttribute,
    IReadOnlyDictionary<string, string> SlotToClass,
    IReadOnlyList<string> RequiredAttributes)
{
    /// <summary>空契约（未装配 ⇒ 模板不发射任何标记，门禁据此判红）。</summary>
    public static readonly SurfaceMarkupContract Empty = new(
        new Dictionary<string, string>(StringComparer.Ordinal),
        new Dictionary<string, string>(StringComparer.Ordinal),
        Array.Empty<string>());
}

/// <summary>标记发射器（模板唯一调用点；禁在模板里拼材质类名）。</summary>
public static class SurfaceMarkupEmitter
{
    /// <summary>契约属性名（唯一）。</summary>
    public const string AttributeName = "data-surface";

    /// <summary>该槽的标记属性串（形如 <c> data-surface="panel_card"</c>；未登记槽 ⇒ 空串，visible by 门禁）。</summary>
    /// <param name="slot">槽名。</param>
    /// <param name="contract">标记契约。</param>
    public static string AttributesFor(string? slot, SurfaceMarkupContract? contract)
    {
        if (contract is null || string.IsNullOrWhiteSpace(slot)) return string.Empty;
        var value = contract.SlotToAttribute.TryGetValue(slot!, out var mapped) ? mapped : slot!;
        return " " + AttributeName + "=\"" + value + "\"";
    }

    /// <summary>该槽的可选材质类（未登记 ⇒ 空串）。</summary>
    /// <param name="slot">槽名。</param>
    /// <param name="contract">标记契约。</param>
    public static string ClassFor(string? slot, SurfaceMarkupContract? contract)
        => contract is not null
           && !string.IsNullOrWhiteSpace(slot)
           && contract.SlotToClass.TryGetValue(slot!, out var value)
            ? " " + value
            : string.Empty;
}

/// <summary>闭包报告（双向差集；两侧都空才闭合）。</summary>
/// <param name="MissingInMarkup">有样式但没人发射（样式空转）。</param>
/// <param name="MissingInStyles">有人发射但没有样式（裸标记）。</param>
public sealed record SurfaceMarkupClosureReport(
    IReadOnlyList<string> MissingInMarkup,
    IReadOnlyList<string> MissingInStyles)
{
    /// <summary>是否闭合。</summary>
    public bool Closed => MissingInMarkup.Count == 0 && MissingInStyles.Count == 0;
}

/// <summary>
/// 标记闭包校验（门禁调用；纯函数，可负对照）。
/// <para>判据：样式选择器集合 ↔ 模板发射点集合，**双向差集为空**。缺任一侧即红。</para>
/// </summary>
public static class SurfaceMarkupClosure
{
    /// <summary>校验。</summary>
    /// <param name="styleSlots">样式侧出现的槽名（投影器选择器）。</param>
    /// <param name="emittedSlots">模板/产物侧发射的槽名。</param>
    public static SurfaceMarkupClosureReport Verify(
        IReadOnlyList<string>? styleSlots,
        IReadOnlyList<string>? emittedSlots)
    {
        var styles = ToSet(styleSlots);
        var markup = ToSet(emittedSlots);
        var missingInMarkup = new List<string>();
        var missingInStyles = new List<string>();

        foreach (var slot in styles)
        {
            if (!markup.Contains(slot)) missingInMarkup.Add(slot);
        }

        foreach (var slot in markup)
        {
            if (!styles.Contains(slot)) missingInStyles.Add(slot);
        }

        missingInMarkup.Sort(StringComparer.Ordinal);
        missingInStyles.Sort(StringComparer.Ordinal);
        return new SurfaceMarkupClosureReport(missingInMarkup, missingInStyles);
    }

    private static HashSet<string> ToSet(IReadOnlyList<string>? values)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (values is null) return set;
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value)) set.Add(value);
        }

        return set;
    }
}
