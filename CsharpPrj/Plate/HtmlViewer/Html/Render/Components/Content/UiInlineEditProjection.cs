#nullable enable

using System;
using System.Collections.Generic;

namespace UiBackend.Html;

/// <summary>
/// 行内编辑**目标**（渲染期只读快照）：域 + 行键 + 槽 + 草稿/说明。
/// <para>零领域词：域/键由调用方给出，框架只做「是否命中本行本槽」的结构判定。</para>
/// </summary>
public sealed record UiInlineEditTarget(string Domain, string Key, string? Field, string? Draft, string? Note);

/// <summary>行内编辑态的提交/取消出口（路由与按钮文案由调用方按自身命令面计算后传入）。</summary>
public sealed record UiInlineEditRoutes(
    string InputName,
    string CommitRoute,
    string CancelRoute,
    string CommitLabel,
    string CancelLabel);

/// <summary>
/// 行内编辑投影（唯一实现）：命中当前编辑槽 ⇒ 同槽展开编辑态，其余槽原样返回（行/槽集合不变）。
/// <para>零 I/O、零领域词、零命令词：载荷由调用方注入 <c>payloadOf(command, slot)</c>（框架不构造宿主载荷类型）。</para>
/// <para>不变量：编辑态字段七项（输入名/提交/取消路由与载荷/两侧文案）必须齐全，否则 fail-fast（与
/// <see cref="UiSectionSurface"/> INV-S2 同源）。</para>
/// </summary>
public static class UiInlineEditProjection
{
    /// <summary>投影编辑态；<paramref name="target"/> 为 null ⇒ 原样返回。</summary>
    public static IReadOnlyList<UiTextFieldModel> Project(
        IEnumerable<UiTextFieldModel> fields,
        string rowDomain,
        string rowKey,
        UiInlineEditTarget? target,
        UiInlineEditRoutes routes,
        Func<string, string, string> payloadOf,
        Func<UiTextFieldModel, string>? matchField = null)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(payloadOf);

        if (target is not null)
        {
            if (string.IsNullOrWhiteSpace(routes.InputName)
                || string.IsNullOrWhiteSpace(routes.CommitRoute)
                || string.IsNullOrWhiteSpace(routes.CancelRoute)
                || string.IsNullOrWhiteSpace(routes.CommitLabel)
                || string.IsNullOrWhiteSpace(routes.CancelLabel))
            {
                throw new ArgumentException("ui-inline-edit-routes-incomplete", nameof(routes));
            }
        }

        var list = new List<UiTextFieldModel>();
        foreach (var field in fields)
        {
            if (field is null) throw new ArgumentException("ui-inline-edit-field-null", nameof(fields));

            var slot = matchField?.Invoke(field) ?? field.Id.Slot;
            if (target is not null
                && field.Editability == UiTextEditability.Editable
                && string.Equals(target.Domain, rowDomain, StringComparison.Ordinal)
                && string.Equals(target.Key, rowKey, StringComparison.Ordinal)
                && string.Equals(target.Field, slot, StringComparison.Ordinal))
            {
                list.Add(field with
                {
                    Editing = true,
                    Draft = target.Draft ?? field.Value ?? string.Empty,
                    Note = target.Note,
                    EditInputName = routes.InputName,
                    CommitRoute = routes.CommitRoute,
                    CommitPayload = payloadOf(routes.CommitRoute, slot),
                    CancelRoute = routes.CancelRoute,
                    CancelPayload = payloadOf(routes.CancelRoute, slot),
                    CommitLabel = routes.CommitLabel,
                    CancelLabel = routes.CancelLabel,
                });
                continue;
            }

            list.Add(field);
        }

        return list;
    }
}
