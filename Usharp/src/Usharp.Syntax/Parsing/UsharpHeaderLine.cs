using Modules.Parsing.Keys;

namespace Usharp.Syntax;

/// <summary>
/// 声明头行解析结果：首段拆出 `Id[:Body]`，其余段入严格词袋（坏段/重复键保留）。
/// </summary>
/// <param name="Id">首段冒号前的键（已 Trim；无冒号即整段）。</param>
/// <param name="Body">首段冒号后的说明文本（已 Trim；无冒号为空串）。</param>
/// <param name="Bag">其余段的严格词袋（字段 / 坏段 / 重复键）。</param>
public sealed record UsharpHeaderLine(string Id, string Body, KeyValueParseResult Bag);

/// <summary>
/// 声明头行的**唯一切分口径**：去前缀 `]` → 按 `|` 切 → 首段 `Id[:Body]` → 其余段入严格词袋。
/// <para>
/// 归一现状 4 份手写头行切分：<see cref="UsharpDeclarationBody"/>、<see cref="UsharpIdentitySyntax"/>、
/// <see cref="UsharpDecisionDecl.TrySplitBody"/>、<see cref="UsharpLineReader.DuplicateHeaderFields"/>。
/// 头字段重复的 winner 仍为**首个**（本类只切分，不覆盖）；重复键由调用方经
/// <see cref="KeyValueParseResult.DuplicateKeys"/> 可见化。
/// </para>
/// <para>
/// 真实差异保留：<see cref="UsharpDeclarationBody"/> 的 `skip` 语义（LLMDecl `skip:0` 与 Syntax 内 `skip:1`）
/// 不可机械合并；本类不取代各投影器的跳段策略，只统一「首段拆分 + 段词袋」口径。
/// </para>
/// </summary>
public static class UsharpHeaderLineParser
{
    /// <summary>从原始头行解析；<paramref name="rawLine"/> 为 null/空白 ⇒ 空 Id/空 Body/空袋。</summary>
    public static UsharpHeaderLine Parse(string? rawLine, StringComparer? comparer = null)
    {
        var raw = (rawLine ?? string.Empty).Trim();
        if (raw.Length == 0)
            return new UsharpHeaderLine(string.Empty, string.Empty,
                new KeyValueParseResult(
                    new Dictionary<string, string>(comparer ?? StringComparer.OrdinalIgnoreCase),
                    Array.Empty<string>(), Array.Empty<string>()));

        var close = raw.IndexOf(']');
        var rest = close >= 0 ? raw[(close + 1)..].Trim() : raw;
        var segments = rest.Split('|', StringSplitOptions.TrimEntries);
        var headSegment = segments.Length > 0 ? segments[0].Trim() : string.Empty;

        var colon = headSegment.IndexOf(':');
        var id = (colon >= 0 ? headSegment[..colon] : headSegment).Trim();
        var body = (colon >= 0 ? headSegment[(colon + 1)..] : string.Empty).Trim();

        var bag = StrictKeyValueArguments.Parse(segments, skip: 1, comparer ?? StringComparer.OrdinalIgnoreCase);
        return new UsharpHeaderLine(id, body, bag);
    }
}
