#nullable enable

using System;
using System.Collections.Concurrent;
using System.Threading;
using Modules.Frameworks.LayoutKernel.Geometry;

namespace Modules.Frameworks.LayoutKernel.Runtime;

/// <summary>
/// 值差门控的已提交快照账本：上一次「成功重排实际采用」的几何缓存。
/// <para>合同：只在重排成功（投影完成且宿主几何未在本轮漂移）后推进一次；
/// 未就绪 / 退避 / 异常一律不推进，否则「缓存先推进、后续不执行」会让一次未执行的变化永久失去信号。</para>
/// </summary>
public sealed class LayoutGeometryGate
{
    private readonly ConcurrentDictionary<string, GeometrySnapshot> _committed =
        new(StringComparer.OrdinalIgnoreCase);

    private long _advanceCount;

    /// <summary>已提交几何（null = 从未成功推进）。</summary>
    public GeometrySnapshot? GetCommitted(string scope)
        => _committed.TryGetValue(scope, out var snapshot) ? snapshot : null;

    /// <summary>已提交几何读取（false = 从未成功推进；out 为 default）。</summary>
    public bool TryGetCommitted(string scope, out GeometrySnapshot snapshot)
        => _committed.TryGetValue(scope, out snapshot);

    /// <summary>
    /// 唯一推进点：只有「本次几何确实参与了成功重算」才写缓存。
    /// </summary>
    /// <returns>true = 提交值与上次缓存不同（几何确实前进）；false = 无效快照或与原值相同。</returns>
    public bool Advance(string scope, GeometrySnapshot? snapshot)
    {
        if (snapshot is not { IsValid: true } current)
            return false;

        bool changed = !_committed.TryGetValue(scope, out var previous) || previous.Changed(in current);
        _committed[scope] = current;
        if (changed)
            Interlocked.Increment(ref _advanceCount);
        return changed;
    }

    /// <summary>缓存成功推进次数（诊断：未执行却推进由「Blocked 重排后必须为 0」覆盖）。</summary>
    public long AdvanceCount => Interlocked.Read(ref _advanceCount);

    /// <summary>重置单 scope 缓存（注册/销毁路径）。</summary>
    public void Reset(string scope) => _committed.TryRemove(scope, out _);

    public void Clear() => _committed.Clear();
}
