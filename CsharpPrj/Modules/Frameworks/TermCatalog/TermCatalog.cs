using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Frameworks.Terms;

/// <summary>
/// 词表目录：域 → 有序词项的只读视图。
/// <para>
/// 构筑期校验：空域名 / 域重名 / 域内 id 重复 ⇒ 抛 <see cref="InvalidOperationException"/>。
/// 「同值未登记 cross-ref」**不抛**（同值可能由调用方后补 cross-ref），改由
/// <see cref="FindUnexplainedDuplicates"/> 显式暴露（禁静默忽略）。
/// </para>
/// </summary>
public sealed class TermCatalog
{
    private readonly Dictionary<string, TermDomain> _domains;

    /// <summary>空目录（无受控词表；守卫对空目录不产出 finding，空真须由调用方断言目录非空）。</summary>
    public static TermCatalog Empty { get; } = new(Array.Empty<TermDomain>());

    public TermCatalog(IEnumerable<TermDomain> domains)
    {
        _domains = new Dictionary<string, TermDomain>(StringComparer.Ordinal);
        if (domains is null)
            return;

        foreach (var domain in domains)
        {
            if (domain is null)
                continue;
            if (string.IsNullOrWhiteSpace(domain.Name))
                throw new InvalidOperationException("词域名称不能为空。");
            if (_domains.ContainsKey(domain.Name))
                throw new InvalidOperationException($"词域重复：{domain.Name}");
            EnsureUniqueIds(domain);
            _domains.Add(domain.Name, domain);
        }
    }

    /// <summary>已登记域名（Ordinal 升序，保证两次取数同序）。</summary>
    public IReadOnlyList<string> DomainNames
        => _domains.Keys.OrderBy(name => name, StringComparer.Ordinal).ToList();

    /// <summary>域内词项（按 id 的 Ordinal 升序）；未知域返回空表（不抛）。</summary>
    public IReadOnlyList<Term> Terms(string domain)
        => domain is not null && _domains.TryGetValue(domain, out var found)
            ? found.Terms.OrderBy(term => term.Id, StringComparer.Ordinal).ToList()
            : Array.Empty<Term>();

    /// <summary>按 id 取词（找不到返回 false 且 out 为 null 占位）。</summary>
    public bool TryGet(string domain, string id, out Term? term)
    {
        term = null;
        if (string.IsNullOrEmpty(id) || domain is null || !_domains.TryGetValue(domain, out var found))
            return false;

        foreach (var item in found.Terms)
        {
            if (string.Equals(item.Id, id, StringComparison.Ordinal))
            {
                term = item;
                return true;
            }
        }
        return false;
    }

    /// <summary>按值取词（同值异义时返回多项；空表 = 该域无此值）。</summary>
    public IReadOnlyList<Term> FindByValue(string domain, string? value)
    {
        if (string.IsNullOrEmpty(value) || domain is null || !_domains.TryGetValue(domain, out var found))
            return Array.Empty<Term>();

        var comparer = found.CaseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        return found.Terms
            .Where(term => comparer.Equals(term.Value, value))
            .OrderBy(term => term.Id, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>域内是否存在该值（守卫判定的最小原语）。</summary>
    public bool ContainsValue(string domain, string? value)
        => FindByValue(domain, value).Count > 0;

    /// <summary>
    /// 列出「同值且 cross-ref 未互相登记」的组（每项为一句可读违规描述）。
    /// 判据：同值组的每个成员都必须在 <see cref="Term.CrossRefs"/> 里列全其余成员 id，否则视为未登记的重复。
    /// </summary>
    public IReadOnlyList<string> FindUnexplainedDuplicates(string domain)
    {
        var violations = new List<string>();
        if (domain is null || !_domains.TryGetValue(domain, out var found))
            return violations;

        var comparer = found.CaseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        foreach (var group in found.Terms.GroupBy(term => term.Value, comparer))
        {
            var members = group.OrderBy(term => term.Id, StringComparer.Ordinal).ToList();
            if (members.Count < 2)
                continue;

            var unexplained = members
                .Where(term => members.Any(other =>
                    !ReferenceEquals(other, term) &&
                    !(term.CrossRefs ?? Array.Empty<string>()).Contains(other.Id, StringComparer.Ordinal)))
                .Select(term => term.Id)
                .ToList();
            if (unexplained.Count == 0)
                continue;

            violations.Add(
                $"词域 {found.Name}：值 '{group.Key}' 被 [{string.Join(", ", members.Select(m => m.Id))}] 共用，" +
                $"但 [{string.Join(", ", unexplained)}] 未登记 cross-ref。");
        }
        return violations;
    }

    private static void EnsureUniqueIds(TermDomain domain)
    {
        if (domain.Terms is null)
            throw new InvalidOperationException($"词域 {domain.Name} 的词项集合为空引用。");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var term in domain.Terms)
        {
            if (term is null)
                throw new InvalidOperationException($"词域 {domain.Name} 含空词项。");
            if (string.IsNullOrWhiteSpace(term.Id))
                throw new InvalidOperationException($"词域 {domain.Name} 含空词 id。");
            if (!seen.Add(term.Id))
                throw new InvalidOperationException($"词域 {domain.Name} 的 id 重复：{term.Id}");
        }
    }
}
