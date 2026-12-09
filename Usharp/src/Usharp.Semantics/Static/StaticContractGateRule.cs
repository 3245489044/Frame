using System;
using System.Collections.Generic;
using System.Linq;
using Share.LogicComposition.Conversion.Models;
using Share.LogicComposition.Conversion.Validation;

namespace Usharp.Semantics;

/// <summary>
/// 闸A 的静态契约入口（**核心常驻闸**，不属任何领域包）：事实构建 → 谓词内核 → 诊断投影。
/// <para>
/// 本类是「声明面 → 静态判据」的唯一适配点：新增判据只改
/// <see cref="StaticContractRules"/>（规则数据）与 <see cref="StaticContractPredicates"/>（谓词原语），
/// 本类不随规则增长而增长 —— 这就是静态框架与「一条规则一段代码」的分界。
/// </para>
/// </summary>
internal sealed class StaticContractGateRule : IGateRule<UsharpGateModel>
{
    /// <inheritdoc/>
    public string Name => "usharp.static.contracts";

    /// <inheritdoc/>
    public void Check(UsharpGateModel model, IConversionDiagnosticSink sink)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(sink);

        // 事实源本身坏了必须先报：否则「事实读不成」会静默退化为「无事实 ⇒ 跳过」= 假绿。
        if (model.ImplFactsError is { Length: > 0 } implError)
            sink.Report(UsharpGateDiagnostics.Error(
                UsharpCodes.ImplFactsUnreadable, implError, model.ImplFacts.SourcePath, 0));

        // 新鲜度先于判据：读旧事实得出的「全绿」比报错更危险。过期即报，不抑制后续判据。
        if (StaticImplFreshness.Check(model.ImplFacts) is { Length: > 0 } stale)
            sink.Report(UsharpGateDiagnostics.Error(
                UsharpCodes.ImplFactsStale, stale, model.ImplFacts.SourcePath, 0));

        var facts = StaticFactBuilder.Build(model);
        var kernel = StaticContractPredicates.Kernel();

        // 豁免登记层（显式开启，与 USHARP_IMPL_FACTS 同一种开法）：未设 ⇒ 无豁免，判据照常报出。
        var baselinePath = Environment.GetEnvironmentVariable("USHARP_CONTRACT_BASELINE");
        var baseline = StaticContractBaseline.Load(baselinePath, out var baselineError);
        if (baselineError is { Length: > 0 })
            sink.Report(UsharpGateDiagnostics.Error(
                UsharpCodes.WaiverInvalid, baselineError, baseline.SourcePath, 0));

        var today = DateOnly.FromDateTime(DateTime.Now);
        var used = new HashSet<StaticContractBaseline.Waiver>();
        var expired = new HashSet<StaticContractBaseline.Waiver>();

        foreach (var violation in kernel.Run(facts, StaticContractRules.Core))
        {
            var waiver = baseline.Waivers.FirstOrDefault(w => w.Matches(violation));
            if (waiver is not null)
            {
                // 过期豁免**不抑制**：到期即失效，且必须报错（否则豁免层退化为永久静音）。
                if (waiver.IsExpired(today))
                {
                    // 同一条过期豁免可能命中多条诊断，只报一次（否则噪音掩盖真因）。
                    expired.Add(waiver);
                }
                else
                {
                    used.Add(waiver);
                    continue;
                }
            }

            var message = $"[静态契约] {violation.Detail}"
                          + $"（rule={violation.RuleId}; expected={violation.Expected}; actual={violation.Actual}）";
            sink.Report(UsharpGateDiagnostics.Error(violation.Code, message, violation.File, violation.Line));
        }

        foreach (var waiver in expired)
            sink.Report(UsharpGateDiagnostics.Error(
                UsharpCodes.WaiverInvalid,
                $"豁免已过期（{waiver.Describe()}；reason={waiver.Reason}）：诊断未被抑制，请重定日期或修代码",
                baseline.SourcePath,
                0));

        // 未命中的豁免 = 欠账可能已修好却仍挂着豁免（永久盲区），必须可见。
        foreach (var waiver in baseline.Waivers.Where(w => !used.Contains(w) && !w.IsExpired(today)))
            sink.Report(UsharpGateDiagnostics.Error(
                UsharpCodes.WaiverUnmatched,
                $"豁免未命中任何诊断（{waiver.Describe()}；reason={waiver.Reason}）：若缺陷已修好请移除该条",
                baseline.SourcePath,
                0));
    }
}
