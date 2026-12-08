using Modules.Parsing.Keys;

namespace Usharp.Syntax;

/// <summary>
/// 单行 <c>k=v</c> 切分结果（只做切分，不做 winner、不做值处理）。
/// </summary>
/// <param name="Key">去空白后的键；<see cref="IsBad"/> 为 true 时可能为空串。</param>
/// <param name="Value">去空白后的值；坏行时为整行残余。</param>
/// <param name="IsBad">是否不可归位：无 <c>=</c> / <c>=</c> 起首 / 空键。</param>
public readonly record struct UsharpKeyValueLine(string Key, string Value, bool IsBad)
{
    /// <summary>坏行空值（键空、值空、坏标记 true）。</summary>
    public static UsharpKeyValueLine Bad { get; } = new(string.Empty, string.Empty, true);
}

/// <summary>
/// 续行 <c>k=v</c> 的**唯一切分口径**：按首个 <c>=</c> 切段，键/值各自去空白。
/// <para>
/// 归一现状 4 份手写切分（<see cref="UsharpContinuation"/>、<see cref="UsharpDeclarationBody"/> body 分支、
/// <see cref="UsharpValueParser"/> 记录块、<see cref="UsharpRuleDecl"/> 路径分支）；本类只负责「切成什么」，
/// 谁赢、值如何解析（Raw / Typed / PathTree）交由各调用方既有策略。
/// </para>
/// <para>坏行口径与 <see cref="StrictKeyValueArguments.Parse"/> 一致：<c>eq &lt;= 0</c> 或键为空 ⇒ 坏段。</para>
/// </summary>
public static class UsharpKeyValueLineParser
{
    /// <summary>切分一行；<paramref name="raw"/> 为 null/空白 ⇒ 坏行。</summary>
    public static UsharpKeyValueLine Split(string? raw)
    {
        var line = (raw ?? string.Empty).Trim();
        if (line.Length == 0) return UsharpKeyValueLine.Bad;

        var eq = line.IndexOf('=');
        if (eq <= 0) return UsharpKeyValueLine.Bad;

        var key = line[..eq].Trim();
        if (key.Length == 0) return UsharpKeyValueLine.Bad;

        var value = line[(eq + 1)..].Trim();
        return new UsharpKeyValueLine(key, value, false);
    }
}
