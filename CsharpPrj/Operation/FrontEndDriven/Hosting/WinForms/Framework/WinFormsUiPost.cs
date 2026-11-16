#nullable enable

using System;
using System.Collections.Generic;
using System.Windows.Forms;
using Strategy.SurfaceHosting.Posting;

namespace FrontEndDriven.WinForms.Framework;

/// <summary>
/// WinForms 安全投递（L2）：存活检查 → <c>BeginInvoke</c> → 失败归因；同键只保留一次。
/// <para>为什么收在一处：投递前存活条件与异常口径此前在 6 个调用点各写一遍（<c>IsDisposed</c> /
/// <c>Disposing</c> / <c>IsHandleCreated</c> / 只捕 <c>InvalidOperationException</c>），
/// 失败要么静默、要么归因不一致。本类是唯一实现（G3：载体范围内裸 <c>BeginInvoke</c> = 0）。</para>
/// </summary>
internal sealed class WinFormsUiPost : IUiPost<Form>, IUiPost<Control>
{
    internal static readonly WinFormsUiPost Instance = new();

    private readonly KeyedPostGate _tail = new();
    private readonly object _idleGate = new();
    private readonly Dictionary<Action, EventHandler> _idleHandlers = new();

    private WinFormsUiPost()
    {
    }

    /// <summary>投递到窗体所属 UI 线程。</summary>
    public PostResult Post(Form target, Action action, string reason)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(action);

        if (target.IsDisposed || target.Disposing) return PostResult.NotAlive(reason + ":disposed");
        if (!target.IsHandleCreated) return PostResult.NoHandle(reason + ":no-handle");

        try
        {
            target.BeginInvoke(action);
            return PostResult.Posted;
        }
        catch (ObjectDisposedException)
        {
            return PostResult.NotAlive(reason + ":disposed-race");
        }
        catch (InvalidOperationException)
        {
            // 句柄在投递瞬间销毁 / 消息队列不可用：与 ObjectDisposed 走同一出口（原先只捕后者）。
            return PostResult.FaultedWith(reason + ":invalid-operation");
        }
    }

    /// <summary>投递到控件所属 UI 线程（延迟装配重试用）。</summary>
    public PostResult Post(Control target, Action action, string reason)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(action);

        if (target.IsDisposed || target.Disposing) return PostResult.NotAlive(reason + ":disposed");
        if (!target.IsHandleCreated) return PostResult.NoHandle(reason + ":no-handle");

        try
        {
            target.BeginInvoke(action);
            return PostResult.Posted;
        }
        catch (ObjectDisposedException)
        {
            return PostResult.NotAlive(reason + ":disposed-race");
        }
        catch (InvalidOperationException)
        {
            return PostResult.FaultedWith(reason + ":invalid-operation");
        }
    }

    /// <summary>按键尾随合并投递（窗体）：同键在上一拍执行完前只保留一次。</summary>
    public PostResult PostTail(Form target, string key, Action action, string reason)
        => PostTailCore(key, action, wrapped => Post(target, wrapped, reason));

    /// <summary>按键尾随合并投递（控件）。</summary>
    public PostResult PostTail(Control target, string key, Action action, string reason)
        => PostTailCore(key, action, wrapped => Post(target, wrapped, reason));

    private PostResult PostTailCore(string key, Action action, Func<Action, PostResult> post)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (!_tail.TryEnter(key)) return PostResult.Merged;

        // 占位在动作执行完才释放；投递失败则立即释放，避免该键永久停在「已在队」把后续同键全部吞掉。
        var result = post(() =>
        {
            try
            {
                action();
            }
            finally
            {
                _tail.Exit(key);
            }
        });

        if (!result.Accepted) _tail.Exit(key);
        return result;
    }

    /// <summary>清空尾随合并占位（窗口收口时调用：句柄销毁后未执行的动作不会再回来）。</summary>
    public void ResetTail() => _tail.Clear();

    /// <summary>挂空闲钩子（幂等）。</summary>
    public void HookIdle(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        lock (_idleGate)
        {
            if (_idleHandlers.ContainsKey(callback)) return;
            EventHandler handler = (_, _) => callback();
            _idleHandlers[callback] = handler;
            Application.Idle += handler;
        }
    }

    /// <summary>摘空闲钩子（幂等）。</summary>
    public void UnhookIdle(Action callback)
    {
        if (callback is null) return;
        lock (_idleGate)
        {
            if (!_idleHandlers.Remove(callback, out var handler)) return;
            Application.Idle -= handler;
        }
    }
}
