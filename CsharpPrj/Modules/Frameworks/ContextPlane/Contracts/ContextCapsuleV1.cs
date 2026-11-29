namespace Modules.Frameworks.ContextPlane;

/// <summary>胶囊条目：<c>value</c>（结构化短值）或 <c>ref</c>（引用键）+ 可选摘要（≤120 字）。</summary>
public sealed record CapsuleEntry(string Class, string Key, string? Value, string? Ref, string? Summary)
{
    public const int SummaryMaxChars = 120;

    public void Validate()
    {
        if (!DataClasses.IsKnown(Class)) throw new ArgumentException("capsule-entry-class-unknown:" + Class);
        if (string.IsNullOrWhiteSpace(Key)) throw new ArgumentException("capsule-entry-key-empty");
        if (string.IsNullOrWhiteSpace(Value) && string.IsNullOrWhiteSpace(Ref))
        {
            throw new ArgumentException("capsule-entry-empty:" + Key);
        }

        if (Summary is { Length: > SummaryMaxChars })
        {
            throw new ArgumentException("capsule-entry-summary-too-long:" + Key);
        }
    }
}

/// <summary>被排除项（禁静默省略：reason 非空）。</summary>
public sealed record CapsuleDrop(string Ref, string Class, string Reason)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Ref)) throw new ArgumentException("capsule-drop-ref-empty");
        if (string.IsNullOrWhiteSpace(Reason)) throw new ArgumentException("capsule-drop-reason-empty:" + Ref);
    }
}

/// <summary>引用集合（只放引用键，不内联原文）。</summary>
public sealed record CapsuleRefs(IReadOnlyList<string> Nodes, IReadOnlyList<string> Frames, IReadOnlyList<string> Rounds)
{
    public static readonly CapsuleRefs Empty = new(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>());
}

/// <summary>体积账（字符数；上限单源 = 胶囊自身 budget.maxChars）。</summary>
public sealed record CapsuleBudget(int MaxChars, int UsedChars);

/// <summary>
/// 跨节点唯一合法载荷 <c>context-capsule-v1</c>（长期上下文的唯一载体）。
/// <para>准入五条见 <see cref="CapsuleAdmission"/>；本记录只承载事实，不做判定。</para>
/// </summary>
public sealed record ContextCapsuleV1(
    string SchemaVersion,
    string CapsuleId,
    string? ParentCapsuleId,
    string TaskKey,
    int Round,
    string FromStage,
    string ToStage,
    IReadOnlyList<CapsuleEntry> Entries,
    CapsuleRefs Refs,
    IReadOnlyList<CapsuleDrop> Drops,
    CapsuleBudget Budget,
    string Hash,
    IReadOnlyList<string> SourceMissing)
{
    /// <summary>契约版本哨兵（唯一常量）。</summary>
    public const string Schema = "context-capsule-v1";

    /// <summary>引用前缀词表（唯一来源；准入按此前缀判定可解析形态）。</summary>
    public static readonly string[] RefPrefixes = { "node:", "frame:", "round:" };

    /// <summary>重算体积（与字符串长度一致；禁另写一套长度口径）。</summary>
    public int ComputeUsedChars()
    {
        var total = 0;
        foreach (var entry in Entries)
        {
            total += entry.Value?.Length ?? 0;
            total += entry.Ref?.Length ?? 0;
            total += entry.Summary?.Length ?? 0;
        }

        return total;
    }
}

/// <summary>胶囊 JSON 编解码单点（Agent 侧禁自写第二套序列化）。</summary>
public static class CapsuleJson
{
    private static readonly System.Text.Json.JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
    };

    public static string Serialize(ContextCapsuleV1 capsule)
        => System.Text.Json.JsonSerializer.Serialize(capsule, Options);

    public static ContextCapsuleV1? Deserialize(string? json)
        => string.IsNullOrWhiteSpace(json)
            ? null
            : System.Text.Json.JsonSerializer.Deserialize<ContextCapsuleV1>(json, Options);
}
