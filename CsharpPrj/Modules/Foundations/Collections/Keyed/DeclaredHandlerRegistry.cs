#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Foundations.Collections.Keyed;

/// <summary>声明集与注册集的覆盖面差集（结构事实；供装配期判据与诊断）。</summary>
/// <param name="Declared">声明面给出的 id 集（去重后按声明序）。</param>
/// <param name="Registered">实际注册的 id 集（注册序）。</param>
/// <param name="Skipped">显式声明「有声明但无实现」的 id 集。</param>
public sealed record RegistryCoverage(
    IReadOnlyList<string> Declared,
    IReadOnlyList<string> Registered,
    IReadOnlyList<string> Skipped)
{
    /// <summary>声明了却既未注册也未显式跳过（禁静默缺实现）。</summary>
    public IReadOnlyList<string> Uncovered { get; } = Declared
        .Where(id => !Registered.Contains(id, StringComparer.Ordinal)
                     && !Skipped.Contains(id, StringComparer.Ordinal))
        .ToArray();

    /// <summary>注册了却未出现在声明面（禁游离实现）。</summary>
    public IReadOnlyList<string> Undeclared { get; } = Registered
        .Where(id => !Declared.Contains(id, StringComparer.Ordinal))
        .ToArray();

    /// <summary>两侧差集均为空。</summary>
    public bool IsComplete => Uncovered.Count == 0 && Undeclared.Count == 0;
}

/// <summary>
/// 声明 id → 实现注册表（通用件）：补 <see cref="KeyedDispatcher{TService}"/> 缺的
/// 「注册面 + 封存 + 覆盖面判据」另一半。
/// <para>纪律：</para>
/// <list type="bullet">
/// <item>同 id 重复注册、空表封存、封存后再注册 ⇒ 装配期 fail-fast（禁静默覆盖）。</item>
/// <item>查表未命中 ⇒ false（不伪造默认实现；调用方自行给显式空态）。</item>
/// <item>覆盖面判据只吃调用方传入的声明集（本层零 IO、零文件枚举）。</item>
/// </list>
/// </summary>
/// <typeparam name="THandler">实现句柄类型（委托或服务对象）。</typeparam>
public sealed class DeclaredHandlerRegistry<THandler> where THandler : class
{
    private readonly Dictionary<string, THandler> _handlers = new(StringComparer.Ordinal);
    private readonly List<string> _order = new();
    private bool _sealed;

    /// <summary>已封存（封存后注册 ⇒ 抛）。</summary>
    public bool IsSealed => _sealed;

    /// <summary>注册一条实现（同 id 重复 ⇒ 抛）。</summary>
    /// <param name="id">声明面 id（非空白）。</param>
    /// <param name="handler">实现句柄（非 null）。</param>
    public void Register(string id, THandler handler)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("声明 id 不得为空（每条实现必须有声明身份）", nameof(id));
        }

        ArgumentNullException.ThrowIfNull(handler);
        if (_sealed)
        {
            throw new InvalidOperationException($"注册表已封存，禁止再注册：{id}");
        }

        if (!_handlers.TryAdd(id, handler))
        {
            throw new InvalidOperationException($"声明 id 重复：{id}（每 id 恰一个实现）");
        }

        _order.Add(id);
    }

    /// <summary>封存注册面（之后注册 ⇒ 抛；空表 ⇒ 抛，防装配面坍缩）。</summary>
    public void Seal()
    {
        if (_handlers.Count == 0)
        {
            throw new InvalidOperationException("注册表为空（装配面坍缩：至少一个实现）");
        }

        _sealed = true;
    }

    /// <summary>按声明 id 取实现；未注册/空白 id ⇒ false（不伪造）。</summary>
    /// <param name="id">声明面 id。</param>
    /// <param name="handler">命中的实现（未命中为 null）。</param>
    public bool TryResolve(string? id, out THandler handler)
    {
        if (!string.IsNullOrWhiteSpace(id) && _handlers.TryGetValue(id!, out var found))
        {
            handler = found;
            return true;
        }

        handler = null!;
        return false;
    }

    /// <summary>已注册 id（注册序；只读快照）。</summary>
    public IReadOnlyList<string> Ids => _order.AsReadOnly();

    /// <summary>
    /// 覆盖面判据：声明集 == 注册集 ∪ 跳过集（两侧差集为空才算闭合）。
    /// <para>空声明集不得当作通过（禁「0 命中即绿」）：调用方须先用正对照证明扫描面存活。</para>
    /// </summary>
    /// <param name="declared">声明面 id 集。</param>
    /// <param name="skip">显式登记「声明存在但无实现」的 id 集。</param>
    public RegistryCoverage EnsureCoveredBy(IEnumerable<string> declared, IEnumerable<string> skip)
    {
        ArgumentNullException.ThrowIfNull(declared);
        ArgumentNullException.ThrowIfNull(skip);

        var declaredIds = Normalize(declared);
        var skipIds = Normalize(skip);
        if (declaredIds.Count == 0)
        {
            throw new InvalidOperationException("声明集为空（覆盖面不可判：须至少一条声明）");
        }

        return new RegistryCoverage(declaredIds, Ids, skipIds);
    }

    private static IReadOnlyList<string> Normalize(IEnumerable<string> source)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<string>();
        foreach (var id in source)
        {
            if (string.IsNullOrWhiteSpace(id) || !seen.Add(id)) continue;
            list.Add(id);
        }

        return list;
    }
}
