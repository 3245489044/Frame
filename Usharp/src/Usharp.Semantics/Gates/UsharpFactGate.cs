using Plate.DslMethod;
using Plate.DslMethod.Model;
using Share.LogicComposition.Conversion.Models;
using Share.LogicComposition.Conversion.Validation;
using Usharp.Syntax;

namespace Usharp.Semantics;

/// <summary>
/// 闸A：事实内核声明面（<c>[FactEntity]</c> / <c>[Carrier]</c> / <c>[Criterion]</c> / <c>[Scenario]</c>）。
/// <para>判据载体 = 声明结构事实（实体/载体/判据/场景的引用闭合与受控词），不含执行者叙述。</para>
/// </summary>
internal sealed class FactGateRule : IGateRule<UsharpGateModel>
{
    public string Name => "usharp.fact";

    public void Check(UsharpGateModel model, IConversionDiagnosticSink sink)
    {
        var entities = new HashSet<string>(StringComparer.Ordinal);
        var criteria = new HashSet<string>(StringComparer.Ordinal);

        CheckEntities(model, sink, entities);
        CheckCarriers(model, sink, entities);
        CheckCriteria(model, sink, criteria);
        CheckScenarios(model, sink, criteria);
    }

    private static void CheckEntities(
        UsharpGateModel model, IConversionDiagnosticSink sink, HashSet<string> entities)
    {
        var seen = new Dictionary<string, (string File, int Line)>(StringComparer.Ordinal);
        foreach (var entity in model.FactEntities)
        {
            ReportUnparsed(sink, UsharpLanguage.FactEntityPrefix, entity.Id, entity.UnparsedLines,
                entity.SourceFile, entity.LineNumber);

            if (seen.TryGetValue(entity.Id, out var origin))
                sink.Report(UsharpGateDiagnostics.Error(UsharpCodes.FactEntityDuplicate,
                    $"[FactEntity] '{entity.Id}' 重复声明（首次于 {origin.File}:{origin.Line}）",
                    entity.SourceFile, entity.LineNumber));
            else
                seen[entity.Id] = (entity.SourceFile, entity.LineNumber);

            if (entity.Owner.Length == 0 || entity.Lifecycle.Length == 0 || entity.Cascade.Length == 0)
                sink.Report(UsharpGateDiagnostics.Error(UsharpCodes.FactEntityShapeInvalid,
                    $"[FactEntity] '{entity.Id}'：owner/lifecycle/cascade 必填",
                    entity.SourceFile, entity.LineNumber));

            entities.Add(entity.Id);
        }
    }

    private static void CheckCarriers(
        UsharpGateModel model, IConversionDiagnosticSink sink, IReadOnlySet<string> entities)
    {
        var seen = new Dictionary<string, (string File, int Line)>(StringComparer.Ordinal);
        var requiredByEntity = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var carrier in model.Carriers)
        {
            ReportUnparsed(sink, UsharpLanguage.CarrierPrefix, carrier.CarrierId, carrier.UnparsedLines,
                carrier.SourceFile, carrier.LineNumber);

            if (seen.TryGetValue(carrier.CarrierId, out var origin))
                sink.Report(UsharpGateDiagnostics.Error(UsharpCodes.CarrierDuplicate,
                    $"[Carrier] '{carrier.CarrierId}' 重复声明（首次于 {origin.File}:{origin.Line}）",
                    carrier.SourceFile, carrier.LineNumber));
            else
                seen[carrier.CarrierId] = (carrier.SourceFile, carrier.LineNumber);

            if (carrier.Entity.Length == 0 || !entities.Contains(carrier.Entity))
                sink.Report(UsharpGateDiagnostics.Error(UsharpCodes.CarrierEntityUnknown,
                    $"[Carrier] '{carrier.CarrierId}'：entity='{carrier.Entity}' 未在 [FactEntity] 声明",
                    carrier.SourceFile, carrier.LineNumber));

            if (carrier.Place.Length == 0 || carrier.Key.Length == 0
                || !UsharpLanguage.CarrierRequirements.Contains(carrier.Required, StringComparer.Ordinal)
                || carrier.Probe.Length == 0)
                sink.Report(UsharpGateDiagnostics.Error(UsharpCodes.CarrierShapeInvalid,
                    $"[Carrier] '{carrier.CarrierId}'：place/key/probe 必填，required ∈ {{required,derived,optional}}",
                    carrier.SourceFile, carrier.LineNumber));

            // V1 生产者覆盖：required 载体必须登记「谁写」（repair=unsupported 的行载体没有事后补齐路径）。
            if (carrier.Entity.Length > 0
                && string.Equals(carrier.Required, "required", StringComparison.Ordinal)
                && carrier.Producer.Length == 0)
                sink.Report(UsharpGateDiagnostics.Error(UsharpCodes.CarrierProducerMissing,
                    $"[Carrier] '{carrier.CarrierId}'：required 载体缺 producer=（该载体无人写 ⇒ 供给面为空）",
                    carrier.SourceFile, carrier.LineNumber));

            if (carrier.Entity.Length > 0
                && string.Equals(carrier.Required, "required", StringComparison.Ordinal))
                requiredByEntity[carrier.Entity] = requiredByEntity.TryGetValue(carrier.Entity, out var n) ? n + 1 : 1;
        }

        foreach (var entity in entities)
        {
            if (requiredByEntity.TryGetValue(entity, out var count) && count > 0) continue;
            sink.Report(UsharpGateDiagnostics.Error(UsharpCodes.CarrierRequiredMissing,
                $"[FactEntity] '{entity}'：无任何 required 载体（实体可用性不可判定）",
                model.Documents.FirstOrDefault()?.FilePath ?? "(memory)", 0));
        }
    }

    private static void CheckCriteria(
        UsharpGateModel model, IConversionDiagnosticSink sink, HashSet<string> criteria)
    {
        var seen = new Dictionary<string, (string File, int Line)>(StringComparer.Ordinal);
        foreach (var criterion in model.Criteria)
        {
            ReportUnparsed(sink, UsharpLanguage.CriterionPrefix, criterion.CriterionId, criterion.UnparsedLines,
                criterion.SourceFile, criterion.LineNumber);

            if (seen.TryGetValue(criterion.CriterionId, out var origin))
                sink.Report(UsharpGateDiagnostics.Error(UsharpCodes.CriterionDuplicate,
                    $"[Criterion] '{criterion.CriterionId}' 重复声明（首次于 {origin.File}:{origin.Line}）",
                    criterion.SourceFile, criterion.LineNumber));
            else
                seen[criterion.CriterionId] = (criterion.SourceFile, criterion.LineNumber);

            var onUnknownOk = criterion.OnUnknown.Length == 0
                || UsharpLanguage.CriterionOnUnknown.Contains(criterion.OnUnknown, StringComparer.Ordinal);
            var onMissingOk = criterion.OnMissing.Length == 0
                || UsharpLanguage.CriterionOnMissing.Contains(criterion.OnMissing, StringComparer.Ordinal);

            if (criterion.Carrier.Length == 0 || criterion.Key.Length == 0 || criterion.Expect.Length == 0
                || !onUnknownOk || !onMissingOk)
                sink.Report(UsharpGateDiagnostics.Error(UsharpCodes.CriterionShapeInvalid,
                    $"[Criterion] '{criterion.CriterionId}'：carrier/key/expect 必填；"
                    + "on_unknown ∈ {block,visible}；on_missing ∈ {reject,report}",
                    criterion.SourceFile, criterion.LineNumber));

            criteria.Add(criterion.CriterionId);
        }
    }

    private static void CheckScenarios(
        UsharpGateModel model, IConversionDiagnosticSink sink, IReadOnlySet<string> criteria)
    {
        var seen = new Dictionary<string, (string File, int Line)>(StringComparer.Ordinal);
        foreach (var scenario in model.Scenarios)
        {
            ReportUnparsed(sink, UsharpLanguage.ScenarioPrefix, scenario.ScenarioId, scenario.UnparsedLines,
                scenario.SourceFile, scenario.LineNumber);

            if (seen.TryGetValue(scenario.ScenarioId, out var origin))
                sink.Report(UsharpGateDiagnostics.Error(UsharpCodes.ScenarioDuplicate,
                    $"[Scenario] '{scenario.ScenarioId}' 重复声明（首次于 {origin.File}:{origin.Line}）",
                    scenario.SourceFile, scenario.LineNumber));
            else
                seen[scenario.ScenarioId] = (scenario.SourceFile, scenario.LineNumber);

            if (scenario.Criteria.Count == 0 || scenario.Recompute.Length == 0
                || !UsharpLanguage.ScenarioRoots.Contains(scenario.Root, StringComparer.Ordinal))
                sink.Report(UsharpGateDiagnostics.Error(UsharpCodes.ScenarioShapeInvalid,
                    $"[Scenario] '{scenario.ScenarioId}'：criteria 非空 / recompute 必填 / root ∈ {{unique,multi}}",
                    scenario.SourceFile, scenario.LineNumber));

            foreach (var criterion in scenario.Criteria)
            {
                if (criteria.Contains(criterion)) continue;
                sink.Report(UsharpGateDiagnostics.Error(UsharpCodes.ScenarioCriterionUnknown,
                    $"[Scenario] '{scenario.ScenarioId}'：criteria 引用未声明判据 '{criterion}'",
                    scenario.SourceFile, scenario.LineNumber));
            }
        }
    }

    private static void ReportUnparsed(
        IConversionDiagnosticSink sink, string prefix, string id,
        IReadOnlyList<string> lines, string file, int line)
    {
        foreach (var text in lines)
            sink.Report(UsharpGateDiagnostics.Error(UsharpCodes.DocumentBodyLineUnparsed,
                $"{prefix} {id}: 无法解析的续行 '{text}'", file, line));
    }
}
