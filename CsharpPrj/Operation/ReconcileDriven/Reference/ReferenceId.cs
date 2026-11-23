using System;

namespace Operation.ReconcileDriven.Reference;

/// <summary>
/// 引用身份（<c>kind:slug</c>）：**不变层**，进 DB 主键。
/// <para>构造即校验：出现路径分隔符 / 盘符 / <c>..</c> / 空白即拒绝（判据 RD4）。位置（root + rel）不在身份里，
/// 它是 Anchor 的求解结果；把路径塞进身份会让改名/搬家直接断键。</para>
/// </summary>
public readonly record struct ReferenceId
{
    private static readonly char[] ForbiddenChars = { '/', '\\', ':' };

    /// <summary>身份类别（如 <c>skill-body</c>）；词表由外部注入，本类型不内建任何 kind 字面量。</summary>
    public string Kind { get; }

    /// <summary>身份名（稳定 slug，不含路径成分）。</summary>
    public string Slug { get; }

    private ReferenceId(string kind, string slug)
    {
        Kind = kind;
        Slug = slug;
    }

    /// <summary>构造身份；非法即抛（message = RD4 的结构理由）。</summary>
    public static ReferenceId Create(string? kind, string? slug)
    {
        if (!TryCreate(kind, slug, out var id, out var reason))
        {
            throw new ArgumentException(reason, nameof(slug));
        }

        return id;
    }

    /// <summary>尝试构造身份；失败时 <paramref name="reason"/> 给出结构理由（可复算，不含执行者叙述）。</summary>
    public static bool TryCreate(string? kind, string? slug, out ReferenceId id, out string? reason)
    {
        id = default;
        reason = ValidateComponent(kind, nameof(kind)) ?? ValidateComponent(slug, nameof(slug));
        if (reason is not null)
        {
            return false;
        }

        id = new ReferenceId(kind!.Trim(), slug!.Trim());
        return true;
    }

    /// <summary>解析 <c>kind:slug</c>；分隔符恰好一次，多冒号（如 <c>file:G:\x</c>）一律拒绝。</summary>
    public static bool TryParse(string? text, out ReferenceId id, out string? reason)
    {
        id = default;
        reason = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            reason = "引用身份为空（RD4）";
            return false;
        }

        var raw = text.Trim();
        var separator = raw.IndexOf(':');
        if (separator <= 0 || separator == raw.Length - 1)
        {
            reason = $"'{raw}' 不是 kind:slug 形态（RD4）";
            return false;
        }

        return TryCreate(raw[..separator], raw[(separator + 1)..], out id, out reason);
    }

    /// <summary>解析 <c>kind:slug</c>；非法即抛。</summary>
    public static ReferenceId Parse(string? text)
        => TryParse(text, out var id, out var reason) ? id : throw new ArgumentException(reason, nameof(text));

    /// <summary>
    /// 文件引用身份（<c>file:&lt;slug&gt;</c>）：slug 由 root 相对路径派生（去扩展名、段间 <c>-</c>、小写），
    /// 因此**不含盘符与路径分隔符**（F4：位置不参与身份）。
    /// </summary>
    public static ReferenceId ForFile(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new ArgumentException("文件引用路径为空（RD4）", nameof(relativePath));
        }

        var normalized = relativePath.Replace('\\', '/').Trim('/');
        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Length == 0)
        {
            throw new ArgumentException($"'{relativePath}' 不是可派生的相对路径（RD4）", nameof(relativePath));
        }

        var last = segments[^1];
        var dot = last.LastIndexOf('.');
        if (dot > 0)
        {
            segments[^1] = last[..dot];
        }

        var slug = string.Join("-", segments);
        var sanitized = new System.Text.StringBuilder(slug.Length);
        foreach (var ch in slug)
        {
            sanitized.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' ? char.ToLowerInvariant(ch) : '-');
        }

        var result = sanitized.ToString().Trim('-');
        if (string.IsNullOrWhiteSpace(result))
        {
            throw new ArgumentException($"'{relativePath}' 派生不出稳定 slug（RD4）", nameof(relativePath));
        }

        return Create("file", result);
    }

    /// <inheritdoc />
    public override string ToString() => $"{Kind}:{Slug}";

    private static string? ValidateComponent(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return $"{name} 为空（引用身份不可判定；RD4）";
        }

        var trimmed = value.Trim();
        if (trimmed.IndexOfAny(ForbiddenChars) >= 0)
        {
            return $"{name}='{trimmed}' 含路径/盘符成分（禁 '/' '\\' ':'；RD4）";
        }

        if (trimmed.Contains("..", StringComparison.Ordinal))
        {
            return $"{name}='{trimmed}' 含 '..'（RD4）";
        }

        if (trimmed.Any(char.IsWhiteSpace))
        {
            return $"{name}='{trimmed}' 含空白（RD4）";
        }

        return null;
    }
}
