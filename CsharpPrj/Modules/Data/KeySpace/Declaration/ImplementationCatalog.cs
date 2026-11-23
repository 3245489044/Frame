using System;
using System.Collections.Generic;

namespace Modules.Declaration;

/// <summary>
/// 实现目录：已注册函数名集合 + 各函数的实现产出键集合（实现侧唯一声明来源）。
/// <para>兼容入口（dep）：单签名模型保留为薄适配，内部委托 <see cref="ImplementationKeyIndex"/>；
/// 同名多签名不再覆盖 —— 注册期由 <c>FunctionRegistrar.FreezeDeclared</c> 调 R4
/// （<c>decl.duplicate-impl</c>）判出并 fail-fast。</para>
/// <para>唯一签名出口 = <see cref="TryGetUniqueProduced"/>；全签名面读 <see cref="Index"/>。</para>
/// </summary>
public sealed class ImplementationCatalog
{
    private readonly HashSet<string> _registered;
    private readonly ImplementationKeyIndex _index;

    public ImplementationCatalog(
        IEnumerable<string>? registeredFunctions,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? producedPorts)
    {
        _registered = new HashSet<string>(StringComparer.Ordinal);
        if (registeredFunctions != null)
        {
            foreach (var name in registeredFunctions)
            {
                if (!string.IsNullOrWhiteSpace(name)) _registered.Add(name.Trim());
            }
        }

        _index = ImplementationKeyIndex.From(producedPorts);
    }

    public static ImplementationCatalog Empty { get; } =
        new(Array.Empty<string>(), new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal));

    public IReadOnlyCollection<string> RegisteredFunctions => _registered;

    /// <summary>多维签名索引（新消费方直接读此处；旧入口仅取唯一签名）。</summary>
    public ImplementationKeyIndex Index => _index;

    public bool IsRegistered(string function)
        => !string.IsNullOrWhiteSpace(function) && _registered.Contains(function.Trim());

    /// <summary>
    /// 唯一签名出口：单签名 ⇒ 返回其产出键；零签名（未登记）或多签名（冲突）⇒ false。
    /// <para>契约区分：本方法只回答「唯一签名」这一问；全签名面读 <see cref="Index"/> 的
    /// <see cref="ImplementationKeyIndex.Signatures"/>。多签名不取其一（取任一签名都是丢弃事实），
    /// 冲突由 R4（<c>decl.duplicate-impl</c>）在注册面冻结时判出。</para>
    /// </summary>
    public bool TryGetUniqueProduced(string function, out IReadOnlyList<string> keys)
    {
        keys = Array.Empty<string>();
        if (string.IsNullOrWhiteSpace(function)) return false;

        var signatures = _index.Signatures(function);
        if (signatures.Count != 1) return false;

        keys = signatures[0].Produced;
        return true;
    }
}
