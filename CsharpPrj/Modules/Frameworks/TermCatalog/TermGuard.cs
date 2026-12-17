using System;
using System.Collections.Generic;

namespace Modules.Frameworks.Terms;

/// <summary>一条字面量落点（扫描器产出；结构事实：文件:行 × 字面量 × 作用域键）。</summary>
public sealed record LiteralSite(string File, int Line, string Literal, string? ScopeKey = null);

/// <summary>一个受控作用域：哪些路径前缀下的字面量受哪个词域约束（未登记路径不约束）。</summary>
public sealed record TermScope(string Domain, IReadOnlyList<string> FilePathPrefixes, bool CaseSensitive = true);

/// <summary>对账结果（结构事实，不含「建议改为 X」这类推断）。</summary>
public sealed record TermFinding(string File, int Line, string Literal, string Domain, string? TermId, string Kind);

/// <summary>
/// 字面量对账守卫：判据在框架（纯函数），扫描实现由调用方注入（实现可替换、判据不可扩展）。
/// <para>
/// 语义：仅对命中 <see cref="TermScope"/> 路径前缀的字面量判定；未登记路径不约束。
/// 空目录（<see cref="TermCatalog.Empty"/>）不产出 finding（无受控词表 ⇒ 无可对账对象）。
/// </para>
/// </summary>
public static class TermGuard
{
    /// <summary>受控域内出现未登记值（裸写字面量）。</summary>
    public const string UnregisteredLiteral = "unregistered-literal";

    /// <summary>同值未登记 cross-ref（正交事实被机械合并）。</summary>
    public const string UnexplainedDuplicate = "unexplainable-duplicate";

    /// <summary>作用域指向未登记的词域（判据不可判，禁当通过）。</summary>
    public const string UnknownDomain = "unknown-domain";

    public static IReadOnlyList<TermFinding> Check(
        IEnumerable<LiteralSite> sites,
        TermCatalog catalog,
        IEnumerable<TermScope> scopes)
    {
        var findings = new List<TermFinding>();
        if (sites is null || catalog is null || scopes is null)
            return findings;
        if (catalog.DomainNames.Count == 0)
            return findings;

        var scopeList = new List<TermScope>();
        foreach (var scope in scopes)
        {
            if (scope is not null)
                scopeList.Add(scope);
        }
        if (scopeList.Count == 0)
            return findings;

        foreach (var scope in scopeList)
        {
            if (!HasDomain(catalog, scope.Domain))
            {
                findings.Add(new TermFinding("(scope)", 0, scope.Domain, scope.Domain, null, UnknownDomain));
                continue;
            }

            foreach (var violation in catalog.FindUnexplainedDuplicates(scope.Domain))
                findings.Add(new TermFinding("(catalog)", 0, violation, scope.Domain, null, UnexplainedDuplicate));
        }

        foreach (var site in sites)
        {
            if (site is null || string.IsNullOrEmpty(site.Literal))
                continue;

            foreach (var scope in scopeList)
            {
                if (!MatchesPrefix(site.File, scope))
                    continue;
                if (!HasDomain(catalog, scope.Domain))
                    continue;
                if (catalog.ContainsValue(scope.Domain, site.Literal))
                    continue;

                findings.Add(new TermFinding(
                    site.File,
                    site.Line,
                    site.Literal,
                    scope.Domain,
                    null,
                    UnregisteredLiteral));
            }
        }

        return findings;
    }

    private static bool HasDomain(TermCatalog catalog, string domain)
    {
        foreach (var name in catalog.DomainNames)
        {
            if (string.Equals(name, domain, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static bool MatchesPrefix(string file, TermScope scope)
    {
        if (string.IsNullOrEmpty(file) || scope.FilePathPrefixes is null)
            return false;

        foreach (var prefix in scope.FilePathPrefixes)
        {
            if (string.IsNullOrEmpty(prefix))
                continue;
            if (file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
