using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Share.Frameworks.Operations;

/// <summary>
/// 装载器（schema <c>operation-profiles-v1</c> / <c>operation-profiles-v2</c>）。
/// <para>v2 新增逐 kind 的 <c>ledger</c>（none | execution），并要求 mode/stallMode 显式声明；
/// v1 继续接受（ledger 缺省 none），避免旧声明一夜失效。</para>
/// <para>为什么不是 <c>.ushar</c>：Usharp 声明编译面固定为 nodes/workflows/keyspaces/commands/state 等目录，
/// 新增 profile 根需改声明编译器；而 UiBundle 有 UiBundleSingle 单入口门。这里用最小 JSON + 严格校验，
/// 未知 kind / 重复 kind / 非法时长一律抛（声明面完整性问题必须可见）。</para>
/// </summary>
public static class OperationProfileLoader
{
    public const string SchemaNameV1 = "operation-profiles-v1";
    public const string SchemaNameV2 = "operation-profiles-v2";
    public const string SchemaName = SchemaNameV2;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>从文件装载 profile 集（文件缺失即抛；profile 不是可选件）。</summary>
    public static OperationProfileSet Load(string path) => LoadDeclaration(path).Profiles;

    /// <summary>从文件装载完整声明（profile 集 + mode/stallMode；文件缺失即抛）。</summary>
    public static OperationDeclaration LoadDeclaration(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("profile 路径不能为空。", nameof(path));
        if (!File.Exists(path)) throw new FileNotFoundException($"未找到操作声明文件：{path}", path);
        return FromJsonDeclaration(File.ReadAllText(path));
    }

    /// <summary>从 JSON 文本装载 profile 集（严格校验）。</summary>
    public static OperationProfileSet FromJson(string json) => FromJsonDeclaration(json).Profiles;

    /// <summary>从 JSON 文本装载完整声明（严格校验；未知 mode/stallMode 即抛）。</summary>
    public static OperationDeclaration FromJsonDeclaration(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new ArgumentException("profile JSON 不能为空。", nameof(json));

        OperationProfileDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<OperationProfileDocument>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"操作声明解析失败：{ex.Message}", ex);
        }

        if (document is null) throw new InvalidOperationException("操作声明为空。");
        var schema = document.Schema;
        var isV2 = string.Equals(schema, SchemaNameV2, StringComparison.Ordinal);
        if (!isV2 && !string.Equals(schema, SchemaNameV1, StringComparison.Ordinal))
            throw new InvalidOperationException($"操作声明 schema 不符：期望 {SchemaNameV1} 或 {SchemaNameV2}，实际 {schema ?? "<null>"}。");
        if (document.Kinds is null || document.Kinds.Count == 0)
            throw new InvalidOperationException("操作声明至少需要一个 kind。");
        if (isV2 && string.IsNullOrWhiteSpace(document.Mode))
            throw new InvalidOperationException($"{SchemaNameV2} 必须显式声明 mode（off | shadow | enforce）。");
        if (isV2 && string.IsNullOrWhiteSpace(document.StallMode))
            throw new InvalidOperationException($"{SchemaNameV2} 必须显式声明 stallMode（observe | enforce）。");

        var profiles = new List<OperationProfile>(document.Kinds.Count);
        foreach (var entry in document.Kinds)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Kind))
                throw new InvalidOperationException("操作声明的 kind 不能为空。");

            var stages = entry.Stages is { Count: > 0 }
                ? entry.Stages.Where(s => !string.IsNullOrWhiteSpace(s)).ToArray()
                : Array.Empty<string>();

            var deadline = ParseDuration(entry.Deadline, entry.Kind, "deadline");
            var silent = ParseDuration(entry.Stall?.Silent, entry.Kind, "stall.silent");
            var escalateAfter = entry.Stall?.EscalateAfter ?? 0;
            if (escalateAfter < 0)
                throw new InvalidOperationException($"操作 {entry.Kind} 的 stall.escalateAfter 不能为负。");

            var capabilities = entry.Capabilities is { Count: > 0 }
                ? entry.Capabilities.Where(c => !string.IsNullOrWhiteSpace(c)).ToArray()
                : Array.Empty<string>();

            profiles.Add(new OperationProfile(
                entry.Kind.Trim(),
                stages,
                deadline,
                new StallPolicy(silent ?? TimeSpan.Zero, escalateAfter),
                capabilities,
                ParseLedger(entry.Ledger, entry.Kind, isV2)));
        }

        return new OperationDeclaration(
            new OperationProfileSet(profiles),
            ParseMode(document.Mode),
            ParseStallMode(document.StallMode));
    }

    private static OperationsMode ParseMode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return OperationsMode.Off;
        return text.Trim().ToLowerInvariant() switch
        {
            "off" => OperationsMode.Off,
            "shadow" => OperationsMode.Shadow,
            "enforce" => OperationsMode.Enforce,
            _ => throw new InvalidOperationException(
                $"操作声明的 mode 非法：{text}（允许 off | shadow | enforce）。"),
        };
    }

    private static OperationsStallMode ParseStallMode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return OperationsStallMode.Observe;
        return text.Trim().ToLowerInvariant() switch
        {
            "observe" => OperationsStallMode.Observe,
            "enforce" => OperationsStallMode.Enforce,
            _ => throw new InvalidOperationException(
                $"操作声明的 stallMode 非法：{text}（允许 observe | enforce）。"),
        };
    }

    /// <summary>
    /// 账本模式：<c>none</c> = 本 kind 不承担三数判据；<c>execution</c> = sealed 行必须带四列且恒等。
    /// <para>v1 未声明该字段 ⇒ 按 none（历史口径，禁把旧声明默认成「有账」而误判）；v2 必须显式声明。</para>
    /// </summary>
    private static bool ParseLedger(string? text, string kind, bool isV2)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            if (isV2)
                throw new InvalidOperationException($"{SchemaNameV2} 的 kind={kind} 必须声明 ledger（none | execution）。");
            return false;
        }

        return text.Trim().ToLowerInvariant() switch
        {
            "none" => false,
            "execution" => true,
            _ => throw new InvalidOperationException(
                $"操作 {kind} 的 ledger 非法：{text}（允许 none | execution）。"),
        };
    }

    private static TimeSpan? ParseDuration(string? text, string kind, string field)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var value = text.Trim();
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
            return seconds > 0 ? TimeSpan.FromSeconds(seconds) : TimeSpan.Zero;

        if (TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var parsed))
            return parsed > TimeSpan.Zero ? parsed : TimeSpan.Zero;

        throw new InvalidOperationException($"操作 {kind} 的 {field} 不是合法时长（支持秒数或 hh:mm:ss）：{text}。");
    }

    private sealed class OperationProfileDocument
    {
        [JsonPropertyName("schema")] public string? Schema { get; init; }
        [JsonPropertyName("mode")] public string? Mode { get; init; }
        [JsonPropertyName("stallMode")] public string? StallMode { get; init; }
        [JsonPropertyName("kinds")] public List<OperationProfileEntry>? Kinds { get; init; }
    }

    private sealed class OperationProfileEntry
    {
        [JsonPropertyName("kind")] public string? Kind { get; init; }
        [JsonPropertyName("stages")] public List<string>? Stages { get; init; }
        [JsonPropertyName("deadline")] public string? Deadline { get; init; }
        [JsonPropertyName("stall")] public OperationStallEntry? Stall { get; init; }
        [JsonPropertyName("capabilities")] public List<string>? Capabilities { get; init; }
        [JsonPropertyName("ledger")] public string? Ledger { get; init; }
    }

    private sealed class OperationStallEntry
    {
        [JsonPropertyName("silent")] public string? Silent { get; init; }
        [JsonPropertyName("escalateAfter")] public int? EscalateAfter { get; init; }
    }
}
