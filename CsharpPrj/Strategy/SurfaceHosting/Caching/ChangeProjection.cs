#nullable enable

using System;
using System.Collections.Generic;

namespace Strategy.SurfaceHosting.Caching;

/// <summary>
/// 一次采集通道的**变更投影**（派生自控件级脏，不是第二套脏集）。
/// <para><see cref="All"/> = 全量（首帧/窗口几何或 DPI 变化）；否则 <see cref="Changed"/> 为
/// 本次通道新增或重算的键，<see cref="Removed"/> 为本次通道消失的键。</para>
/// </summary>
public readonly struct ChangeProjection
{
    /// <summary>全量投影。</summary>
    public static readonly ChangeProjection Full =
        new(true, Array.Empty<string>(), Array.Empty<string>());

    public ChangeProjection(
        bool all,
        IReadOnlyCollection<string> changed,
        IReadOnlyCollection<string> removed)
    {
        All = all;
        Changed = changed ?? Array.Empty<string>();
        Removed = removed ?? Array.Empty<string>();
    }

    /// <summary>是否全量。</summary>
    public bool All { get; }

    /// <summary>新增或重算的键。</summary>
    public IReadOnlyCollection<string> Changed { get; }

    /// <summary>消失的键。</summary>
    public IReadOnlyCollection<string> Removed { get; }

    /// <summary>元组解构（保持既有调用点/测试的 <c>var (all, changed, removed) = ...</c> 写法）。</summary>
    public void Deconstruct(
        out bool all,
        out IReadOnlyCollection<string> changed,
        out IReadOnlyCollection<string> removed)
    {
        all = All;
        changed = Changed;
        removed = Removed;
    }
}
