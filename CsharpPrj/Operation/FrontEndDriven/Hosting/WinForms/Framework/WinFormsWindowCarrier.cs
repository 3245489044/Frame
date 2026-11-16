#nullable enable

using System;
using System.Collections.Generic;
using System.Windows.Forms;
using Strategy.SurfaceHosting.Carrier;
using Strategy.SurfaceHosting.Posting;

namespace FrontEndDriven.WinForms.Framework;

/// <summary>
/// WinForms 载体端口（L2）：<see cref="ICarrierTargetPort{TTarget}"/> 的唯一窗体实现。
/// <para>只做载体能力（存活/线程/投递/空闲/唤醒），不持有 Surface 领域类型；
/// 投递与空闲钩子复用 <see cref="WinFormsUiPost"/>（单一实现）。</para>
/// </summary>
internal sealed class WinFormsWindowCarrier : ICarrierTargetPort<Form>
{
    internal static readonly WinFormsWindowCarrier Instance = new();

    private readonly object _wakeGate = new();
    private readonly Dictionary<(Form Target, Action Callback), WakeupHandlers> _wakeups = new();

    private WinFormsWindowCarrier()
    {
    }

    /// <summary>目标是否仍可用。</summary>
    public bool IsAlive(Form target) => !target.IsDisposed && !target.Disposing;

    /// <summary>当前线程是否为目标 UI 线程。</summary>
    public bool IsOnUiThread(Form target) => !target.InvokeRequired;

    /// <summary>异步投递（失败可归因）。</summary>
    public PostResult Post(Form target, Action action, string reason)
        => WinFormsUiPost.Instance.Post(target, action, reason);

    /// <summary>挂空闲钩子（幂等）。</summary>
    public void HookIdle(Action callback) => WinFormsUiPost.Instance.HookIdle(callback);

    /// <summary>摘空闲钩子（幂等）。</summary>
    public void UnhookIdle(Action callback) => WinFormsUiPost.Instance.UnhookIdle(callback);

    /// <summary>订阅窗口几何/DPI 唤醒。</summary>
    public void SubscribeWakeup(Form target, Action callback)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(callback);

        lock (_wakeGate)
        {
            if (_wakeups.ContainsKey((target, callback))) return;
            var handlers = new WakeupHandlers(callback);
            _wakeups[(target, callback)] = handlers;
            target.SizeChanged += handlers.SizeChanged;
            target.LocationChanged += handlers.LocationChanged;
            target.DpiChanged += handlers.DpiChanged;
            target.DpiChangedAfterParent += handlers.DpiChangedAfterParent;
        }
    }

    /// <summary>退订窗口几何/DPI 唤醒（Detach 必须清零，避免订阅泄漏）。</summary>
    public void UnsubscribeWakeup(Form target, Action callback)
    {
        if (target is null || callback is null) return;

        WakeupHandlers? handlers;
        lock (_wakeGate)
        {
            if (!_wakeups.Remove((target, callback), out handlers)) return;
        }

        target.SizeChanged -= handlers.SizeChanged;
        target.LocationChanged -= handlers.LocationChanged;
        target.DpiChanged -= handlers.DpiChanged;
        target.DpiChangedAfterParent -= handlers.DpiChangedAfterParent;
    }

    /// <summary>当前已订阅的唤醒项数（诊断：Detach 后必须为 0）。</summary>
    internal int WakeupSubscriptionCount
    {
        get { lock (_wakeGate) return _wakeups.Count; }
    }

    /// <summary>把一次手动改动回调与四个窗体事件绑定在同一处（订阅/退订对称的唯一出处）。</summary>
    private sealed class WakeupHandlers
    {
        private readonly Action _callback;

        internal WakeupHandlers(Action callback)
        {
            _callback = callback;
            SizeChanged = (_, _) => _callback();
            LocationChanged = (_, _) => _callback();
            DpiChanged = (_, _) => _callback();
            DpiChangedAfterParent = (_, _) => _callback();
        }

        internal EventHandler SizeChanged { get; }

        internal EventHandler LocationChanged { get; }

        internal DpiChangedEventHandler DpiChanged { get; }

        internal EventHandler DpiChangedAfterParent { get; }
    }
}
