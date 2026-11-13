#nullable enable

namespace Modules.Hardware.Graphics.BackendHealth;

/// <summary>探针步骤（与故障 Stage 一一对应的最小验证用例）。</summary>
public enum BackendProbeStep
{
    Device = 0,
    Shader,
    PostProcess,
    Target,
    Draw,
    Readback,
    Publish,
}

/// <summary>本次探针真正验证过的能力集合（只有被覆盖的 Stage 才允许被宣告为"已恢复"）。</summary>
[Flags]
public enum BackendProbeCoverage
{
    None = 0,
    Device = 1 << 0,
    Shader = 1 << 1,
    PostProcess = 1 << 2,
    Target = 1 << 3,
    Draw = 1 << 4,
    Readback = 1 << 5,
    Publish = 1 << 6,
}

/// <summary>
/// Stage → 最小探针计划。禁止用"64×64 单图元"证明任何 Stage 都能用。
/// <para>2026-11-13 P2（A2）：自 Engine 的 Surface 诊断面原样上提，查表与位运算不变
/// （与 <see cref="BackendHealth"/> 同批迁移，避免跨程序集双向依赖）。</para>
/// </summary>
public static class BackendProbePlan
{
    private static readonly BackendProbeStep[] Full =
    {
        BackendProbeStep.Device, BackendProbeStep.Shader, BackendProbeStep.PostProcess,
        BackendProbeStep.Target, BackendProbeStep.Draw, BackendProbeStep.Readback, BackendProbeStep.Publish,
    };

    private static readonly BackendProbeStep[] DeviceOnly =
    {
        BackendProbeStep.Device, BackendProbeStep.Shader,
        BackendProbeStep.Target, BackendProbeStep.Draw, BackendProbeStep.Readback, BackendProbeStep.Publish,
    };

    private static readonly BackendProbeStep[] TargetChain =
    {
        BackendProbeStep.Device, BackendProbeStep.Target, BackendProbeStep.Draw,
        BackendProbeStep.Readback, BackendProbeStep.Publish,
    };

    private static readonly BackendProbeStep[] PublishOnly =
    {
        BackendProbeStep.Device, BackendProbeStep.Publish,
    };

    /// <summary>
    /// 该 Stage 的恢复必须验证的最小步骤集；返回空 ⇒ 该 Stage 不可由帧循环自愈（确定性契约/传输故障）。
    /// </summary>
    public static IReadOnlyList<BackendProbeStep> For(BackendFaultStage stage) => stage switch
    {
        BackendFaultStage.Device => DeviceOnly,
        BackendFaultStage.Shader => DeviceOnly,
        BackendFaultStage.PostProcess => Full,
        BackendFaultStage.Backdrop => Full,
        BackendFaultStage.Target => TargetChain,
        BackendFaultStage.Draw => TargetChain,
        BackendFaultStage.Submit => TargetChain,
        BackendFaultStage.Readback => TargetChain,
        BackendFaultStage.Publish => PublishOnly,
        _ => Array.Empty<BackendProbeStep>(),
    };

    /// <summary>步骤 → 它证明的能力位。</summary>
    public static BackendProbeCoverage CoverageOf(BackendProbeStep step) => step switch
    {
        BackendProbeStep.Device => BackendProbeCoverage.Device,
        BackendProbeStep.Shader => BackendProbeCoverage.Shader,
        BackendProbeStep.PostProcess => BackendProbeCoverage.PostProcess,
        BackendProbeStep.Target => BackendProbeCoverage.Target,
        BackendProbeStep.Draw => BackendProbeCoverage.Draw,
        BackendProbeStep.Readback => BackendProbeCoverage.Readback,
        BackendProbeStep.Publish => BackendProbeCoverage.Publish,
        _ => BackendProbeCoverage.None,
    };

    /// <summary>该 Stage 是否被这次探针覆盖（未覆盖 ⇒ 不得宣告健康）。</summary>
    public static bool Covers(BackendProbeCoverage coverage, BackendFaultStage stage) => stage switch
    {
        BackendFaultStage.Device => coverage.HasFlag(BackendProbeCoverage.Device),
        BackendFaultStage.Shader => coverage.HasFlag(BackendProbeCoverage.Shader),
        BackendFaultStage.PostProcess => coverage.HasFlag(BackendProbeCoverage.PostProcess),
        BackendFaultStage.Target => coverage.HasFlag(BackendProbeCoverage.Target),
        BackendFaultStage.Backdrop => coverage.HasFlag(BackendProbeCoverage.PostProcess),
        BackendFaultStage.Draw => coverage.HasFlag(BackendProbeCoverage.Draw),
        BackendFaultStage.Submit => coverage.HasFlag(BackendProbeCoverage.Readback),
        BackendFaultStage.Readback => coverage.HasFlag(BackendProbeCoverage.Readback),
        BackendFaultStage.Publish => coverage.HasFlag(BackendProbeCoverage.Publish),
        _ => false,
    };
}
