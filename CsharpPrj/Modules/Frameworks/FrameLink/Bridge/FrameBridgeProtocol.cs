#nullable enable

using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Modules.Frameworks.FrameLink.Bridge;

/// <summary>
/// 引擎自报的可用性（协议 <c>engine</c> 段的**结构投影**）：字段全部原样透传，
/// 判据（哪些状态算可用）仍归宿主；本工程只回答「协议里写了什么」。
/// </summary>
public readonly record struct FrameEngineHealth(
    bool Usable,
    string State,
    string Kind,
    string Stage,
    string Scope,
    string RetryClass,
    bool FatalToDevice,
    int BackoffLevel,
    int NextRetryMs);

/// <summary>一条降级事实（协议 <c>degradations[]</c> 的元素）：码/明细/阶段均为原文字符串。</summary>
public readonly record struct FrameDegradationFact(string Kind, string Detail, string Stage);

/// <summary>
/// 单卡响应（若为批量响应，则是 <c>cards[]</c> 中的一个元素）的**只读投影**。
/// <para><see cref="Accepted"/> 是协议头判据的唯一结论：<c>ok ≠ false</c> 且 <c>degraded</c> 为空
/// 且 <c>pixels.shm</c> 非空；否则 <see cref="FailureReason"/> 是「分类码 + 明细」的复合串。</para>
/// </summary>
public readonly record struct FrameCardResponse(
    bool Accepted,
    string FailureReason,
    string PixelsShm,
    int Width,
    int Height,
    int Stride,
    string FrameToken,
    string LightToken,
    double GpuMs,
    double ReadbackMs,
    FrameEngineHealth? Engine,
    IReadOnlyList<FrameDegradationFact> Degradations)
{
    /// <summary>该帧的生产者身份（引擎回显提交时携带的 subject；空 ⇒ 旧协议/无所有者）。</summary>
    public string Subject { get; init; } = string.Empty;
}

/// <summary>
/// 帧响应解析（**单卡与批量共用的唯一实现**）：只做「JSON → 结构投影」，不含任何业务词与像素解码。
/// <para>调用方负责把 <see cref="FrameDegradationFact"/> / <see cref="FrameEngineHealth"/> 映射到自己的词表；
/// 本工程不判断「什么码算瞬态」，也不解读 <c>stage</c> 的语义。</para>
/// </summary>
public static class FrameResponseReader
{
    /// <summary>
    /// 解析一张卡的响应（元素须为对象；非对象会抛 <see cref="InvalidOperationException"/>，
    /// 与迁移前的解析口径一致，由调用方的逐卡/整响应异常边界归因）。
    /// </summary>
    public static FrameCardResponse ReadCard(JsonElement element)
    {
        var ok = !element.TryGetProperty("ok", out var okElement) || okElement.ValueKind != JsonValueKind.False;
        var degraded = GetString(element, "degraded");
        var responseReason = GetString(element, "reason");
        var pixelsShm = ReadPixelsShm(element);
        var accepted = ok && string.IsNullOrEmpty(degraded) && !string.IsNullOrEmpty(pixelsShm);

        return new FrameCardResponse(
            accepted,
            accepted ? string.Empty : ComposeFailureReason(degraded, responseReason),
            pixelsShm,
            GetInt(element, "width", 0),
            GetInt(element, "height", 0),
            GetInt(element, "stride", 0),
            GetString(element, "frameToken"),
            GetString(element, "lightToken"),
            GetFloat(element, "gpuMs"),
            GetFloat(element, "readbackMs"),
            ReadEngine(element),
            ReadDegradations(element))
        {
            Subject = GetString(element, "subject"),
        };
    }

    /// <summary>
    /// 读协议 <c>engine</c> 段。
    /// <para>缺该段或没有布尔 <c>usable</c> ⇒ null：框架必须把「没拿到自报」当成未验证，不得推断可用。</para>
    /// </summary>
    public static FrameEngineHealth? ReadEngine(JsonElement root)
    {
        if (!root.TryGetProperty("engine", out var engine) || engine.ValueKind != JsonValueKind.Object) return null;
        if (!engine.TryGetProperty("usable", out var usable)
            || usable.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return null;
        }

        return new FrameEngineHealth(
            usable.GetBoolean(),
            GetString(engine, "state"),
            GetString(engine, "kind"),
            GetString(engine, "stage"),
            GetString(engine, "scope"),
            GetString(engine, "retryClass"),
            engine.TryGetProperty("fatalToDevice", out var fatal) && fatal.ValueKind == JsonValueKind.True,
            GetInt(engine, "backoffLevel", 0),
            GetInt(engine, "nextRetryMs", 0));
    }

    /// <summary>读协议 <c>degradations[]</c> 段（缺段 ⇒ 空集；非对象元素跳过）。</summary>
    public static IReadOnlyList<FrameDegradationFact> ReadDegradations(JsonElement owner)
    {
        if (!owner.TryGetProperty("degradations", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<FrameDegradationFact>();
        }

        List<FrameDegradationFact>? items = null;
        foreach (var node in list.EnumerateArray())
        {
            if (node.ValueKind != JsonValueKind.Object) continue;
            items ??= new List<FrameDegradationFact>(list.GetArrayLength());
            items.Add(new FrameDegradationFact(
                GetString(node, "kind").Trim(),
                GetString(node, "detail"),
                GetString(node, "stage")));
        }

        return items ?? (IReadOnlyList<FrameDegradationFact>)Array.Empty<FrameDegradationFact>();
    }

    /// <summary>响应 <c>pixels.shm</c>（缺段/类型不符 ⇒ 空串）。</summary>
    public static string ReadPixelsShm(JsonElement root)
    {
        if (!root.TryGetProperty("pixels", out var pixels) || pixels.ValueKind != JsonValueKind.Object)
        {
            return string.Empty;
        }

        return GetString(pixels, "shm");
    }

    /// <summary>
    /// 失败原因合成（**唯一实现**）：分类码 + 明细都保留，用 <c>|</c> 分段。
    /// <para>只留分类码会把真实异常吞掉（根因不可见）；重复的 degraded/reason 不重复拼接。</para>
    /// </summary>
    public static string ComposeFailureReason(string? degraded, string? responseReason)
        => string.IsNullOrEmpty(degraded)
            ? (string.IsNullOrEmpty(responseReason)
                ? "no-pixels"
                : responseReason)
            : (string.IsNullOrEmpty(responseReason) || responseReason == degraded
                ? degraded
                : degraded + "|" + responseReason);

    private static string GetString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty : string.Empty;

    private static int GetInt(JsonElement element, string name, int fallback)
        => element.TryGetProperty(name, out var value) && value.TryGetInt32(out var parsed) ? parsed : fallback;

    private static float GetFloat(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.TryGetSingle(out var parsed) ? parsed : 0f;
}
