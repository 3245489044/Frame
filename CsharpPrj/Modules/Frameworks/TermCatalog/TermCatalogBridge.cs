using System;
using System.Collections.Generic;
using System.Reflection;

namespace Modules.Frameworks.Terms;

/// <summary>
/// 常量类反射桥：<c>public const string</c> 字段 → <see cref="TermDomain"/>。
/// <para>
/// 口径：常量类是唯一真源，目录只是投影（禁在别处另抄一份词值）。
/// 排序：按字段名 Ordinal 升序（两次取数同序，保证对账可复算）。
/// 非 const 的 public static 字符串字段（<c>static readonly</c>）**显式计入 skipped**，禁静默跳过。
/// </para>
/// </summary>
public static class TermCatalogBridge
{
    /// <summary>反射一个常量类为词域（等价于 <see cref="FromConstType(Type,string,out int,string?)"/> 丢弃 skipped 计数）。</summary>
    public static TermDomain FromConstType(Type constType, string domainName, string? note = null)
        => FromConstType(constType, domainName, out _, note);

    /// <summary>反射一个常量类为词域，并给出被跳过的非 const 公共静态字符串字段数。</summary>
    public static TermDomain FromConstType(Type constType, string domainName, out int skippedNonConst, string? note = null)
    {
        if (constType is null)
            throw new ArgumentNullException(nameof(constType));
        if (string.IsNullOrWhiteSpace(domainName))
            throw new ArgumentException("词域名称不能为空。", nameof(domainName));

        var terms = new List<Term>();
        var skipped = 0;

        foreach (var field in constType.GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.FieldType != typeof(string))
                continue;

            if (field.IsLiteral && field.GetRawConstantValue() is string value)
            {
                terms.Add(new Term(field.Name, value, note));
                continue;
            }

            skipped++;
        }

        terms.Sort((left, right) => string.CompareOrdinal(left.Id, right.Id));
        skippedNonConst = skipped;
        return new TermDomain(domainName, terms);
    }
}
