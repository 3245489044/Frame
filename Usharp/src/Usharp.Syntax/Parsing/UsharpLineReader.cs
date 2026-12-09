using System.Globalization;
using Plate.DslMethod.Model;

namespace Usharp.Syntax;

/// <summary>字段在场状态：缺省、合法、在场但非法（禁止把后两者都折叠成默认值）。</summary>
public enum UsharpFieldState
{
    Missing,
    Valid,
    Invalid,
}

/// <summary>字段解析结果（保留原文与状态；默认值只由调用方在 Missing 时选择）。</summary>
public readonly record struct UsharpFieldParseResult<T>(UsharpFieldState State, T? Value, string? Raw)
    where T : struct
{
    public bool IsMissing => State == UsharpFieldState.Missing;
    public bool IsValid => State == UsharpFieldState.Valid;
    public bool IsInvalid => State == UsharpFieldState.Invalid;
}

/// <summary>一条带原始行号的声明行问题（行号缺失时回退声明头）。</summary>
public sealed record UsharpLineIssue(string Text, int LineNumber)
{
    /// <summary>兼容视图：取行文本序列（与 <paramref name="issues"/> 同序）；单源消除各处 <c>Select(i =&gt; i.Text)</c>。</summary>
    public static IReadOnlyList<string> ToTexts(IReadOnlyList<UsharpLineIssue> issues)
    {
        ArgumentNullException.ThrowIfNull(issues);

        var texts = new List<string>(issues.Count);
        foreach (var issue in issues) texts.Add(issue.Text);
        return texts;
    }
}

/// <summary>字段袋/字段值问题类别。</summary>
public enum UsharpFieldIssueKind
{
    UnparsedSegment,
    DuplicateKey,
    InvalidValue,
}

/// <summary>一个在场但非法/重复的头字段或续行字段（行号用于精确诊断）。</summary>
public sealed record UsharpFieldIssue(
    string Field, string? Raw, int LineNumber, UsharpFieldIssueKind Kind)
{
    /// <summary>
    /// 头行内段序（0-based；-1 = 不适用）。同一头行上重复键各占一段，
    /// <see cref="LineNumber"/> 只到声明行，段序用于定位到具体那一段（R-08 方案 A）。
    /// </summary>
    public int SegmentIndex { get; init; } = -1;
}

/// <summary>首词标记的边界策略（调用方显式声明，禁隐式差异）。</summary>
public enum UsharpMarkerBoundary
{
    /// <summary>标记后须跟空白；整行即标记 ⇒ 不命中。</summary>
    Whitespace,

    /// <summary>标记后须跟空白；整行即标记 ⇒ 命中（rest 为空）。</summary>
    WhitespaceExactLine,

    /// <summary>标记后须跟 <c>|</c> 或空白；整行即标记 ⇒ 命中。</summary>
    WhitespaceOrPipe,

    /// <summary>标记后须跟 <c>:</c> 或空白；整行即标记 ⇒ 命中。</summary>
    WhitespaceOrColon,

    /// <summary>标记后须跟空白，且正文非空；整行即标记 ⇒ 不命中（替代 <see cref="UsharpLineReader.TryHead"/>）。</summary>
    HeadNonEmpty,
}

/// <summary>布尔词法接受集（差异必须显式声明，禁止各处各写一套）。</summary>
public enum UsharpBoolLexicon
{
    /// <summary>仅 <c>true</c>/<c>false</c>。</summary>
    Strict,

    /// <summary>+ <c>1</c>/<c>0</c>。</summary>
    Numeric,

    /// <summary>+ <c>on</c>/<c>off</c>。</summary>
    OnOff,

    /// <summary>+ <c>yes</c>/<c>no</c>（**不含** <c>on/off</c> 与 <c>l1/l0</c>）：历史 <c>[Table]</c> 接受集。</summary>
    NumericYes,

    /// <summary>+ <c>yes</c>/<c>no</c> + <c>l1</c>/<c>l0</c>（历史声明面全集）。</summary>
    Extended,
}

/// <summary>
/// 声明续行词法内核（6 套私有词法器的唯一实现）：行遍历 / 首词标记 / 字段袋 / 列表切分 / 空值。
/// <para>
/// 全为纯函数；口径差异一律由调用方显式传参（边界策略 / 字段比较符 / 列表分隔符），
/// 禁止在声明类内再写一份等价实现。
/// </para>
/// </summary>
public static class UsharpLineReader
{
    /// <summary>声明前缀守卫：直接调用 <c>From</c> 时也拒绝错 kind（禁把 [Segment] 投影成 [Product]）。</summary>
    public static bool IsKind(DslDeclaration d, string prefix)
        => string.Equals(d.Prefix, prefix, StringComparison.Ordinal);

    /// <summary>空白即 null（否则去空白；归一单源 = <see cref="KeyText.Normalize"/>）。</summary>
    public static string? NullIfEmpty(string? value) => KeyText.Normalize(value);

    /// <summary>按分隔符切段（去空段、逐段去空白）；默认 <c>|</c>。</summary>
    public static IReadOnlyList<string> SplitParts(string line, char separator = '|')
        => line.Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>有序 <c>k=v</c> 字段袋（跳过前 <paramref name="skip"/> 段；比较符由调用方声明）。</summary>
    public static Dictionary<string, string> ParseFieldBag(
        IReadOnlyList<string> parts, int skip = 0, StringComparer? comparer = null)
        => new(ParseFieldBagStrict(parts, skip, comparer).Fields, comparer ?? StringComparer.OrdinalIgnoreCase);

    /// <summary>严格字段袋：保留坏段与重复键；字段 winner 与旧实现一致（后写覆盖）。</summary>
    public static KeyValueParseResult ParseFieldBagStrict(
        IReadOnlyList<string> parts, int skip = 0, StringComparer? comparer = null)
        => StrictKeyValueArguments.Parse(parts, skip, comparer ?? StringComparer.OrdinalIgnoreCase);

    /// <summary>统一布尔词法结果：缺省 / 合法 / 非法；非法时不返回任何猜测值。</summary>
    public static UsharpFieldParseResult<bool> ParseBoolField(
        string? raw, UsharpBoolLexicon lexicon = UsharpBoolLexicon.NumericYes)
    {
        if (raw is null) return new(UsharpFieldState.Missing, null, null);
        var text = raw.Trim();
        if (text.Length == 0) return new(UsharpFieldState.Invalid, null, raw);
        return TryBool(text, lexicon, out var value)
            ? new(UsharpFieldState.Valid, value, raw)
            : new(UsharpFieldState.Invalid, null, raw);
    }

    /// <summary>统一整数字段结果（使用不变文化；缺省与非法不再共用 fallback）。</summary>
    public static UsharpFieldParseResult<int> ParseIntField(string? raw)
    {
        if (raw is null) return new(UsharpFieldState.Missing, null, null);
        var text = raw.Trim();
        if (text.Length == 0) return new(UsharpFieldState.Invalid, null, raw);
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? new(UsharpFieldState.Valid, value, raw)
            : new(UsharpFieldState.Invalid, null, raw);
    }

    /// <summary>
    /// 兼容入口：仅当 <see cref="DslDeclaration.ContinuationLineNumbers"/> 缺失时按源文本补一次。
    /// <para>
    /// 终态已由 <c>DslParser</c> 持号遍历写入（R-05），本方法只为历史 DslDocument（未经该解析器）
    /// 保底；重复续行文本在保底路径仍可能错配，故新路径禁再依赖它。
    /// </para>
    /// </summary>
    public static void BindContinuationLineNumbers(DslDocument document, string? sourceText)
    {
        if (document is null) throw new ArgumentNullException(nameof(document));
        if (string.IsNullOrEmpty(sourceText)) return;

        var lines = sourceText.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);
        foreach (var declaration in document.Declarations)
        {
            if (declaration.Continuation.Count == 0 || declaration.ContinuationLineNumbers.Count > 0) continue;

            var numbers = new List<int>(declaration.Continuation.Count);
            var next = declaration.LineNumber;
            foreach (var raw in declaration.Continuation)
            {
                var wanted = (raw ?? string.Empty).Trim();
                var found = 0;
                for (var i = next; i < lines.Length; i++)
                {
                    // 续行块只含缩进行（Compute 的空行除外）；遇到下一条顶格声明立即停止，禁止跨块误配。
                    if (!string.IsNullOrWhiteSpace(lines[i])
                        && lines[i].Length == lines[i].TrimStart().Length) break;
                    if (wanted.Length == 0)
                    {
                        if (string.IsNullOrWhiteSpace(lines[i])) { found = i + 1; next = i + 1; break; }
                        continue;
                    }

                    if (string.Equals(lines[i].Trim(), wanted, StringComparison.Ordinal))
                    {
                        found = i + 1;
                        next = i + 1;
                        break;
                    }
                }

                numbers.Add(found == 0 ? declaration.LineNumber : found);
            }

            declaration.ContinuationLineNumbers.AddRange(numbers);
        }
    }

    /// <summary>
    /// 续行原文与真实行号（**单源**）：遍历时即持号，禁止事后按文本回查。
    /// <para>非空续行全部计入（含 <c>#</c> 注释，保持既有「说明行入 unparsed」语义）。</para>
    /// </summary>
    public static (IReadOnlyList<string> Lines, IReadOnlyList<int> Numbers) UnparsedWithLines(DslDeclaration d)
    {
        var lines = new List<string>();
        var numbers = new List<int>();
        for (var i = 0; i < d.Continuation.Count; i++)
        {
            var line = (d.Continuation[i] ?? string.Empty).Trim();
            if (line.Length == 0) continue;
            lines.Add(line);
            numbers.Add(d.ContinuationLineAt(i));
        }
        return (lines, numbers);
    }

    /// <summary>续行去空白后保留（空 ⇒ 空表；非空行全部计入，含说明行/注释）。</summary>
    public static IReadOnlyList<string> UnparsedLines(DslDeclaration d) => UnparsedWithLines(d).Lines;

    /// <summary>
    /// <c>k=v</c> 续行中的坏行（跳过空行与 <c>#</c> 注释），携带真实行号。
    /// 供 <c>[Config]</c>/<c>[Const]</c> 类声明复用，禁再写「收集字符串 + 事后回查」。
    /// </summary>
    public static (IReadOnlyList<string> Lines, IReadOnlyList<int> Numbers) UnparsedKeyValueWithLines(DslDeclaration d)
    {
        var lines = new List<string>();
        var numbers = new List<int>();
        for (var i = 0; i < d.Continuation.Count; i++)
        {
            var line = (d.Continuation[i] ?? string.Empty).Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (!UsharpKeyValueLineParser.Split(line).IsBad) continue;
            lines.Add(line);
            numbers.Add(d.ContinuationLineAt(i));
        }
        return (lines, numbers);
    }

    /// <summary>
    /// 头行重复字段（从 <see cref="DslDeclaration.RawLine"/> 的第一个 '|' 起；
    /// 兼容 <c>[X] Name: |k=v</c> 与 <c>[X] Name |k=v</c>。
    /// <see cref="DslDeclaration.Fields"/> 还合并了续行首次字段，不能直接当作头集合判重）。
    /// winner 仍为首个，此处只报告第二次及后续出现。
    /// </summary>
    public static IReadOnlyList<UsharpFieldIssue> DuplicateHeaderFields(DslDeclaration d)
    {
        var raw = (d.RawLine ?? string.Empty).Trim();
        if (raw.Length == 0) return Array.Empty<UsharpFieldIssue>();

        // 头行的首个字段位于 `Id:` 之后（不在词袋首段之外），故必须从原始行按段重算，
        // 不能只读 UsharpHeaderLine.Bag（其 skip:1 会跳过含首个字段的首段）。
        // 切分单源 = Plate.DslMethod.Parsing.DslHeaderLine。
        var parts = Plate.DslMethod.Parsing.DslHeaderLine.SplitRawLine(
            raw, Plate.DslMethod.Parsing.DslHeaderIdSeparator.FirstColon);
        var segments = parts.Segments;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var duplicates = new List<(string Key, int SegmentIndex)>();

        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            if (i == 0)
            {
                var colon = segment.IndexOf(':');
                segment = colon >= 0 ? segment[(colon + 1)..] : string.Empty;
            }

            var eq = segment.IndexOf('=');
            if (eq <= 0) continue;
            var key = segment[..eq].Trim();
            if (key.Length == 0) continue;
            // 段序随重复项一并登记：同一头行重复键可定位到具体段（R-08；行号仍为声明行）。
            if (!seen.Add(key)) duplicates.Add((key, i));
        }

        if (duplicates.Count == 0) return Array.Empty<UsharpFieldIssue>();
        var result = new List<UsharpFieldIssue>(duplicates.Count);
        foreach (var (key, segmentIndex) in duplicates)
            result.Add(new UsharpFieldIssue(key, null, d.LineNumber, UsharpFieldIssueKind.DuplicateKey)
            {
                SegmentIndex = segmentIndex,
            });
        return result;
    }

    /// <summary>收集一行字段袋中的坏段与重复键（重复键行可由调用方经 <see cref="DslDeclaration.ContinuationLineAt"/> 定位）。</summary>
    public static void CollectBagIssues(
        KeyValueParseResult bag, int lineNumber, List<UsharpFieldIssue> issues)
    {
        foreach (var raw in bag.Unparsed)
            issues.Add(new UsharpFieldIssue(raw, null, lineNumber, UsharpFieldIssueKind.UnparsedSegment));
        foreach (var key in bag.DuplicateKeys)
            issues.Add(new UsharpFieldIssue(key, null, lineNumber, UsharpFieldIssueKind.DuplicateKey));
    }

    /// <summary>取非空字段值（缺省/空串 ⇒ null）。</summary>
    public static string? Get(IReadOnlyDictionary<string, string> map, string key)
        => map.TryGetValue(key, out var value) && value.Length > 0 ? value : null;

    /// <summary>列表切分（去空去空白）；分隔符显式声明，缺省 <c>,</c>+<c>;</c>。</summary>
    public static IReadOnlyList<string> SplitList(string? raw, params char[] separators)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Array.Empty<string>();
        if (separators.Length == 0) separators = new[] { ',', ';' };
        return raw.Split(separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    /// <summary>
    /// 首词边界判定（**唯一实现**）：标记后须为空白或在 <paramref name="allowed"/> 内；
    /// 整行即标记时按 <paramref name="wholeLineMatches"/> 判定。
    /// <para>历史 4 个手写标记函数与 <see cref="TryMarker(string,string,UsharpMarkerBoundary,out string)"/> 共用本谓词（禁再各写一份 StartsWith/整行/下一字符判定）。</para>
    /// </summary>
    /// <param name="line">待判行（null ⇒ false）。</param>
    /// <param name="marker">首词标记。</param>
    /// <param name="wholeLineMatches">整行即标记时是否命中。</param>
    /// <param name="allowed">除空白外允许的边界字符集（字符串字面量，零分配）。</param>
    public static bool HasMarkerBoundary(
        string? line, string marker, bool wholeLineMatches, string allowed = "")
    {
        if (line is null || !line.StartsWith(marker, StringComparison.Ordinal)) return false;
        if (line.Length == marker.Length) return wholeLineMatches;

        var next = line[marker.Length];
        if (char.IsWhiteSpace(next)) return true;
        return allowed.Length > 0 && allowed.IndexOf(next) >= 0;
    }

    /// <summary>首词标记剥离（边界与「整行即标记」由策略决定）。</summary>
    public static bool TryMarker(string line, string marker, UsharpMarkerBoundary boundary, out string rest)
    {
        rest = string.Empty;

        var wholeLineMatches = boundary is UsharpMarkerBoundary.WhitespaceExactLine
            or UsharpMarkerBoundary.WhitespaceOrPipe
            or UsharpMarkerBoundary.WhitespaceOrColon;
        var allowed = boundary switch
        {
            UsharpMarkerBoundary.WhitespaceOrPipe => "|",
            UsharpMarkerBoundary.WhitespaceOrColon => ":",
            _ => string.Empty,
        };
        if (!HasMarkerBoundary(line, marker, wholeLineMatches, allowed)) return false;

        if (line.Length > marker.Length)
        {
            rest = boundary switch
            {
                UsharpMarkerBoundary.WhitespaceOrPipe => line[marker.Length..].TrimStart(' ', '|').Trim(),
                UsharpMarkerBoundary.WhitespaceOrColon => line[marker.Length..].TrimStart(' ', ':').Trim(),
                _ => line[marker.Length..].Trim(),
            };
        }

        return boundary != UsharpMarkerBoundary.HeadNonEmpty || rest.Length > 0;
    }

    /// <summary>布尔词法（接受集显式声明；失败 ⇒ false，不猜默认）。</summary>
    /// <param name="raw">原文。</param>
    /// <param name="lexicon">接受集。</param>
    /// <param name="value">解析结果。</param>
    public static bool TryBool(string? raw, UsharpBoolLexicon lexicon, out bool value)
    {
        value = false;
        var text = (raw ?? string.Empty).Trim();
        if (text.Length == 0) return false;

        if (string.Equals(text, "true", StringComparison.OrdinalIgnoreCase)) { value = true; return true; }
        if (string.Equals(text, "false", StringComparison.OrdinalIgnoreCase)) { value = false; return true; }
        if (lexicon == UsharpBoolLexicon.Strict) return false;

        if (text == "1") { value = true; return true; }
        if (text == "0") { value = false; return true; }
        if (lexicon == UsharpBoolLexicon.Numeric) return false;

        if (lexicon == UsharpBoolLexicon.NumericYes)
        {
            if (string.Equals(text, "yes", StringComparison.OrdinalIgnoreCase)) { value = true; return true; }
            if (string.Equals(text, "no", StringComparison.OrdinalIgnoreCase)) { value = false; return true; }
            return false;
        }

        if (string.Equals(text, "on", StringComparison.OrdinalIgnoreCase)) { value = true; return true; }
        if (string.Equals(text, "off", StringComparison.OrdinalIgnoreCase)) { value = false; return true; }
        if (lexicon == UsharpBoolLexicon.OnOff) return false;

        if (string.Equals(text, "yes", StringComparison.OrdinalIgnoreCase)) { value = true; return true; }
        if (string.Equals(text, "no", StringComparison.OrdinalIgnoreCase)) { value = false; return true; }
        if (string.Equals(text, "l1", StringComparison.OrdinalIgnoreCase)) { value = true; return true; }
        if (string.Equals(text, "l0", StringComparison.OrdinalIgnoreCase)) { value = false; return true; }
        return false;
    }

    /// <summary>
    /// 列表切分；空白输入 ⇒ <c>null</c>（区分「未声明」与「声明为空」，D-24）。
    /// </summary>
    /// <param name="raw">原文。</param>
    /// <param name="separators">分隔符（缺省 <c>,</c>+<c>;</c>）。</param>
    public static IReadOnlyList<string>? SplitListOrNull(string? raw, params char[] separators)
        => string.IsNullOrWhiteSpace(raw) ? null : SplitList(raw, separators);

    /// <summary>
    /// 首词 + 空白后正文（兼容转发 = <see cref="TryMarker(string,string,UsharpMarkerBoundary,out string)"/> +
    /// 「整行即标记 ⇒ true 且 rest 为空」历史特例；正文须非空否则 false）。
    /// </summary>
    public static bool TryHead(string head, string marker, out string rest)
    {
        if (TryMarker(head, marker, UsharpMarkerBoundary.HeadNonEmpty, out rest)) return true;

        // 历史口径：整行即标记 ⇒ 命中（rest 空）。HeadNonEmpty 策略明确排除该形态，故在此显式补回。
        if (head.Length == marker.Length && head.StartsWith(marker, StringComparison.Ordinal))
        {
            rest = string.Empty;
            return true;
        }

        rest = string.Empty;
        return false;
    }

    /// <summary><c>&lt;族&gt;/&lt;名&gt;</c> 引用切分（无 <c>/</c> ⇒ 两段空串）。</summary>
    public static (string Family, string Name) SplitRef(string text)
    {
        var slash = text.IndexOf('/');
        return slash <= 0 ? (string.Empty, string.Empty)
            : (text[..slash].Trim(), text[(slash + 1)..].Trim());
    }

    /// <summary>按首个 <c>:</c> 切两段（与 <see cref="UsharpLanguage.SplitPair"/> 同一口径）。</summary>
    public static (string Left, string Right) SplitPair(string segment) => UsharpLanguage.SplitPair(segment);

    /// <summary>取最后一段（<c>a.b.c</c> ⇒ <c>c</c>；无 <c>.</c> 或尾随 <c>.</c> ⇒ 原值）。</summary>
    public static string Tail(string value)
    {
        var dot = value.LastIndexOf('.');
        return dot >= 0 && dot < value.Length - 1 ? value[(dot + 1)..] : value;
    }

    /// <summary>顶层声明头行判定：去空白后以已注册前缀（<c>[Prefix]</c>）起始。</summary>
    public static bool IsDeclarationHeader(string line)
    {
        var trimmed = (line ?? string.Empty).TrimStart();
        if (!trimmed.StartsWith('[')) return false;
        var close = trimmed.IndexOf(']');
        if (close <= 1) return false;
        return UsharpPrefixes.Scope.Find(trimmed[..(close + 1)]) is not null;
    }

    /// <summary>头行 → 声明键（<c>[Node] my_step: fn=…</c> → <c>my_step</c>）；非头行/无键 → false。</summary>
    public static bool TryDeclarationHeaderKey(string line, out string key)
    {
        key = string.Empty;
        var trimmed = (line ?? string.Empty).TrimStart();
        if (!trimmed.StartsWith('[')) return false;
        var close = trimmed.IndexOf(']');
        if (close < 0) return false;

        var rest = trimmed[(close + 1)..].TrimStart();
        var end = rest.IndexOfAny(new[] { ':', ' ', '\t' });
        key = end < 0 ? rest : rest[..end];
        return key.Length > 0;
    }
}
