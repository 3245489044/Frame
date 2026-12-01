using Modules.Wiring.Diagnostics;
using Modules.Wiring.Model;

namespace Modules.Wiring.Compile;

/// <summary>
/// 公式声明面的加载期校验（§11.4 / §11.5）：只裁决「声明是否闭合」，不做求值、不建公式图。
/// <para>旧声明（三字段皆 null）零违规；因此本规则对既有目录是纯加性的。</para>
/// </summary>
public static partial class WiringValidator
{
    /// <summary>§11.4 算子闭合表（白名单之外的算子即违规，禁通用 eval）。</summary>
    private static readonly HashSet<string> FormulaOps = new(StringComparer.OrdinalIgnoreCase)
    {
        "const", "ref", "sample", "union", "subtract", "clamp", "mix",
        "falloff", "repose", "gravity", "isSolid", "isLoose", "isAwake",
    };

    /// <summary>§11.3 输入来源闭合表。</summary>
    private static readonly HashSet<string> WireSourceKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "data", "formula", "field", "event",
    };

    private static void VerifyFormulaDeclarations(WiringCatalog catalog, List<WiringViolation> violations)
    {
        foreach (var box in catalog.Boxes)
        {
            bool formula = string.Equals(box.Kind, "formula", StringComparison.OrdinalIgnoreCase);

            if (box.Kind is not null && !formula)
            {
                violations.Add(WiringViolation.Create(
                    WiringReasonCodes.WireDeclInvalid, box.Id,
                    "box.Kind 目前只允许 formula", "kind=" + box.Kind));
            }

            if (box.Op is not null)
            {
                if (!formula)
                {
                    violations.Add(WiringViolation.Create(
                        WiringReasonCodes.WireDeclInvalid, box.Id,
                        "声明了 op 的盒必须 Kind=formula", "op=" + box.Op));
                }

                if (!FormulaOps.Contains(box.Op))
                {
                    violations.Add(WiringViolation.Create(
                        WiringReasonCodes.WireDeclInvalid, box.Id,
                        "未知算子（§11.4 闭合表）", "op=" + box.Op));
                }
            }
            else if (formula)
            {
                violations.Add(WiringViolation.Create(
                    WiringReasonCodes.WireDeclInvalid, box.Id, "Kind=formula 的盒缺 op"));
            }

            if (box.Inputs is not { Count: > 0 }) continue;
            foreach (var pair in box.Inputs)
            {
                if (string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrWhiteSpace(pair.Value))
                {
                    violations.Add(WiringViolation.Create(
                        WiringReasonCodes.WireDeclInvalid, box.Id,
                        "inputs 的键与绑定不得为空", "key=" + pair.Key));
                }
            }
        }

        foreach (var wire in catalog.Wires)
        {
            if (wire.SourceKind is null) continue;
            if (!WireSourceKinds.Contains(wire.SourceKind))
            {
                violations.Add(WiringViolation.Create(
                    WiringReasonCodes.WireDeclInvalid, wire.Id,
                    "未知 SourceKind（data/formula/field/event）", "sourceKind=" + wire.SourceKind));
            }
        }
    }
}
