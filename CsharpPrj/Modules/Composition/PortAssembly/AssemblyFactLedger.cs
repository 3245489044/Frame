#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Composition.PortAssembly;

/// <summary>
/// 装配事实账本（唯一回查点）：按 <c>(FactKey, Scope)</c> 存储 <see cref="AssemblyFact"/>。
/// <para>同键同作用域重复登记按「后写覆盖」处理（一次运行只保留最终事实）；不同作用域互不覆盖，
/// 因此多入口/多代装配可以并排回查，而不是互相盖掉。</para>
/// <para><see cref="TryResolve"/> 接受事实自带的 <see cref="AssemblyFact.VerdictRef"/>，
/// 使裁决引用（verdictRef）从「不可绑定」变为可解析（06 F8）。</para>
/// </summary>
public sealed class AssemblyFactLedger
{
    private const char RefSeparator = '@';

    private readonly object _gate = new();
    private readonly Dictionary<(string FactKey, string Scope), AssemblyFact> _facts = new();

    /// <summary>登记（或覆盖同键同作用域的）装配事实。</summary>
    /// <param name="fact">装配事实。</param>
    public void Register(AssemblyFact fact)
    {
        ArgumentNullException.ThrowIfNull(fact);
        lock (_gate)
        {
            _facts[(fact.FactKey, fact.Scope)] = fact;
        }
    }

    /// <summary>按事实键与作用域回查。</summary>
    /// <param name="factKey">事实键（如 <see cref="AssemblyFact.Key"/>）。</param>
    /// <param name="scope">作用域。</param>
    /// <param name="fact">命中的事实；未命中为 null。</param>
    public bool TryGet(string factKey, string scope, out AssemblyFact? fact)
    {
        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(factKey)
                && !string.IsNullOrWhiteSpace(scope)
                && _facts.TryGetValue((factKey.Trim(), scope.Trim()), out var found))
            {
                fact = found;
                return true;
            }
        }

        fact = null;
        return false;
    }

    /// <summary>按 <c>factKey@scope</c> 引用回查（裁决 verdictRef 的唯一解析入口）。</summary>
    /// <param name="verdictRef">引用；形态为 <c>assembly.completeness@&lt;scope&gt;</c>。</param>
    /// <param name="fact">命中的事实；未命中为 null。</param>
    public bool TryResolve(string? verdictRef, out AssemblyFact? fact)
    {
        fact = null;
        if (string.IsNullOrWhiteSpace(verdictRef)) return false;

        var separator = verdictRef.IndexOf(RefSeparator);
        if (separator <= 0 || separator == verdictRef.Length - 1) return false;

        return TryGet(verdictRef[..separator], verdictRef[(separator + 1)..], out fact);
    }

    /// <summary>当前账本快照（按事实键 + 作用域排序；只读）。</summary>
    public IReadOnlyList<AssemblyFact> Snapshot()
    {
        lock (_gate)
        {
            return _facts.Values
                .OrderBy(static fact => fact.FactKey, StringComparer.Ordinal)
                .ThenBy(static fact => fact.Scope, StringComparer.Ordinal)
                .ToArray();
        }
    }

    /// <summary>移除指定事实（返回是否存在）。</summary>
    /// <param name="factKey">事实键。</param>
    /// <param name="scope">作用域。</param>
    public bool Remove(string factKey, string scope)
    {
        lock (_gate)
        {
            return !string.IsNullOrWhiteSpace(factKey)
                   && !string.IsNullOrWhiteSpace(scope)
                   && _facts.Remove((factKey.Trim(), scope.Trim()));
        }
    }

    /// <summary>账本中的事实条数。</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _facts.Count;
            }
        }
    }
}
