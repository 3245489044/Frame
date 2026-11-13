using System;

namespace Modules.Hardware.Graphics;

/// <summary>
/// 绘制证据对账：<b>逐 pass 之和 + 覆盖层 = 全帧总量</b>（口径名 <c>passTotalDelta</c>）。
/// <para>与宿主独立探针的「渲染器自报 vs 装饰器实测」差额（<c>drawReconcileDelta</c>）不是同一条恒等式：
/// 本类只判同一份证据内部是否闭合，不采集、不计数、不持有帧状态。</para>
/// </summary>
public static class DrawReconciliation
{
    /// <summary>
    /// 对账一次：<paramref name="perPassDrawCalls"/> 逐项相加（含 0 项）后加覆盖层，与全帧总量比对。
    /// 差额为正 = 总量多于已记账（漏记 pass 或覆盖层），为负 = 记账多于总量（重复计数）。
    /// </summary>
    public static PassTotalReconciliation Check(
        ReadOnlySpan<int> perPassDrawCalls, int overlayDrawCalls, int totalDrawCalls)
    {
        var accounted = overlayDrawCalls;
        foreach (var calls in perPassDrawCalls)
            accounted += calls;

        return new PassTotalReconciliation(totalDrawCalls == accounted, totalDrawCalls - accounted);
    }
}

/// <summary>对账结果：<see cref="Delta"/> = 全帧总量 −（Σ 逐 pass + 覆盖层）。</summary>
public readonly record struct PassTotalReconciliation(bool Balanced, int Delta);
