#nullable enable

using System;
using System.Collections.Generic;

namespace UiBackend.Html;

/// <summary>
/// 行内编辑状态基座（唯一载体）：单槽（域/键/槽/草稿/说明）+ 节点级待提交批次 + 唯一清零点。
/// <para>零领域词、零 I/O：域/键由宿主给出；本类只保序与单槽不变量。</para>
/// <para>纪律：写入者唯一（宿主页命令）；渲染只读；<see cref="Clear"/> 不清待提交批次（两件事分账）。</para>
/// </summary>
public sealed class UiInlineEditState
{
    private readonly List<(string Field, string Text)> _pending = new();

    /// <summary>编辑域（null = 无编辑）。</summary>
    public string? Domain { get; private set; }

    /// <summary>行键（null = 无编辑）。</summary>
    public string? Key { get; private set; }

    /// <summary>目标槽（null = 整文本载荷）。</summary>
    public string? Field { get; private set; }

    /// <summary>草稿（提交失败时保留，供重试）。</summary>
    public string? Draft { get; set; }

    /// <summary>只读说明 / 失败原因（可见出口）。</summary>
    public string? Note { get; set; }

    /// <summary>是否处于编辑态（结构判据：域与键均非空）。</summary>
    public bool IsEditing => !string.IsNullOrWhiteSpace(Domain) && !string.IsNullOrWhiteSpace(Key);

    /// <summary>节点级待提交字段批次（字段 = 槽/固定槽；唯一写入 = 宿主页命令）。</summary>
    public IReadOnlyList<(string Field, string Text)> PendingEdits => _pending;

    /// <summary>开始一次编辑（覆盖单槽；域/键为空 ⇒ 不可判，fail-fast）。</summary>
    public void Begin(string domain, string key, string? field, string? draft, string? note)
    {
        if (string.IsNullOrWhiteSpace(domain) || string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("ui-inline-edit-target-required", nameof(domain));

        Domain = domain;
        Key = key;
        Field = field;
        Draft = draft;
        Note = note;
    }

    /// <summary>清空单槽（唯一清零点）；不清待提交批次。</summary>
    public void Clear()
    {
        Domain = null;
        Key = null;
        Field = null;
        Draft = null;
        Note = null;
    }

    /// <summary>登记一条节点级待提交字段。</summary>
    public void AddPending(string field, string text)
    {
        if (string.IsNullOrWhiteSpace(field)) throw new ArgumentException("ui-inline-edit-field-required", nameof(field));
        _pending.Add((field, text ?? string.Empty));
    }

    /// <summary>清空待提交批次（提交成功 / 取消）。</summary>
    public void ClearPending() => _pending.Clear();
}
