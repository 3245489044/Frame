using System;
using System.Collections.Generic;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Usharp.Syntax;

namespace Usharp.Adapters.Agent;

/// <summary>
/// <c>prompt</c> 段编解码（唯一形态定义）：生成侧与运行侧共用同一 <see cref="PromptSection"/>，
/// 杜绝「生产用匿名对象、消费用手写 DTO」导致的字段漂移。
/// </summary>
public static class PromptSectionCodec
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    /// <summary>由一次编译的清单装配段原文（无 prompt 面 ⇒ 空列表；是否写段由调用方判）。</summary>
    public static string Write(AgentManifest manifest, string fingerprint)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        var section = new PromptSection(
            manifest.Skills,
            manifest.Profiles,
            manifest.Segments ?? Array.Empty<UsharpSegmentDecl>(),
            manifest.LlmDecls ?? Array.Empty<UsharpLlmDecl>(),
            fingerprint ?? string.Empty);

        return JsonSerializer.Serialize(section, Options);
    }

    /// <summary>读段原文（失败 ⇒ throw；调用方按原因码收敛）。</summary>
    public static PromptSection Read(string json)
        => TryRead(json, out var section)
            ? section
            : throw new InvalidOperationException("prompt 段 JSON 不可解析（形态与 PromptSection 不一致）。");

    /// <summary>读段原文（失败 ⇒ false，不抛）。</summary>
    public static bool TryRead(string json, out PromptSection section)
    {
        section = null!;
        if (string.IsNullOrWhiteSpace(json)) return false;

        try
        {
            section = JsonSerializer.Deserialize<PromptSection>(json, Options)!;
            return section is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
