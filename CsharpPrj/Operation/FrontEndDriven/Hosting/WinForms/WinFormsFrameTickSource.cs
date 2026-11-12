using System;
using System.Windows.Forms;
using Modules.Threading;
using WinFormsTimer = System.Windows.Forms.Timer;

namespace FrontEndDriven.Services;

/// <summary>
/// WinForms 节拍源：稳态用 <see cref="Timer"/> 按固定间隔投递，<see cref="Application.Idle"/>
/// 只做首帧/恢复补位（队列里有消息时才补一拍，不承担稳态推进）。
/// <para>两条纪律与 <see cref="FrameTickRelay"/> 一致：推进门在 relay（未运行不取样），
/// 拍内重入由 relay 丢弃；本类只负责“平台什么时候想投递”与“控件此刻能否投递”。</para>
/// <para>本类不判断引擎生命周期、不采样 dt、不持有帧内容；订阅端自行决定这些。</para>
/// </summary>
public sealed class WinFormsFrameTickSource : ITickSource, IDisposable
{
    private readonly Control _host;
    private readonly FrameTickRelay _relay;
    private readonly WinFormsTimer _timer;
    private bool _idleAttached;
    private bool _disposed;

    /// <param name="host">节拍锚点控件（可见性/句柄存活判据都取它）。</param>
    /// <param name="relay">推进门 + 时钟取样 + 重入闸的唯一实现。</param>
    /// <param name="intervalMs">稳态间隔（毫秒）。</param>
    public WinFormsFrameTickSource(Control host, FrameTickRelay relay, int intervalMs = 16)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _relay = relay ?? throw new ArgumentNullException(nameof(relay));

        _timer = new WinFormsTimer { Interval = intervalMs > 0 ? intervalMs : 16 };
        _timer.Tick += OnTimerTick;
    }

    /// <summary>一拍到达（与 relay 同一事件流；拍源不另造第二套 tick）。</summary>
    public event Action<float>? Tick
    {
        add => _relay.Tick += value;
        remove => _relay.Tick -= value;
    }

    /// <summary>当前是否处于稳态定时器推进（可见且有句柄）。</summary>
    public bool IsRunning => _timer.Enabled;

    /// <summary>挂接平台事件并立即同步一次驱动状态（幂等）。</summary>
    public void Attach()
    {
        if (_disposed) return;

        if (!_idleAttached)
        {
            Application.Idle += OnApplicationIdle;
            _idleAttached = true;
        }

        SyncDriver();
    }

    /// <summary>摘除平台事件并停表（幂等）。资源（交换链/设备/引擎状态）一律保留，由宿主决定释放。</summary>
    public void Detach()
    {
        StopTimer();
        if (!_idleAttached) return;

        Application.Idle -= OnApplicationIdle;
        _idleAttached = false;
    }

    /// <summary>
    /// 按“有句柄且可见”同步稳态定时器：隐藏时停拍、可见时起表。
    /// <para>只改推进节奏，不清任何状态——续跑由下一次投递自然发生。</para>
    /// </summary>
    public void SyncDriver()
    {
        if (_disposed || _host.IsDisposed || !_host.IsHandleCreated || !_host.Visible)
        {
            StopTimer();
            return;
        }

        if (!_timer.Enabled) _timer.Start();
    }

    /// <summary>立即请求一拍（可见性恢复/句柄重建后的补帧入口）；推进门仍由 relay 裁决。</summary>
    public bool Raise() => !_disposed && !_host.IsDisposed && _relay.Raise();

    private void OnTimerTick(object? sender, EventArgs e) => _relay.Raise();

    private void OnApplicationIdle(object? sender, EventArgs e)
    {
        // 定时器已在按拍推进（可见态）：Idle 不再叠加帧，避免同一时间窗跑两帧。
        if (_timer.Enabled) return;
        _relay.Raise();
    }

    private void StopTimer()
    {
        if (_timer.Enabled) _timer.Stop();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _timer.Tick -= OnTimerTick;
        Detach();
        _timer.Dispose();
    }
}
