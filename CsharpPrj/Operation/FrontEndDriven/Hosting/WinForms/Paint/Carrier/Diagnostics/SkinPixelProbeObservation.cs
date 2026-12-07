using System;
using System.Windows.Forms;
using Share.Observe.Probing;

namespace FrontEndDriven.WinForms.Paint.Carrier.Diagnostics;

/// <summary>
/// 像素探针适配：把 <see cref="SkinActualReport"/> 转成统一探针观测与结论。
/// <para>领域失败码（<see cref="SkinProbeFailure"/>）保留为 <see cref="ProbeRunResult.SourceCode"/>，
/// 通用原因由本适配器映射——框架不认像素语义。</para>
/// </summary>
public static class SkinPixelProbeObservation
{
    /// <summary>独立跑一次像素探针：关闭 ⇒ Disabled；控件为空 ⇒ TargetMissing。</summary>
    public static ProbeRunResult Run(string probeId, Control? control, int grid = 0, bool enabled = true)
    {
        using var run = ProbeRun.Begin(
            probeId,
            new ProbeTarget("control", control is null ? "null" : control.Name is { Length: > 0 } name ? name : control.GetType().Name),
            enabled);
        if (!enabled) return run.Complete();
        if (control is null) return run.TargetMissing("control-null").Complete();

        try
        {
            Apply(run, SkinPixelProbe.Probe(control, grid));
        }
        catch (Exception ex)
        {
            run.Fail(ProbeFailureReason.Exception, ex.GetType().Name);
        }

        return run.Complete();
    }

    /// <summary>把实测报告写进既有运行（组合式）。</summary>
    public static void Apply(ProbeRun run, SkinActualReport report)
    {
        // 必须声明期望集：未声明时 expected=0 ⇒ missing 恒空 ⇒ 任意一条观测就能判 Passed，
        // 覆盖度闸等于恒绿（零样本的报告也能"通过"）。这里把真正判得出结论的四个观测钉成期望。
        run.Expect("material", "samples", "painted", "delta.max");

        if (report.FailureCode != SkinProbeFailure.None)
            run.Fail(Map(report.FailureCode), report.Failure, report.FailureCode.ToString());
        else if (!string.IsNullOrEmpty(report.Failure))
            // 有像素可判但绘制层有异常：不能因为「有样本」就静默判绿。
            run.Fail(ProbeFailureReason.ContractViolation, report.Failure, "layer-failure");
        else if (!report.Painted)
            // 要求真实绘制的探针：有历史/背景样本不等于本轮绘制执行；painted=false 必须显式失败。
            run.Fail(
                ProbeFailureReason.ContractViolation,
                "painted=false：采样期间未观察到真实绘制执行；像素差不能替代 Paint 事实",
                SkinProbeFailure.PaintNotRun.ToString());

        run.Observe("material", ProbeObservationKind.Gauge, string.IsNullOrEmpty(report.Material) ? 0 : 1, "bool", "skin.pixel");
        run.Observe("samples", ProbeObservationKind.Counter, report.Samples.Count, "points", "skin.pixel");
        if (report.Samples.Count == 0) return;

        run.Observe("painted", ProbeObservationKind.Gauge, report.Painted ? 1 : 0, "bool", "skin.pixel");
        run.Observe("delta.max", ProbeObservationKind.Sample, report.MaxDelta, "delta", "skin.pixel");
        run.Observe("delta.min", ProbeObservationKind.Sample, report.MinDelta, "delta", "skin.pixel");
        run.Observe("delta.mean", ProbeObservationKind.Sample, report.MeanDelta, "delta", "skin.pixel");
        run.Observe("excluded", ProbeObservationKind.Counter, report.ExcludedPoints, "points", "skin.pixel");
    }

    /// <summary>领域码 → 通用原因（无数据类与失败类分开）。</summary>
    private static ProbeFailureReason Map(SkinProbeFailure failure) => failure switch
    {
        SkinProbeFailure.None => ProbeFailureReason.None,
        SkinProbeFailure.MaterialUnattached => ProbeFailureReason.TargetNotReady,
        SkinProbeFailure.ControlEmpty => ProbeFailureReason.TargetNotReady,
        SkinProbeFailure.HostEmpty => ProbeFailureReason.TargetNotReady,
        SkinProbeFailure.RegionEmpty => ProbeFailureReason.NoObservations,
        SkinProbeFailure.PaintNotRun => ProbeFailureReason.ContractViolation,
        SkinProbeFailure.PaintThrew => ProbeFailureReason.Exception,
        SkinProbeFailure.LayersFailed => ProbeFailureReason.ContractViolation,
        _ => ProbeFailureReason.ContractViolation,
    };
}
