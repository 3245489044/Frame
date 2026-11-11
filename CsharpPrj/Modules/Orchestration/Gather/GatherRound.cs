#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Gather;

/// <summary>
/// 一轮（一个阶段）内的共享构建槽 —— **框架契约**：同一 key 的构建结果在轮内唯一。
/// <para>
/// 用途：同一阶段里多个 need 是同一份重产物的不同切片（如 <c>surface-plan</c> 与
/// <c>surface-degradations</c>），应共享一次构建，而不是各建一次。
/// </para>
/// <para>
/// 生命周期边界 = <see cref="GatherHub.GatherAsync"/> 的一次调用（一个阶段）；
/// 轮结束即失效，**禁跨轮复用**（跨拍复用只允许走 need 的 <c>Reusable</c> 声明）。
/// 这与 Hub 既有快照的并发假设一致：一个 Hub 实例同一时刻只跑一轮。
/// </para>
/// </summary>
public sealed class GatherRound
{
    private readonly object _gate = new();
    private readonly Dictionary<string, object> _values = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _builds = new(StringComparer.Ordinal);

    /// <summary>本轮全部 key 的实际构建次数之和（证据：多切片共享 ⇒ 恒等于不同 key 的个数）。</summary>
    public int Builds
    {
        get
        {
            lock (_gate)
            {
                var total = 0;
                foreach (var count in _builds.Values) total += count;
                return total;
            }
        }
    }

    /// <summary>
    /// 取本轮 key 的唯一值：已构建 ⇒ 直接返回同一实例；未构建 ⇒ 调用 <paramref name="build"/> 一次并记账。
    /// </summary>
    /// <typeparam name="T">产物类型（引用类型，便于「同实例」可判定）。</typeparam>
    /// <param name="key">轮内唯一键（须带模块前缀，避免跨模块撞键）。</param>
    /// <param name="build">构建函数（仅该 key 首次调用时执行）。</param>
    public T GetOrBuild<T>(string key, Func<T> build)
        where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(build);

        lock (_gate)
        {
            if (_values.TryGetValue(key, out var cached)) return (T)cached;

            var value = build() ?? throw new InvalidOperationException(
                $"共享构建 '{key}' 返回 null（轮内共享要求产物非空）");
            _values[key] = value;
            _builds.TryGetValue(key, out var previous);
            _builds[key] = previous + 1;
            return value;
        }
    }

    /// <summary>本轮 key 的实际构建次数（未构建 ⇒ 0）。</summary>
    /// <param name="key">轮内唯一键。</param>
    public int BuildCountOf(string key)
    {
        lock (_gate)
        {
            return _builds.TryGetValue(key, out var count) ? count : 0;
        }
    }
}

/// <summary>
/// 轮内共享的消费方（可选接口）：实现后，Hub 在每个阶段开始前注入本轮 <see cref="GatherRound"/>。
/// <para>
/// 为什么是钩子而不是「Hub 把同阶段结果塞进 producer 签名」：producer 签名
/// （<c>GatherNeedSpec × CancellationToken → object?</c>）由注册表闭合校验（SingleImplementation）锁定，
/// 改签名会波及全部模块的 <c>ProvideFor</c>；钩子是纯增量（未实现者零改动）。
/// </para>
/// <para>
/// **不实现本接口 = 显式不参与轮次语义**（不是遗漏）：多数模块的一次 need 就是一次独立取数，无切片可共享。
/// 已自持更宽作用域槽的模块也不实现，避免两套生命周期打架 —— 例：
/// <c>SurfacePlanGatherModule</c> 用渲染器的帧作用域槽（跨阶段到 compose 仍要读），
/// 其构建仲裁发生在帧内，不在阶段轮内。
/// </para>
/// <para>实现纪律：<see cref="BeginRound"/> 必须真的参与共享（或像 <c>CompositeGatherModule</c> 那样向下转发），
/// 禁「空实现 + TODO」——空实现会让调用方以为已共享，实际仍在重复构建。</para>
/// </summary>
public interface IGatherRoundAware
{
    /// <summary>阶段开始：注入本轮共享槽（上一轮的值随旧槽失效）。</summary>
    /// <param name="round">本轮共享槽（非空）。</param>
    void BeginRound(GatherRound round);
}
