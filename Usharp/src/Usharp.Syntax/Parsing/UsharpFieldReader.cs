using System.Globalization;
using Plate.DslMethod.Model;

namespace Usharp.Syntax;

/// <summary>
/// 字段读取结果（A2 schema 版本）：三态（缺省 / 合法 / 非法）与原文保留；值类型与引用类型统一承载。
/// <para>与既有 <see cref="UsharpFieldParseResult{T}"/>（约束 <c>struct</c>）并存：Int/Bool 继续走既有结果，
/// Text/List/Enum/RefPair 走本结果；B2 不改动既有字段的结果类型。</para>
/// </summary>
/// <param name="State">在场状态。</param>
/// <param name="Value">取值；缺省/非法为 null。</param>
/// <param name="Raw">原始字段值。</param>
public readonly record struct UsharpFieldRead(UsharpFieldState State, object? Value, string? Raw)
{
    public bool IsMissing => State == UsharpFieldState.Missing;
    public bool IsValid => State == UsharpFieldState.Valid;
    public bool IsInvalid => State == UsharpFieldState.Invalid;
}

/// <summary>
/// 字段读取器（A2）：三态（缺省 / 合法 / 非法）只在这一处决定；缺省值只由 <see cref="UsharpFieldSpec"/> 给出。
/// <para>
/// 各读取方法复用 <see cref="UsharpLineReader"/> 既有词法口径（Int/Bool/List/NullIfEmpty），
/// 不新增第二套解析；非法值一律保留 Raw、不静默回退默认值（对齐 §6.2 夹具 #4）。
/// </para>
/// </summary>
public static class UsharpFieldReader
{
    /// <summary>文本字段：缺省/空串 ⇒ null；合法值 Trim。</summary>
    public static UsharpFieldRead Text(
        IReadOnlyDictionary<string, string> fields, UsharpFieldSpec spec)
    {
        var raw = fields.TryGetValue(spec.Key, out var value) ? value : null;
        var text = UsharpLineReader.NullIfEmpty(raw);
        return text is null
            ? new(UsharpFieldState.Missing, null, raw)
            : new(UsharpFieldState.Valid, text, raw);
    }

    /// <summary>可空文本：原样保留（空串可合法）。</summary>
    public static UsharpFieldRead TextOrNull(
        IReadOnlyDictionary<string, string> fields, UsharpFieldSpec spec)
    {
        var raw = fields.TryGetValue(spec.Key, out var value) ? value : null;
        return raw is null
            ? new(UsharpFieldState.Missing, null, null)
            : new(UsharpFieldState.Valid, raw, raw);
    }

    /// <summary>列表字段：按 <see cref="UsharpFieldSpec.Separators"/> 去空切段。</summary>
    public static UsharpFieldRead List(
        IReadOnlyDictionary<string, string> fields, UsharpFieldSpec spec)
    {
        var raw = fields.TryGetValue(spec.Key, out var value) ? value : null;
        if (raw is null) return new(UsharpFieldState.Missing, null, null);

        var separators = spec.Separators ?? new[] { ',', ';' };
        var items = UsharpLineReader.SplitList(raw, separators);
        return new(UsharpFieldState.Valid, items, raw);
    }

    /// <summary>整数字段（不变文化；空串/不可解析 ⇒ Invalid，不猜值）。</summary>
    public static UsharpFieldParseResult<int> Int(
        IReadOnlyDictionary<string, string> fields, UsharpFieldSpec spec)
    {
        var raw = fields.TryGetValue(spec.Key, out var value) ? value : null;
        return UsharpLineReader.ParseIntField(raw);
    }

    /// <summary>布尔字段（词表由 <see cref="UsharpFieldSpec.BoolLexicon"/> 声明）。</summary>
    public static UsharpFieldParseResult<bool> Bool(
        IReadOnlyDictionary<string, string> fields, UsharpFieldSpec spec)
    {
        var raw = fields.TryGetValue(spec.Key, out var value) ? value : null;
        return UsharpLineReader.ParseBoolField(raw, spec.BoolLexicon);
    }

    /// <summary>受控词：须落在 <see cref="UsharpFieldSpec.Allowed"/> 内（大小写不敏感匹配）。</summary>
    public static UsharpFieldRead Enum(
        IReadOnlyDictionary<string, string> fields, UsharpFieldSpec spec)
    {
        var raw = fields.TryGetValue(spec.Key, out var value) ? value : null;
        var text = UsharpLineReader.NullIfEmpty(raw);
        if (text is null) return new(UsharpFieldState.Missing, null, raw);

        if (spec.Allowed is not null && spec.Allowed.Count > 0)
        {
            var hit = spec.Allowed.FirstOrDefault(
                a => string.Equals(a, text, StringComparison.OrdinalIgnoreCase));
            if (hit is null) return new(UsharpFieldState.Invalid, null, raw);
            text = hit;
        }

        return new(UsharpFieldState.Valid, text, raw);
    }

    /// <summary><c>左:右</c> 引用对：按首个 <c>:</c> 拆两段；缺任一段 ⇒ Invalid。</summary>
    public static UsharpFieldRead RefPair(
        IReadOnlyDictionary<string, string> fields, UsharpFieldSpec spec)
    {
        var raw = fields.TryGetValue(spec.Key, out var value) ? value : null;
        var text = UsharpLineReader.NullIfEmpty(raw);
        if (text is null) return new(UsharpFieldState.Missing, null, raw);

        var colon = text.IndexOf(':');
        if (colon <= 0 || colon == text.Length - 1) return new(UsharpFieldState.Invalid, null, raw);

        var left = text[..colon].Trim();
        var right = text[(colon + 1)..].Trim();
        if (left.Length == 0 || right.Length == 0) return new(UsharpFieldState.Invalid, null, raw);
        return new(UsharpFieldState.Valid, (left, right), raw);
    }

    // ---- 声明头字段（B2）：投影器只经本类取值，禁再写 `(d.Field(x) ?? "").Trim()` 样板 ----

    /// <summary>
    /// 声明头字段袋：<see cref="DslDeclaration.Field"/> 的同一口径（大小写不敏感、首值胜），
    /// 供 spec 版本读取方法直接消费。
    /// </summary>
    public static IReadOnlyDictionary<string, string> Bag(DslDeclaration d)
    {
        ArgumentNullException.ThrowIfNull(d);
        var bag = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in d.Fields)
        {
            if (!bag.ContainsKey(pair.Key)) bag[pair.Key] = pair.Value;
        }
        return bag;
    }

    /// <summary>
    /// 头字段原值单源（大小写不敏感、首值胜；缺省 ⇒ null，在场空串 ⇒ 空串）。
    /// <para>声明头读取只经本方法：<see cref="Bag"/> 与全部 <c>(d, key)</c> 重载共用，禁再写 <c>d.Field(...)</c> 直读。</para>
    /// </summary>
    public static string? Raw(DslDeclaration d, string key)
    {
        ArgumentNullException.ThrowIfNull(d);
        foreach (var pair in d.Fields)
        {
            if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase)) return pair.Value;
        }

        return null;
    }

    /// <summary>
    /// 头字段原值（缺省 ⇒ 空串）——与既有 <c>DslDeclaration.Field</c> 逐字等价，
    /// 供尚未走净值口径的调用方迁移后保持原行为（禁再直接 <c>d.Field(...)</c>）。
    /// </summary>
    public static string Field(DslDeclaration d, string key) => Raw(d, key) ?? string.Empty;

    /// <summary>文本字段（缺省/空串 ⇒ null；净值口径单源 = <see cref="UsharpLineReader.NullIfEmpty"/>）。</summary>
    public static string? Text(DslDeclaration d, string key)
        => UsharpLineReader.NullIfEmpty(Raw(d, key));

    /// <summary>文本字段（缺省/空串 ⇒ 空串）：用于既有记录属性必须非空的字段。</summary>
    public static string OrEmpty(DslDeclaration d, string key)
        => UsharpLineReader.NullIfEmpty(Raw(d, key)) ?? string.Empty;

    /// <summary>列表字段（分隔符显式声明；缺省 <c>,</c>+<c>;</c>）。</summary>
    public static IReadOnlyList<string> List(DslDeclaration d, string key, params char[] separators)
        => UsharpLineReader.SplitList(Raw(d, key), separators);

    /// <summary>整数字段（缺省 ⇒ Missing；在场但为空/非法 ⇒ Invalid；不猜值）。</summary>
    public static UsharpFieldParseResult<int> Int(DslDeclaration d, string key)
        => UsharpLineReader.ParseIntField(Raw(d, key));

    /// <summary>整数字段（原样读取：缺省与空串都按 <see cref="UsharpLineReader.ParseIntField"/> 口径，空串 ⇒ Invalid）。</summary>
    public static UsharpFieldParseResult<int> IntRaw(DslDeclaration d, string key)
        => UsharpLineReader.ParseIntField(Raw(d, key));

    /// <summary>布尔字段（缺省 ⇒ Missing；非法 ⇒ Invalid；词表显式声明）。</summary>
    public static UsharpFieldParseResult<bool> Bool(
        DslDeclaration d, string key, UsharpBoolLexicon lexicon = UsharpBoolLexicon.NumericYes)
        => UsharpLineReader.ParseBoolField(Raw(d, key), lexicon);

    /// <summary>布尔字段（原样读取：缺省即空串 ⇒ Invalid；只用于既有语义如此处）。</summary>
    public static UsharpFieldParseResult<bool> BoolRaw(
        DslDeclaration d, string key, UsharpBoolLexicon lexicon = UsharpBoolLexicon.NumericYes)
        => UsharpLineReader.ParseBoolField(Raw(d, key), lexicon);

    /// <summary>受控词（不在允许集 ⇒ Invalid；允许集为空 ⇒ 只做非空校验）。</summary>
    public static UsharpFieldRead Enum(
        DslDeclaration d, string key, IReadOnlyList<string>? allowed)
        => Enum(Bag(d), new UsharpFieldSpec(key, UsharpFieldType.Enum, Allowed: allowed));
}
