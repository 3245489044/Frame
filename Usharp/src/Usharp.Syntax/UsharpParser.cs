using Plate.DslMethod;
using Plate.DslMethod.Logic;
using Plate.DslMethod.Model;
using Plate.DslMethod.Parsing;

namespace Usharp.Syntax;

/// <summary>
/// Usharp 语法入口（薄包，零自有行解析）：文本 → <see cref="DslDocument"/>。
/// 复用 <see cref="DslParser"/>（作用域由调用方给出：编译期 = 核心 ∪ 已装载包；缺省 = 本包全量
/// <see cref="UsharpPrefixes.Scope"/>）与 <see cref="DslIndex"/>（符号索引 + 反向引用）。
/// </summary>
public static class UsharpParser
{
    /// <summary>Usharp 默认库标识（符号索引键 <c>lib::STYP::name</c> 的 lib 段）。</summary>
    public const string DefaultLib = "ushar";

    /// <summary>解析一段 Usharp 文本（作用域 = 本包全量前缀，兼容入口）。</summary>
    public static DslDocument Parse(string text, string sourceFile, string lib = DefaultLib)
        => Parse(text, sourceFile, lib, UsharpPrefixes.Scope);

    /// <summary>按指定前缀作用域解析（编译期按已装载包构造作用域，未装载的前缀不被识别）。</summary>
    public static DslDocument Parse(string text, string sourceFile, string lib, DslPrefixSet scope)
    {
        // 字段表自检（全表消费点）：空表/空键/Enum 无词表即抛，禁带病解析。
        UsharpDeclCatalog.EnsureValid();

        var document = DslParser.Parse(text, sourceFile, lib, scope);
        UsharpLineReader.BindContinuationLineNumbers(document, text);
        return document;
    }

    /// <summary>本包作用域内已注册前缀数（结构计数；门禁/自检用）。</summary>
    public static int PrefixCount => UsharpPrefixes.Scope.OrderedPrefixes.Count;

    /// <summary>
    /// 全部已注册前缀均可在作用域内解析（**全量**，不再只抽查 5 个）。
    /// 缺失即语言面未接线；数量与 <c>PrefixCount</c> 同源。
    /// </summary>
    public static bool PrefixesRegistered()
    {
        var prefixes = UsharpPrefixes.Scope.OrderedPrefixes;
        if (prefixes.Count < 41) return false;
        foreach (var definition in prefixes)
        {
            if (UsharpPrefixes.Scope.Find(definition.Prefix) is null) return false;
        }

        return true;
    }
}
