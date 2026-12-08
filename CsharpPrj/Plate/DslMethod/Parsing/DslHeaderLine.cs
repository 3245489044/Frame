namespace Plate.DslMethod.Parsing;

/// <summary>声明头 id/body 的分隔口径（Record 的 id 允许含 ':'，故按 ": " 切）。</summary>
public enum DslHeaderIdSeparator
{
    /// <summary>首个 ':'（普通声明）。</summary>
    FirstColon,

    /// <summary>首个 ": "（[Record] 的 id 可含 ':'）。</summary>
    ColonSpace,
}

/// <summary>
/// 声明头切分结果：id / body / 按 '|' 切开的全部段（首段含 id[:body]）。
/// <para>本类型是**头行切分的唯一实现**：DslParser 与 Usharp 语法层共用，禁止各处再写 <c>Split('|')</c>。</para>
/// </summary>
/// <param name="Id">首段冒号前的键（已 Trim；无冒号即整段）。</param>
/// <param name="Body">首段冒号后的说明文本（已 Trim；无冒号为空串）。</param>
/// <param name="Segments">按 '|' 切开的段（首段含 id[:body]，其余段为字段/坏段）。</param>
public readonly record struct DslHeaderParts(
    string Id,
    string Body,
    IReadOnlyList<string> Segments);

/// <summary>
/// 声明头行切分的唯一口径：去前缀/去 <c>]</c> → 按 <c>|</c> 切 → 首段 <c>Id[:Body]</c>。
/// <para>只做切分，不做字段袋/winner；字段袋由调用方经 <c>StrictKeyValueArguments</c>（skip:1）构造。</para>
/// </summary>
public static class DslHeaderLine
{
    /// <summary>切一段已去掉前缀的声明尾部（如 <c>id: body | k=v</c>）。</summary>
    public static DslHeaderParts SplitTail(
        string? tail,
        DslHeaderIdSeparator separator = DslHeaderIdSeparator.FirstColon)
    {
        var rest = (tail ?? string.Empty).Trim();
        if (rest.Length == 0)
            return new DslHeaderParts(string.Empty, string.Empty, Array.Empty<string>());

        var segments = SplitSegments(rest);
        var head = segments.Length > 0 ? segments[0] : string.Empty;

        var sep = separator == DslHeaderIdSeparator.ColonSpace
            ? head.IndexOf(": ", StringComparison.Ordinal)
            : -1;
        if (sep < 0) sep = head.IndexOf(':');

        var id = (sep >= 0 ? head[..sep] : head).Trim();
        var body = (sep >= 0 ? head[(sep + 1)..] : string.Empty).Trim();
        return new DslHeaderParts(id, body, segments);
    }

    /// <summary>切一整行声明头（去首个 <c>]</c> 之后的部分）。</summary>
    public static DslHeaderParts SplitRawLine(
        string? rawLine,
        DslHeaderIdSeparator separator = DslHeaderIdSeparator.FirstColon)
        => SplitTail(TailAfterBracket(rawLine), separator);

    /// <summary>只按 <c>|</c> 切段（不解析 id/body；供特殊行前缀复用同一分隔口径）。</summary>
    public static string[] SplitSegments(string? tail)
        => (tail ?? string.Empty).Split('|', StringSplitOptions.TrimEntries);

    /// <summary>取首个 <c>]</c> 之后的尾部（无 <c>]</c> ⇒ 整行去空白）。</summary>
    public static string TailAfterBracket(string? rawLine)
    {
        var raw = (rawLine ?? string.Empty).Trim();
        var close = raw.IndexOf(']');
        return close >= 0 ? raw[(close + 1)..].Trim() : raw;
    }
}
