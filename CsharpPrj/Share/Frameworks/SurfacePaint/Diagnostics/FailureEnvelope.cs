#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Share.SurfacePaint.Diagnostics;

/// <summary>
/// 失败信封（G8）：失败类消息的**字段集与拼接口径单实现**。
/// <para>字段集固定 <c>{code, subject, cause, stage, retryClass}</c>；调用点禁止再手拼
/// <c>code + ":" + detail</c> 或 <c>"前缀: " + string.Join(...)</c>（历史缺陷 A-3/S-1/S-2：
/// 同一失败在不同出口写法不同，日志消费方无法按固定字段取值）。</para>
/// <para>crit:micro —— 只统一文本形态，不改变任何失败判定。</para>
/// </summary>
public static class FailureEnvelope
{
    /// <summary>单条失败信封：固定字段序，缺省字段不出现（不打印空值占位，避免与「值为空」同形）。</summary>
    public static string Format(
        string code,
        string? subject = null,
        string? cause = null,
        string? stage = null,
        string? retryClass = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);

        var parts = new List<string>(5) { "code=" + code };
        if (!string.IsNullOrEmpty(subject)) parts.Add("subject=" + subject);
        if (!string.IsNullOrEmpty(cause)) parts.Add("cause=" + cause);
        if (!string.IsNullOrEmpty(stage)) parts.Add("stage=" + stage);
        if (!string.IsNullOrEmpty(retryClass)) parts.Add("retryClass=" + retryClass);
        return string.Join(", ", parts);
    }

    /// <summary>问题项 → 「码:详情」的单实现（原文逐点手拼 <c>issue.Code + ":" + issue.Detail</c>）。</summary>
    public static string CodeDetail(string code, string? detail)
        => string.IsNullOrEmpty(detail) ? code : code + ":" + detail;

    /// <summary>一组问题项 → 一个信封（<c>cause</c> 内以 <c>; </c> 连接，保持可逐条复算）。</summary>
    public static string FormatIssues(string code, IEnumerable<(string Code, string? Detail)> issues)
    {
        var items = issues.Select(issue => CodeDetail(issue.Code, issue.Detail)).ToList();
        return items.Count == 0 ? Format(code) : Format(code, cause: string.Join("; ", items));
    }
}
