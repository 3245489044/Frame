#nullable enable

using System;
using System.Collections.Generic;

namespace Strategy.SurfaceHosting.Posting;

/// <summary>投递结果三态（＋合并态）：失败必须可归因，不得静默吞掉。</summary>
public enum PostOutcome
{
    /// <summary>已投递到目标线程（异步执行）。</summary>
    Posted = 0,

    /// <summary>同键已有一拍在队，本次按尾随合并丢弃（目标侧最终只执行一次）。</summary>
    Merged = 1,

    /// <summary>目标已释放/正在释放：未投递。</summary>
    RejectedNotAlive = 2,

    /// <summary>目标句柄未创建（无消息队列可投）：未投递。</summary>
    RejectedNoHandle = 3,

    /// <summary>投递瞬间目标销毁/消息泵不可用：异常已归因。</summary>
    Faulted = 4,
}

/// <summary>一次投递的结果（<see cref="Failure"/> 是对外可读的原因码，成功/合并为 null）。</summary>
public readonly record struct PostResult(PostOutcome Outcome, string? Failure)
{
    /// <summary>是否已进入目标线程队列（合并态也算「已有拍在队」）。</summary>
    public bool Accepted => Outcome is PostOutcome.Posted or PostOutcome.Merged;

    /// <summary>是否被拒绝（未投递）。</summary>
    public bool Rejected => Outcome is PostOutcome.RejectedNotAlive
        or PostOutcome.RejectedNoHandle
        or PostOutcome.Faulted;

    /// <summary>成功投递。</summary>
    public static readonly PostResult Posted = new(PostOutcome.Posted, null);

    /// <summary>同键合并（本次未投递，等已在队的一拍执行）。</summary>
    public static readonly PostResult Merged = new(PostOutcome.Merged, null);

    /// <summary>目标不可用。</summary>
    public static PostResult NotAlive(string failure) => new(PostOutcome.RejectedNotAlive, failure);

    /// <summary>句柄未创建。</summary>
    public static PostResult NoHandle(string failure) => new(PostOutcome.RejectedNoHandle, failure);

    /// <summary>投递抛错。</summary>
    public static PostResult FaultedWith(string failure) => new(PostOutcome.Faulted, failure);
}

/// <summary>
/// 安全投递端口（载体无关）：存活检查 → 投递 → 失败归因收敛为三态结果。
/// <para>唯一实现语义由 L2 载体提供；本接口只规定「失败必须给原因码」与
/// 「同键只保留一次」（<see cref="PostTail"/>）。</para>
/// </summary>
public interface IUiPost<in TTarget> where TTarget : class
{
    /// <summary>投递一次（不去重）。</summary>
    /// <param name="target">目标载体。</param>
    /// <param name="action">要执行的动作。</param>
    /// <param name="reason">原因码（失败归因/诊断用，不参与控制流）。</param>
    PostResult Post(TTarget target, Action action, string reason);

    /// <summary>
    /// 按键尾随合并投递：同 <paramref name="key"/> 在上一拍执行前只保留一次；
    /// 被合并的调用返回 <see cref="PostOutcome.Merged"/>。
    /// </summary>
    PostResult PostTail(TTarget target, string key, Action action, string reason);
}

/// <summary>
/// 键化尾随合并闸（纯逻辑，无载体类型）：与 <c>LogEmissionGate</c> 的「限频」不同，
/// 这里合并的是**待执行动作**——同键未执行完之前不再入队第二次。
/// </summary>
public sealed class KeyedPostGate
{
    private readonly object _gate = new();
    private readonly HashSet<string> _queued = new(StringComparer.Ordinal);

    /// <summary>尝试占位；返回 false ⇒ 同键已在队（本次应合并）。</summary>
    public bool TryEnter(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        lock (_gate) return _queued.Add(key);
    }

    /// <summary>释放占位（动作执行完/投递失败时调用，幂等）。</summary>
    public void Exit(string key)
    {
        if (string.IsNullOrEmpty(key)) return;
        lock (_gate) _queued.Remove(key);
    }

    /// <summary>当前在队的键数（诊断）。</summary>
    public int PendingCount
    {
        get { lock (_gate) return _queued.Count; }
    }

    /// <summary>清空全部占位（载体收口时调用：未执行的动作不会再回来）。</summary>
    public void Clear()
    {
        lock (_gate) _queued.Clear();
    }
}
