using System;

namespace Modules.Threading;

/// <summary>
/// 等待上界声明（唯一形状）：每个等待点必须显式给出「告警节拍 + 放弃上界」，
/// 无上界须带理由（理由缺失即非法），使「无界等待」在结构上可枚举、可判红。
/// <para>为什么不是裸超时参数：原实现把「墙钟超时」当失败上界，一遇真实长阻塞就产生假失败，
/// 于是被改成"只告警、永不放弃"（`UiDispatcher_dispatch_slow` 的由来）——出口随之消失。
/// 本类型把两件事分开：<see cref="WarnAfterMs"/> 只告警，<see cref="GiveUpAfterMs"/> 才是出口。</para>
/// </summary>
public readonly record struct WaitBound
{
    private WaitBound(string label, int warnAfterMs, int giveUpAfterMs, string? unboundedReason)
    {
        Label = label;
        WarnAfterMs = warnAfterMs;
        GiveUpAfterMs = giveUpAfterMs;
        UnboundedReason = unboundedReason;
    }

    /// <summary>等待点标识（诊断/判据关联键）。</summary>
    public string Label { get; }

    /// <summary>告警节拍毫秒（≤0 视作 1000ms；只告警，不结束等待）。</summary>
    public int WarnAfterMs { get; }

    /// <summary>放弃上界毫秒（0 = 无上界，须 <see cref="UnboundedReason"/>）。</summary>
    public int GiveUpAfterMs { get; }

    /// <summary>无上界理由（有上界时为 null）。</summary>
    public string? UnboundedReason { get; }

    /// <summary>是否有放弃上界。</summary>
    public bool IsBounded => GiveUpAfterMs > 0;

    /// <summary>告警节拍（≤0 回落 1000ms）。</summary>
    public int EffectiveWarnAfterMs => WarnAfterMs > 0 ? WarnAfterMs : 1000;

    /// <summary>声明有界等待。</summary>
    /// <param name="label">等待点标识。</param>
    /// <param name="giveUpAfterMs">放弃上界毫秒（必须 &gt; 0）。</param>
    /// <param name="warnAfterMs">告警节拍毫秒（超上界时钳到上界）。</param>
    public static WaitBound Bounded(string label, int giveUpAfterMs, int warnAfterMs = 5000)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            throw new ArgumentException("等待点标识不能为空", nameof(label));
        }

        if (giveUpAfterMs <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(giveUpAfterMs), "有界等待必须给出 > 0 的放弃上界");
        }

        return new WaitBound(label, Math.Min(Math.Max(warnAfterMs, 1), giveUpAfterMs), giveUpAfterMs, null);
    }

    /// <summary>声明无上界等待（理由必填；用于确实不可判定的探索终止，由宿主 watchdog 承担）。</summary>
    /// <param name="label">等待点标识。</param>
    /// <param name="reason">无上界理由（禁空：空理由等于未声明）。</param>
    /// <param name="warnAfterMs">告警节拍毫秒。</param>
    public static WaitBound Unbounded(string label, string reason, int warnAfterMs = 5000)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            throw new ArgumentException("等待点标识不能为空", nameof(label));
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("无上界等待必须给出理由（空理由 = 未声明上界）", nameof(reason));
        }

        return new WaitBound(label, warnAfterMs > 0 ? warnAfterMs : 1000, 0, reason);
    }

    /// <summary>
    /// 预算贯通：把外层剩余预算钳进上界（无上界者由此变为有界）。
    /// 剩余 ≤ 0 按 1ms 处理，保证"预算已尽"仍是一次可归因的放弃，而不是二次无界等待。
    /// </summary>
    public WaitBound WithRemaining(TimeSpan remaining)
    {
        var ms = remaining <= TimeSpan.Zero
            ? 1
            : (int)Math.Min(int.MaxValue, Math.Ceiling(remaining.TotalMilliseconds));
        var giveUp = IsBounded ? Math.Min(GiveUpAfterMs, ms) : ms;
        return new WaitBound(Label, Math.Min(EffectiveWarnAfterMs, giveUp), giveUp, null);
    }

    /// <summary>形状断言（未声明 / 无界且无理由 ⇒ 抛）。</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Label))
        {
            throw new InvalidOperationException("[wait] 等待上界未声明（请用 WaitBound.Bounded/Unbounded 构造）");
        }

        if (!IsBounded && string.IsNullOrWhiteSpace(UnboundedReason))
        {
            throw new InvalidOperationException($"[wait] {Label} 声明为无上界但未给出理由");
        }
    }
}
