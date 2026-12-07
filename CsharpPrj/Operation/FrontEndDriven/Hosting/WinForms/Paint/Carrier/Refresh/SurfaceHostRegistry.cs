#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows.Forms;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.Hosting.Surface;
using FrontEndDriven.WinForms.Framework;
using FrontEndDriven.WinForms.Paint.Carrier.Skin;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using Share.Conversation.Rendering.Surface;

namespace FrontEndDriven.WinForms.Paint.Carrier.Refresh;

/// <summary>
/// 窗口宿主注册表与延迟装配（载体层）：
/// <para>宿主生命周期只在这里登记/摘除；<c>EnsureFor</c> 的延迟重试、空闲补投、重试上限也收敛在这里，
/// 宿主类只保留装配（<c>Ensure</c>/<c>Attach</c>）与静态门面转发。</para>
/// </summary>
internal static class SurfaceHostRegistry
{
    private static readonly ConditionalWeakTable<Form, SurfaceRefreshHost> Hosts = new();

    /// <summary>尚未挂进窗口/句柄未就绪的待挂控件（弱引用；空闲时重试一次即可解析）。</summary>
    private static readonly List<WeakReference<Control>> Pending = new();

    private static readonly ConditionalWeakTable<Control, int[]> Deferred = new();

    /// <summary>延迟重试表的原子锁：事件路径与 OnIdle 的「查表 + 计数 + 移除」必须同锁。</summary>
    private static readonly object DeferredSync = new();

    /// <summary>单个控件的宿主解析延迟重试上限：超限即终态放弃并上报（不再无限登记、也不再静默）。</summary>
    private const int MaxDeferredAttempts = 8;

    private static long _ensureAttempts;
    private static long _ensureFailures;
    private static string _lastEnsureReason = "not-called";

    internal static long EnsureAttemptCount => Interlocked.Read(ref _ensureAttempts);

    internal static long EnsureFailureCount => Interlocked.Read(ref _ensureFailures);

    internal static string LastEnsureReason => Volatile.Read(ref _lastEnsureReason);

    /// <summary>仍待窗口就绪的控件数（诊断）。</summary>
    internal static int PendingEnsureCount
    {
        get { lock (Pending) return Pending.Count; }
    }

    internal static IEnumerable<KeyValuePair<Form, SurfaceRefreshHost>> All => Hosts;

    internal static bool TryGet(Form? form, out SurfaceRefreshHost host)
    {
        if (form is not null && Hosts.TryGetValue(form, out var found))
        {
            host = found;
            return true;
        }

        host = null!;
        return false;
    }

    internal static void Add(Form form, SurfaceRefreshHost host) => Hosts.Add(form, host);

    /// <summary>仅当窗口仍映射到指定 host 时摘除，防止旧 host 的迟到 Detach 误删同窗口新注册。</summary>
    internal static void Remove(Form form, SurfaceRefreshHost expected)
    {
        if (Hosts.TryGetValue(form, out var current) && ReferenceEquals(current, expected))
            Hosts.Remove(form);
    }

    internal static void NoteReady() => Volatile.Write(ref _lastEnsureReason, "ready");

    /// <summary>窗口收口后若已无待挂控件，摘掉空闲钩子（幂等）。</summary>
    internal static void UnhookIdleIfIdle()
    {
        if (PendingEnsureCount == 0) UnhookIdle();
    }

    /// <summary>
    /// 通用帧宿主入口：控件尚未挂进窗口/句柄未就绪 ⇒ 登记延迟重试并记录原因，
    /// 不再静默空转后被永久掐断。
    /// <para>本方法是唯一实现；<c>SurfaceRefreshHost.EnsureFor</c> 只是静态门面转发。</para>
    /// </summary>
    internal static void EnsureFor(Control? control)
    {
        if (control is null || control.IsDisposed) return;
        Interlocked.Increment(ref _ensureAttempts);
        if (TryEnsureFor(control, out var reason))
        {
            ResolveDeferred(control);
            return;
        }

        Defer(control, reason);
    }

    private static bool TryEnsureFor(Control control, out string reason)
    {
        if (control.IsDisposed)
        {
            reason = "disposed";
            return false;
        }

        var form = control.FindForm();
        if (form is null)
        {
            reason = "form-missing";
            return false;
        }

        // 句柄未建也允许启动（宿主不依赖绘制句柄）；仅当已建句柄且确实跨线程时才延迟。
        if (control.IsHandleCreated && control.InvokeRequired)
        {
            reason = "off-ui-thread";
            return false;
        }

        // 底色的唯一真源落到窗口根：此后所有未声明控件继承页底色，实际像素与合成基准同源。
        SurfaceHostCompositor.EnsurePageBackground(form);
        var host = SurfaceRefreshHost.Ensure(form, out var ensureReason);
        if (host is null)
        {
            // 原因来自本次 Ensure 的返回值，不再回读全局上一笔（跨窗口会拼出别人的 ready）。
            reason = "ensure-null:" + ensureReason;
            return false;
        }

        SurfaceRefreshHost.MarkDirty(control, "theme");
        reason = string.Empty;
        return true;
    }

    private static void Defer(Control control, string reason)
    {
        int[] attempts;
        lock (DeferredSync)
        {
            if (!Deferred.TryGetValue(control, out var existing))
            {
                attempts = new int[1];
                Deferred.Add(control, attempts);
                control.ParentChanged += OnDeferredControlChanged;
                control.HandleCreated += OnDeferredControlChanged;
                control.Disposed += OnDeferredControlDisposed;
                lock (Pending) Pending.Add(new WeakReference<Control>(control));
                FrontEndDrivenLog.Log("surface.frame.host_deferred", new
                {
                    window = SurfaceAmbient.IdOf(control),
                    type = control.GetType().Name,
                    name = control.Name,
                    reason,
                });
            }
            else
            {
                attempts = existing!;
            }
        }

        // 重试次数上限：宿主长期不可解析时终态放弃并上报，而不是每帧空闲都登记一次（无界重试 = 另一种静默）。
        if (!RecordDeferredAttempt(control, attempts, reason)) return;

        Volatile.Write(ref _lastEnsureReason, "deferred:" + reason);

        if (control.IsHandleCreated && !control.InvokeRequired)
        {
            // 已在句柄所属的 UI 线程：空闲时重试，覆盖「祖先稍后挂进窗口」这类叶子控件无事件的情形。
            EnsureIdleHook();
            return;
        }

        // 已在句柄所属线程之外：投递一次到 UI 线程重试（UI 线程尚无消息循环时会拒绝，交由控件事件兜底）。
        if (control.IsHandleCreated && !control.IsDisposed)
        {
            var posted = WinFormsUiPost.Instance.Post(control, () => EnsureFor(control), "ensure-retry");
            if (posted.Rejected)
                RecordEnsureFailure("begininvoke-failed:" + posted.Failure, control.FindForm(), null);
        }
    }

    /// <summary>延迟重试计数与上限判定的**唯一入口**（事件/BeginInvoke/OnIdle 三条补投路径共用）。</summary>
    private static bool RecordDeferredAttempt(Control control, int[] attempts, string reason)
    {
        int current;
        lock (DeferredSync) current = ++attempts[0];
        if (current <= MaxDeferredAttempts) return true;

        ResolveDeferred(control);
        Volatile.Write(ref _lastEnsureReason, "exhausted:" + reason);
        FrontEndDrivenLog.Log("SurfaceRefresh_defer_exhausted", new
        {
            target = $"{control.GetType().Name}:{control.Name}",
            attempts = current,
            reason,
        });
        return false;
    }

    private static void OnDeferredControlChanged(object? sender, EventArgs e)
    {
        if (sender is Control control) EnsureFor(control);
    }

    private static void OnDeferredControlDisposed(object? sender, EventArgs e)
    {
        if (sender is Control control) ResolveDeferred(control);
    }

    private static void ResolveDeferred(Control control)
    {
        lock (DeferredSync)
        {
            if (!Deferred.Remove(control)) return;
        }

        control.ParentChanged -= OnDeferredControlChanged;
        control.HandleCreated -= OnDeferredControlChanged;
        control.Disposed -= OnDeferredControlDisposed;
        lock (Pending)
        {
            for (var i = Pending.Count - 1; i >= 0; i--)
            {
                if (!Pending[i].TryGetTarget(out var target) || ReferenceEquals(target, control))
                    Pending.RemoveAt(i);
            }
        }

        UnhookIdleIfIdle();
    }

    private static void EnsureIdleHook()
    {
        // 幂等由投递端口保证：重复挂载不会产生第二份 Application.Idle 订阅。
        WinFormsUiPost.Instance.HookIdle(OnIdle);
    }

    private static void UnhookIdle()
    {
        WinFormsUiPost.Instance.UnhookIdle(OnIdle);
    }

    private static void OnIdle()
    {
        Control[] snapshot;
        lock (Pending)
        {
            if (Pending.Count == 0)
            {
                UnhookIdle();
                return;
            }

            var live = new List<Control>(Pending.Count);
            for (var i = Pending.Count - 1; i >= 0; i--)
            {
                if (Pending[i].TryGetTarget(out var target)) live.Add(target);
                else Pending.RemoveAt(i);
            }

            snapshot = live.ToArray();
        }

        var remaining = false;
        foreach (var control in snapshot)
        {
            if (control.IsDisposed || TryEnsureFor(control, out var reason))
            {
                ResolveDeferred(control);
                continue;
            }

            // 查表 + 计数同锁：事件路径可能在两句之间把条目移除（E7 的短窗竞态）。
            bool counted;
            lock (DeferredSync)
            {
                counted = Deferred.TryGetValue(control, out var attempts)
                          && RecordDeferredAttempt(control, attempts!, reason);
            }
            if (!counted) continue;
            remaining = true;
        }

        if (!remaining) UnhookIdle();
    }

    /// <summary>宿主启动失败/延迟的事实出口（原因可检索，不静默）。</summary>
    internal static void RecordEnsureFailure(string reason, Form? form, Exception? exception)
    {
        Interlocked.Increment(ref _ensureFailures);
        Volatile.Write(ref _lastEnsureReason, reason);
        FrontEndDrivenLog.Log("surface.frame.host_unavailable", new
        {
            window = form is null ? string.Empty : SurfaceAmbient.IdOf(form),
            type = form?.GetType().Name ?? string.Empty,
            reason,
            exception = exception is null ? string.Empty : exception.GetType().Name + ":" + exception.Message,
        });
    }
}
