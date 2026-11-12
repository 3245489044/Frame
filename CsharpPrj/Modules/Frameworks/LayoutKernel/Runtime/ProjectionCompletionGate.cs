#nullable enable

using System;
using System.Collections.Generic;

namespace LayoutKernel.Runtime;

/// <summary>
/// 「报告必须滞后于投影」的通用时序闸门（唯一实现，供所有需要对照几何结果的断言复用）。
/// <para>为什么需要：布局重算只写入中间产物，实体拿到 <c>ComputedLayout</c> 是在<b>投影</b>阶段。
/// 在重算内部就地上报收敛结论，等价于「拿投影前的空结果去断言投影结果」——必然 missing=全部，
/// 于是每次启动都恒红一条 WARNING，把真实违规淹掉（2026-11-12 日志 15-37 行实证）。</para>
/// <para>用法：重算结束时把该趟代次记进待上报条目；投影完成时 <see cref="MarkProjected"/> 推进；
/// 上报前用 <see cref="IsSatisfied"/> 判定，未满足就延后（不落违规日志）。</para>
/// <para>线程：布局为 UI 单线程消费，内部仍加锁，避免测试并行时读脏。</para>
/// </summary>
public sealed class ProjectionCompletionGate
{
    private readonly Dictionary<string, long> _projectedEpoch = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    /// <summary>标记该 scope 的投影已完成（等价于把已投影代次推进到指定代次）。</summary>
    public void MarkProjected(string? scope, long epoch)
    {
        var key = scope ?? string.Empty;
        lock (_lock)
        {
            if (!_projectedEpoch.TryGetValue(key, out var current) || epoch > current)
                _projectedEpoch[key] = epoch;
        }
    }

    /// <summary>
    /// 读取该 scope 已投影代次（诊断用：延后记录必须能直接答「闸门卡在哪个代次」，
    /// 否则无法从日志区分「闸门生效」与「闸门未接线」）。
    /// </summary>
    public bool TryGetProjectedEpoch(string? scope, out long epoch)
    {
        var key = scope ?? string.Empty;
        lock (_lock)
        {
            return _projectedEpoch.TryGetValue(key, out epoch);
        }
    }

    /// <summary>报告是否已具备「投影已完成」的前提。未登记投影时返回 false（闸门未放行）。</summary>
    public bool IsSatisfied(string? scope, long? epoch)
    {
        if (epoch is null) return true;

        var key = scope ?? string.Empty;
        lock (_lock)
        {
            return _projectedEpoch.TryGetValue(key, out var projected) && projected >= epoch.Value;
        }
    }
}
