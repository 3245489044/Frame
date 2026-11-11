#nullable enable

using System;
using System.Threading.Tasks;

namespace TConfig.Abstractions;

/// <summary>
/// UI 线程调度唯一契约（2026-11-11 A 线）。
/// <para><b>Post</b>：异步投递，调用方立即返回。<b>无论调用方是否已在 UI 线程，都必须真正进入消息队列</b>，
/// 禁止内联执行——内联会让上游的 <c>await</c> / 相位让点失效（「看起来异步、实际同步」）。
/// 需要「当前就在 UI 线程且必须同步完成」的调用点，显式改用 <see cref="PostInline"/> 并写明安全性理由。</para>
/// <para><b>Send</b>：同步封送。UI 线程直接执行；非 UI 线程投递并等待 UI 线程完成（有超时）。
/// 它只解决「从工作线程回到 UI 线程」，不应用于 UI 线程调用 UI 线程。</para>
/// </summary>
public interface IUIDispatcher
{
    /// <summary>当前调用是否处于 UI 线程。</summary>
    bool IsUIThread { get; }

    /// <summary>异步投递：始终排队（含 UI 线程调用），不内联、不保证执行完成。</summary>
    void Post(Action action);

    /// <summary>
    /// IEF+ C3：尝试投递——宿主已关闭 / 控件已释放 ⇒ 丢弃并返回 false（不抛、可计数可见化）。
    /// 与 <see cref="Post"/> 同为「始终排队」语义；宿主实现（WinFormsUIDispatcher）应覆写为
    /// <c>HostAlive ∧ IsHandleCreated ∧ !IsDisposed</c> 栅栏。
    /// </summary>
    bool TryPost(Action action)
    {
        Post(action);
        return true;
    }

    /// <summary>
    /// 显式内联投递：仅用于「调用方已在 UI 线程，且回调必须在本调用返回前完成」的场景。
    /// 非 UI 线程时退化为排队（<see cref="TryPost"/>）。使用点必须写明为什么内联安全。
    /// </summary>
    bool PostInline(Action action) => TryPost(action);

    /// <summary>同步封送：UI 线程直接执行；非 UI 线程排队并等待（有超时）。</summary>
    void Send(Action action);

    Task InvokeAsync(Func<Task> asyncFunc);

    Task<T> InvokeAsync<T>(Func<Task<T>> asyncFunc);

    void AssertUIThread();
}
