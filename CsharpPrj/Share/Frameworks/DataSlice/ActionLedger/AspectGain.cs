using System;
using System.Collections.Generic;
using System.Linq;

namespace Share.ActionLedger.Audit;

/// <summary>
/// 增益分量（知识库「记忆 / 工具 / 控制流」三正交分量）：<c>M</c> 上下文与历史复用、<c>T</c> 工具、
/// <c>C</c> 控制流。分量归因载体 = 片段声明（<c>[Fragment] kind=</c> + <c>read/write</c>），不读执行者叙述。
/// </summary>
public enum AspectComponent
{
    /// <summary>记忆：上下文重组 / 历史复用（<c>[Gather]/[ReadModel]/[Segment]</c> 片段）。</summary>
    Memory = 0,

    /// <summary>工具：工具调用（<c>tool.invoke</c> 片段）。</summary>
    Tool = 1,

    /// <summary>控制流：状态机 / 分支 / 迭代（<c>[Machine]/[Branch]/[Region]</c> 片段）。</summary>
    ControlFlow = 2,
}

/// <summary>
/// 一条增益样本：一段可指认的运行区间（切面 <c>frag:</c> 引用）的期望增益 vs 实际增益。
/// <para>区间事实来自 <c>SliceQuery.Delta</c>（changes/changedKeys/netNoop）；分量/期望来自片段声明（<c>[Fragment]</c>）。</para>
/// <para><see cref="Decidable"/> = false（含 Gap / 区间缺失）时，本样本**不参与**分母，结论落 ⊥。</para>
/// </summary>
public sealed record GainSample(
    string FragmentId,
    AspectComponent Component,
    string RunId,
    int Round,
    long SeqLo,
    long SeqHi,
    int ExpectedGain,
    int ActualGain,
    int Changes,
    int ChangedKeys,
    int NetNoop,
    bool Decidable,
    string? Reason = null)
{
    // 达标率单源 = AspectGainEvaluator.Achievement（本记录不再自带第二实现，DUP-6）。
}

/// <summary>
/// 一次运行的增益差报告（三分量 + 总分 + 可疑项）。
/// <para>
/// 判据语义：<see cref="Memory"/> / <see cref="Tool"/> / <see cref="ControlFlow"/> 为各分量达标率均值；
/// <see cref="Framework"/> 为分量等权合成（显式声明权重见 <c>Baselines/AspectGain.psd1</c>，本类不硬编码）。
/// </para>
/// </summary>
public sealed record AspectGainReport(
    string RunId,
    int Samples,
    int Undecidable,
    double? Memory,
    double? Tool,
    double? ControlFlow,
    double? Framework,
    IReadOnlyList<string> Suspicious,
    IReadOnlyList<string> Reasons)
{
    public static AspectGainReport Empty(string runId) => new(
        runId, 0, 0, null, null, null, null,
        Array.Empty<string>(), Array.Empty<string>());

    /// <summary>可交付判据：至少一条可判定样本且无可疑项（期望>0 而实测=0）。</summary>
    public bool IsDecidable => Samples > 0 && Undecidable < Samples;
}

/// <summary>
/// 增益差评估（纯函数）：分量归因、达标率、可疑项（声明有增益而实测 0）。
/// <para>判据单源：切片区间宽度/账实一致性由 <c>Share.DataSlice.SliceIntegrity</c> 承担，本类不重复比较逻辑。</para>
/// </summary>
public static class AspectGainEvaluator
{
    /// <summary>
    /// 按片段声明归因分量（单一实现）：<c>component=M|T|C</c> 为声明面权威；
    /// 未声明才退化为 <c>kind=history</c> / read 含 history/context ⇒ Memory，<c>kind=node|task|turn</c> 且绑 effect ⇒ ControlFlow，其余 ⇒ Tool。
    /// </summary>
    public static AspectComponent Attribute(string kind, string? read, string? effect, string? component = null)
    {
        var declared = (component ?? string.Empty).Trim().ToUpperInvariant();
        switch (declared)
        {
            case "M":
            case "MEMORY":
                return AspectComponent.Memory;
            case "T":
            case "TOOL":
                return AspectComponent.Tool;
            case "C":
            case "CONTROLFLOW":
                return AspectComponent.ControlFlow;
        }

        var k = (kind ?? string.Empty).Trim().ToLowerInvariant();
        var r = (read ?? string.Empty).Trim().ToLowerInvariant();

        if (k == "history" || r.Contains("history", StringComparison.Ordinal) || r.Contains("context", StringComparison.Ordinal))
            return AspectComponent.Memory;

        if (k is "task" or "node" or "turn" && !string.IsNullOrWhiteSpace(effect))
            return AspectComponent.ControlFlow;

        return AspectComponent.Tool;
    }

    /// <summary>达标率（期望 ≤0 ⇒ NaN；禁止把「无承诺」压成 1.0 或 0.0）。</summary>
    public static double Achievement(int expectedGain, int actualGain)
        => expectedGain <= 0 ? double.NaN : (double)actualGain / expectedGain;

    /// <summary>可疑项判据（恒等片段负对照）：可判定 ∧ 期望&gt;0 ∧ 实测≤0。</summary>
    public static bool IsSuspicious(GainSample sample)
        => sample.Decidable && sample.ExpectedGain > 0 && sample.ActualGain <= 0;

    /// <summary>聚合一次运行的全部样本（分量均值 + 等权合成 + 单位代价增益）。</summary>
    public static AspectGainReport Aggregate(string runId, IReadOnlyList<GainSample> samples)
    {
        if (samples is null || samples.Count == 0) return AspectGainReport.Empty(runId ?? string.Empty);

        var decidable = samples.Where(s => s.Decidable).ToArray();
        var suspicious = samples.Where(IsSuspicious)
            .Select(s => s.FragmentId + "@R" + s.Round.ToString())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();

        var reasons = new List<string>();
        var undecidable = samples.Count - decidable.Length;
        if (undecidable > 0) reasons.Add("aspect-gain-undecidable:" + undecidable);
        if (suspicious.Length > 0) reasons.Add("aspect-gain-declared-but-zero:" + suspicious.Length);

        var memory = Mean(decidable, AspectComponent.Memory);
        var tool = Mean(decidable, AspectComponent.Tool);
        var control = Mean(decidable, AspectComponent.ControlFlow);

        var components = new[] { memory, tool, control }.Where(v => v.HasValue).Select(v => v!.Value).ToArray();
        var framework = components.Length == 0 ? (double?)null : components.Average();

        return new AspectGainReport(
            runId ?? string.Empty,
            samples.Count,
            undecidable,
            memory,
            tool,
            control,
            framework,
            suspicious,
            reasons);
    }

    private static double? Mean(IReadOnlyList<GainSample> samples, AspectComponent component)
    {
        var values = samples
            .Where(s => s.Component == component)
            .Select(s => Achievement(s.ExpectedGain, s.ActualGain))
            .Where(v => !double.IsNaN(v))
            .ToArray();
        return values.Length == 0 ? null : values.Average();
    }
}
