using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Share.LogicComposition.Conversion.Packs;
using Share.LogicComposition.Conversion.Validation;

namespace Usharp.Semantics;

/// <summary>
/// Usharp 域包契约：把「身份 + 诊断码段 + facet provider + 闸A 规则」绑为一个可注册单元。
/// <para>
/// 扩展内核 <see cref="IDomainPack{TModel}"/>（保留其 <see cref="GateRules"/> 语义），追加
/// <see cref="FacetProviders"/> —— 使新增领域面 = 新增一个包，零核心改动（消除 H1–H7）。
/// </para>
/// </summary>
public interface IUsharpDomainPack
{
    /// <summary>包标识（如 <c>usharp</c> / <c>agent.tool</c>）。</summary>
    string Id { get; }

    /// <summary>本包诊断码段（唯一真源声明，如 <c>US</c>）。</summary>
    IReadOnlyList<string> DiagnosticCodePrefixes { get; }

    /// <summary>facet 投影器（声明 → 领域视图；序 = 包声明序）。</summary>
    IReadOnlyList<IUsharpFacetProvider> FacetProviders { get; }

    /// <summary>闸A 规则集（执行序 = 声明序）。</summary>
    IReadOnlyList<IGateRule<UsharpGateModel>> GateRules { get; }
}

/// <summary>
/// 可选的稳定包缓存身份。配置等价的新实例应返回相同 <see cref="CacheKey"/>；
/// 含可变/未登记状态的包不应实现本接口，Host 会退化为实例弱身份或绕过共享缓存。
/// </summary>
public interface IUsharpPackCacheIdentity
{
    /// <summary>包类型 + 已排序配置的稳定身份（不含进程实例哈希）。</summary>
    string CacheKey { get; }
}

/// <summary>
/// 多包组合（消除 H6）：把多个 <see cref="IUsharpDomainPack"/> 的规则/facet 按**包声明序**拼接。
/// <para>规则执行序 = <c>packs.SelectMany(p =&gt; p.GateRules)</c> ⇒ 诊断序稳定且可预测。</para>
/// </summary>
public sealed class CompositeDomainPack : IUsharpDomainPack, IUsharpPackCacheIdentity
{
    private readonly IReadOnlyList<IUsharpDomainPack> _packs;

    public CompositeDomainPack(params IUsharpDomainPack[] packs)
        => _packs = packs ?? Array.Empty<IUsharpDomainPack>();

    /// <summary>子包集合（声明序）。</summary>
    public IReadOnlyList<IUsharpDomainPack> Packs => _packs;

    public string Id => "composite:" + string.Join("+", _packs.Select(p => p.Id));

    public string CacheKey => "composite[" + string.Join(",", _packs.Select(PackIdentity.ForCache)) + "]";

    public IReadOnlyList<string> DiagnosticCodePrefixes
        => _packs.SelectMany(p => p.DiagnosticCodePrefixes).ToArray();

    public IReadOnlyList<IUsharpFacetProvider> FacetProviders
        => _packs.SelectMany(p => p.FacetProviders).ToArray();

    public IReadOnlyList<IGateRule<UsharpGateModel>> GateRules
        => _packs.SelectMany(p => p.GateRules).ToArray();
}

/// <summary>包缓存身份辅助：稳定实现直接取 CacheKey；未实现者明确标记为易变实例。</summary>
public static class PackIdentity
{
    /// <summary>未提供稳定身份的包前缀；实例编号由 ConditionalWeakTable 维护，不使用 RuntimeHelpers.GetHashCode。</summary>
    public const string UnstablePrefix = "unstable:";

    private static readonly ConditionalWeakTable<object, PackInstanceToken> UnstableInstances = new();
    private static int _nextUnstableInstanceId;

    /// <summary>
    /// 取包的缓存身份。稳定实现返回其 CacheKey；其他引用类型返回随实例生存的弱身份编号；
    /// 装箱值类型每次返回新的 no-cache 标记，避免错误共享。
    /// </summary>
    public static string ForCache(IUsharpDomainPack pack)
    {
        if (pack is null) return "null";
        if (pack is IUsharpPackCacheIdentity identified) return identified.CacheKey;
        return ForInstance(pack);
    }

    /// <summary>取引用对象的进程内弱身份；装箱值类型每次返回新的 no-cache 标记。</summary>
    public static string ForInstance(object instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (instance.GetType().IsValueType) return "nocache:" + Guid.NewGuid().ToString("N");

        var token = UnstableInstances.GetValue(instance, static _ => new PackInstanceToken(
            Interlocked.Increment(ref _nextUnstableInstanceId)));
        return UnstablePrefix + token.Id;
    }

    private sealed class PackInstanceToken
    {
        public PackInstanceToken(int id) => Id = id;

        public int Id { get; }
    }
}
