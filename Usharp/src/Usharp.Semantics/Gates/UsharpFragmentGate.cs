using System;
using System.Collections.Generic;
using System.Linq;
using Share.LogicComposition.Conversion.Models;
using Share.LogicComposition.Conversion.Validation;
using Usharp.Syntax;

namespace Usharp.Semantics;

/// <summary>
/// 规则 ⑫：基础片段声明闸A（<c>[Fragment]</c>）—— <c>US1301</c>–<c>US1304</c>。
/// <para>
/// 判据载体 = 声明面结构事实（id / kind / 端口表 / 绑定 id / 续行），不读执行者叙述。
/// 组合算子的运行语义归 <c>[Flow] / [Machine] / [Matrix]</c> 的既有解释器；本规则只保证
/// 「片段本身可被判据消费」：类型级、端口非空且唯一、绑定可解析。
/// </para>
/// </summary>
internal sealed class FragmentGateRule : IGateRule<UsharpGateModel>
{
    public string Name => "usharp.fragment";

    public void Check(UsharpGateModel model, IConversionDiagnosticSink sink)
    {
        var machines = new HashSet<string>(
            model.Machines.Select(m => m.MachineId).Where(id => !string.IsNullOrWhiteSpace(id)),
            StringComparer.Ordinal);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var fragment in model.Fragments)
        {
            var label = $"[Fragment] {fragment.FragmentId}";

            if (string.IsNullOrWhiteSpace(fragment.FragmentId))
            {
                Report(sink, UsharpCodes.FragmentShapeInvalid, "[Fragment] 缺片段 id", fragment);
                continue;
            }

            if (!seen.Add(fragment.FragmentId))
                Report(sink, UsharpCodes.FragmentShapeInvalid,
                    $"{label}: 同名片段重复声明（片段 id 须唯一）", fragment);

            foreach (var line in fragment.UnparsedLines)
                Report(sink, UsharpCodes.FragmentShapeInvalid,
                    $"{label}: 续行不可解析（'{line}'）—— 片段只允许头字段（kind/in/out/machine/effect/read/write/component/expected）",
                    fragment);

            // 未知字段 / 实例字段禁则（RED-4：声明了禁则就必须执行）。
            foreach (var field in fragment.UnknownFields)
            {
                if (UsharpFragmentDecl.ForbiddenFields.Contains(field.ToLowerInvariant(), StringComparer.Ordinal))
                    Report(sink, UsharpCodes.FragmentShapeInvalid,
                        $"{label}: 实例字段 '{field}' 禁入片段声明（实例状态归状态内核）", fragment);
                else
                    Report(sink, UsharpCodes.FragmentShapeInvalid,
                        $"{label}: 未知字段 '{field}'（头字段仅 kind/in/out/machine/effect/read/write/component/expected）",
                        fragment);
            }

            // 增益分量：声明面即归因唯一来源（闭集 M|T|C）。
            var component = (fragment.Component ?? string.Empty).Trim();
            if (component.Length > 0 && !UsharpLanguage.FragmentComponents.Contains(component, StringComparer.Ordinal))
                Report(sink, UsharpCodes.FragmentComponentUnknown,
                    $"{label}: component='{component}' 不在闭集（{string.Join("|", UsharpLanguage.FragmentComponents)}）",
                    fragment);

            // 期望增益：缺省 = 无承诺；一旦声明就必须是非负整数（否则不可比较）。
            if (fragment.ExpectedRaw is not null && (fragment.Expected is null || fragment.Expected < 0))
                Report(sink, UsharpCodes.FragmentExpectedInvalid,
                    $"{label}: expected='{fragment.ExpectedRaw}' 须为非负整数", fragment);

            var kind = (fragment.Kind ?? string.Empty).Trim();
            if (kind.Length == 0 || !UsharpLanguage.FragmentKinds.Contains(kind, StringComparer.Ordinal))
                Report(sink, UsharpCodes.FragmentKindUnknown,
                    $"{label}: kind='{kind}' 不在闭集（{string.Join("|", UsharpLanguage.FragmentKinds)}）", fragment);

            if (fragment.OutPorts.Count == 0)
                Report(sink, UsharpCodes.FragmentPortInvalid,
                    $"{label}: out= 为空（片段的对外承诺不可空）", fragment);

            ReportDuplicatePorts(sink, fragment, fragment.InPorts, "in");
            ReportDuplicatePorts(sink, fragment, fragment.OutPorts, "out");

            if (!string.IsNullOrWhiteSpace(fragment.Effect)
                && !UsharpLanguage.FragmentEffects.Contains(fragment.Effect.Trim(), StringComparer.Ordinal))
                Report(sink, UsharpCodes.FragmentBindingUnknown,
                    $"{label}: effect='{fragment.Effect}' 不在闭集（{string.Join("|", UsharpLanguage.FragmentEffects)}）",
                    fragment);

            // 迁移效果必须绑定状态机：无 machine= 的 transition 是不可接线声明（US1301–US1304 补口）。
            if (string.Equals((fragment.Effect ?? string.Empty).Trim(), "transition", StringComparison.OrdinalIgnoreCase)
                && string.IsNullOrWhiteSpace(fragment.MachineId))
                Report(sink, UsharpCodes.FragmentBindingUnknown,
                    $"{label}: effect=transition 必须绑定 machine=（禁声明无接线迁移）", fragment);

            if (!string.IsNullOrWhiteSpace(fragment.MachineId) && !machines.Contains(fragment.MachineId.Trim()))
                Report(sink, UsharpCodes.FragmentBindingUnknown,
                    $"{label}: machine='{fragment.MachineId}' 未在声明闭包内声明（须为已声明 [Machine] id）",
                    fragment);
        }
    }

    private static void ReportDuplicatePorts(
        IConversionDiagnosticSink sink, UsharpFragmentDecl fragment, IReadOnlyList<string> ports, string axis)
    {
        var duplicates = ports
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .GroupBy(p => p.Trim(), StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToArray();
        foreach (var duplicate in duplicates)
            Report(sink, UsharpCodes.FragmentPortInvalid,
                $"[Fragment] {fragment.FragmentId}: {axis}= 端口重复 '{duplicate}'（组合契约须唯一）", fragment);
    }

    private static void Report(
        IConversionDiagnosticSink sink, string code, string message, UsharpFragmentDecl fragment, int? line = null)
        => sink.Report(UsharpGateDiagnostics.Error(code, message, fragment.SourceFile, line ?? fragment.LineNumber));
}
