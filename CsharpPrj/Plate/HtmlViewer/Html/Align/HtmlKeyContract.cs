#nullable enable

using System;
using System.Collections.Generic;
using UiBackend.Abstractions;

namespace UiBackend.Html;

/// <summary>
/// 键契约（KeyContract）——把 <see cref="HtmlKeyGuard"/> 从「<c>&lt;details&gt;</c> 有没有键」升级为
/// **同父身份键唯一 + 具名锚全局唯一**（判据本体 = <see cref="KeyPathGuard.FindAll"/>，本类只做模板文本适配）：
/// 同一父级下参与对齐的稳定键（<see cref="HtmlKey.NodeKey"/>）必须唯一；<c>id</c>/<c>data-name</c> 跨父重复同样违规
/// （find-by-name 取第一个命中 ⇒ 写回落到错误节点）。重复即违规（可装配期 fail-fast 或门禁判据）。
/// <para>纯结构扫描（零领域语义、零状态），对象域 = 模板文本；判据载体 = 解析后的节点树（结构事实，非作者叙述）。</para>
/// </summary>
public static class HtmlKeyContract
{
    /// <summary>校验单个模板：返回违规描述（空 = 通过）。</summary>
    /// <remarks>
    /// 判据**单一实现** = <see cref="KeyPathGuard.FindAll"/>（同父身份键 + 全局具名锚）：
    /// 模板文本与运行期树共用同一解析器（<see cref="HtmlNodeParser"/>）与同一判据，禁第二份 seen 表（DUP-4）。
    /// </remarks>
    public static IReadOnlyList<string> ValidateTemplate(string templateName, string? html)
    {
        var violations = new List<string>();
        if (string.IsNullOrEmpty(html)) return violations;
        var root = HtmlNodeParser.Parse(html);
        foreach (var conflict in KeyPathGuard.FindAll(root))
        {
            var kind = conflict.StartsWith("anchor:", StringComparison.Ordinal) ? "具名锚冲突" : "同父键冲突";
            violations.Add($"{templateName}: {kind} [{conflict}] —— 身份键同父唯一 / 具名锚全局唯一");
        }
        return violations;
    }

    /// <summary>校验整套模板：同父唯一性 + 既有稳定键存在性（<see cref="HtmlKeyGuard"/> 判据保留）。</summary>
    public static IReadOnlyList<string> ValidateAll(IReadOnlyDictionary<string, string>? templates)
    {
        var all = new List<string>();
        if (templates is null) return all;
        foreach (var kv in templates)
            all.AddRange(ValidateTemplate(kv.Key, kv.Value));
        all.AddRange(HtmlKeyGuard.ValidateAll(templates));
        return all;
    }

    /// <summary>强制校验：有违规即 fail-fast（转调 <see cref="HtmlKeyGuard.Enforce(IReadOnlyList{string})"/> 单一抛出点）。</summary>
    public static void Enforce(IReadOnlyDictionary<string, string>? templates)
        => HtmlKeyGuard.Enforce(ValidateAll(templates));

    /// <inheritdoc cref="HtmlKeyGuard.Enforce(IReadOnlyList{string})"/>
    public static void Enforce(IReadOnlyList<string>? violations)
        => HtmlKeyGuard.Enforce(violations);
}
