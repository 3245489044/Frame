#nullable enable

using System;
using System.Threading;

namespace Strategy.SurfaceHosting.Carrier;

/// <summary>
/// 窗口刷新载体的**装配壳**（L1）：每目标一个实例；负责装配一次、失败回滚、踢拍单飞账、收口。
/// <para>为什么必须上提：装配动作此前与领域类同文件，短路条件 <c>_service is not null</c> 在全部副作用
/// **之后**才成立——异常后重试会重复订阅（<c>Strategy.LogicCorrectness</c> 的「先写后判」形态）。
/// 本类把「一次闸」提前到副作用之前，并在失败时调用回滚，保证「失败态 ≠ 半装配」。</para>
/// <para>不做什么：不创建刷新服务、不决定采集/失效、不持有任何 UI 或 Surface 类型；
/// 车道提交与表拍仍由调用方注入（沿用既有调度语义）。</para>
/// </summary>
/// <typeparam name="TTarget">目标载体类型。</typeparam>
public sealed class WindowRefreshCarrier<TTarget> where TTarget : class
{
    private readonly ICarrierTargetPort<TTarget> _port;
    private readonly SingleFlightPump _pump = new();
    private readonly object _attachGate = new();

    private TTarget? _target;
    private int _attached;

    /// <param name="port">载体端口（L2 实现）。</param>
    public WindowRefreshCarrier(ICarrierTargetPort<TTarget> port)
        => _port = port ?? throw new ArgumentNullException(nameof(port));

    /// <summary>装配/踢拍账（唯一写入者 = 本类）。</summary>
    public CarrierLedger Ledger { get; } = new();

    /// <summary>是否已装配。</summary>
    public bool IsAttached => Volatile.Read(ref _attached) != 0;

    /// <summary>当前应追到的请求序号。</summary>
    public long Target => _pump.Target;

    /// <summary>已服务到的请求序号。</summary>
    public long Served => _pump.Served;

    /// <summary>是否还有未服务的请求。</summary>
    public bool HasPending => _pump.HasPending;

    /// <summary>累计被在飞拍挡回的请求数（进程级：账本在 <see cref="SingleFlightPump"/>）。</summary>
    public static long SkippedTotal => SingleFlightPump.SkippedTotal;

    /// <summary>累计真正执行的拍数（进程级）。</summary>
    public static long ExecutedTotal => SingleFlightPump.ExecutedTotal;

    /// <summary>
    /// 装配一次（幂等）：副作用只在首次执行；失败时执行回滚并返回失败态。
    /// </summary>
    /// <param name="target">目标载体。</param>
    /// <param name="applyEffects">装配副作用（订阅/注册/挂载段）。</param>
    /// <param name="rollback">失败回滚（可选；必须与已执行的副作用对称）。</param>
    public CarrierAttachResult AttachOnce(TTarget target, Action applyEffects, Action? rollback = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(applyEffects);

        lock (_attachGate)
        {
            if (Volatile.Read(ref _attached) != 0) return CarrierAttachResult.AlreadyAttached;
            if (!_port.IsAlive(target))
            {
                Ledger.NoteAttachFailure();
                return CarrierAttachResult.Failed("target-not-alive");
            }

            _target = target;
            try
            {
                applyEffects();
            }
            catch (Exception ex)
            {
                // 失败态必须回滚：否则下一次重试会在已订阅的一半副作用上再订阅一遍。
                if (rollback is not null)
                {
                    try
                    {
                        rollback();
                    }
                    catch (Exception)
                    {
                        // 回滚本身失败不得掩盖首次失败原因（原因码仍取首次异常）。
                    }
                }

                _target = null;
                Ledger.NoteAttachFailure();
                return CarrierAttachResult.Failed(ex.GetType().Name + ":" + ex.Message);
            }

            Volatile.Write(ref _attached, 1);
            Ledger.NoteAttachEffects();
            return CarrierAttachResult.AttachedNow;
        }
    }

    /// <summary>收口：执行释放副作用；无论成功与否都把载体置为未装配（防二次收口）。</summary>
    /// <param name="releaseEffects">释放副作用（退订/停止/清理）。</param>
    public CarrierDetachReport Detach(Action releaseEffects)
    {
        ArgumentNullException.ThrowIfNull(releaseEffects);

        lock (_attachGate)
        {
            if (Volatile.Read(ref _attached) == 0) return CarrierDetachReport.NotAttached;

            CarrierDetachReport report;
            try
            {
                releaseEffects();
                report = CarrierDetachReport.Detached;
            }
            catch (Exception ex)
            {
                Ledger.NoteDetachFailure();
                report = CarrierDetachReport.Failed(ex.GetType().Name + ":" + ex.Message);
            }
            finally
            {
                Volatile.Write(ref _attached, 0);
                _target = null;
            }

            Ledger.NoteDetach();
            return report;
        }
    }

    /// <summary>
    /// 记一次踢拍请求：返回 true ⇒ 调用方取得本次**在飞权**（必须最终 <see cref="ReleaseFlight"/>
    /// 或执行到尾并 <see cref="MarkServed"/>）；false ⇒ 已有拍在飞，本次只累加（尾随合并）。
    /// </summary>
    public bool RequestKick()
    {
        if (_pump.Request())
        {
            Ledger.NoteKick();
            return true;
        }

        // 只记本壳账：「被在飞拍挡回的请求」；全局 skipped 只由执行体内的重入闸（NoteSkipped）推进，
        // 两处都记会让同一事实按两个口径累计（KickSkippedCount 失真）。
        Ledger.NoteSkipped();
        return false;
    }

    /// <summary>取下一个执行代际（车道票据用）。</summary>
    public long NextGeneration() => _pump.NextGeneration();

    /// <summary>本拍被重入闸挡回：记账，**不推进**已服务序号（脏集仍归在飞拍消费）。</summary>
    public void NoteSkipped() => _pump.NoteSkipped();

    /// <summary>本拍真正执行完：推进已服务序号到执行前读到的目标。</summary>
    public void MarkServed(long target) => _pump.MarkServed(target);

    /// <summary>车道拒绝/超时（工作体未跑）：只复位在飞标志。</summary>
    public void AbandonFlight() => _pump.AbandonFlight();

    /// <summary>退出本次在飞；返回 true ⇒ 退出瞬间仍有未服务请求，调用方须再跑一拍。</summary>
    public bool ReleaseFlight() => _pump.Release();

    /// <summary>记录一次拍执行失败（已归因）。</summary>
    public void NoteTickFailure() => Ledger.NoteTickFailure();
}
