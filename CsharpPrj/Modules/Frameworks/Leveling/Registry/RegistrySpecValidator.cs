#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Leveling.Registry;

/// <summary>
/// 声明面校验（纯函数，不碰磁盘）：schema、锚点、载体 id/范围、豁免、外部登记表引用。
/// <para>
/// 声明非法时**不进入求差**——否则会把声明错误重复成一大批缺口，掩盖真因。
/// </para>
/// </summary>
public static class RegistrySpecValidator
{
    /// <summary>校验声明；返回全部 <c>R-007</c> 违规（空 = 可进入求差）。</summary>
    public static IReadOnlyList<LevelingViolation> Validate(RegistrySpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var violations = new List<LevelingViolation>();

        void Add(string ruleId, string? file, int line, string detail)
            => violations.Add(new LevelingViolation(
                LevelingCodes.RegistrySpecInvalid,
                LevelingViolationKind.RegistrySpecInvalid,
                LevelingSeverity.Error,
                ruleId,
                file ?? spec.Origin,
                line,
                detail));

        if (!string.Equals(spec.Schema, RegistrySpec.SupportedSchema, StringComparison.Ordinal))
        {
            Add("schema", spec.Origin, 0, $"schema 必须是 '{RegistrySpec.SupportedSchema}'，实际 '{(spec.Schema ?? "<null>")}'");
        }

        if (string.IsNullOrWhiteSpace(spec.Root))
        {
            Add("root", spec.Origin, 0, "锚点 Root 不能为空：没有锚点就无法判断范围是否被移动");
        }

        if (spec.Carriers is null || spec.Carriers.Count == 0)
        {
            Add("carriers", spec.Origin, 0, "至少要声明一个载体；空声明面等于不做校验");
            return violations;
        }

        var carrierIds = new HashSet<string>(StringComparer.Ordinal);
        var waiverKeys = new HashSet<string>(StringComparer.Ordinal);

        foreach (var carrier in spec.Carriers)
        {
            if (carrier is null)
            {
                Add("carrier", spec.Origin, 0, "载体声明为 null");
                continue;
            }

            if (string.IsNullOrWhiteSpace(carrier.Id))
            {
                Add("carrier.id", carrier.Origin, 0, "载体 id 不能为空");
            }
            else if (!carrierIds.Add(carrier.Id))
            {
                Add(carrier.Id, carrier.Origin, 0, $"载体 id 重复：'{carrier.Id}'");
            }

            if (carrier.Scope is null)
            {
                Add(carrier.Id, carrier.Origin, 0, $"载体 '{carrier.Id}' 缺覆盖范围声明（范围不可靠扫描推导）");
            }
            else
            {
                ValidateScope(carrier, Add);
            }

            foreach (var waiver in carrier.EffectiveWaivers)
            {
                if (waiver is null)
                {
                    Add(carrier.Id, carrier.Origin, 0, $"载体 '{carrier.Id}' 含 null 豁免");
                    continue;
                }

                if (!string.Equals(waiver.CarrierId, carrier.Id, StringComparison.Ordinal))
                {
                    Add(waiver.CarrierId, carrier.Origin, 0, $"豁免的 CarrierId '{waiver.CarrierId}' 与所在载体 '{carrier.Id}' 不一致");
                }

                if (string.IsNullOrWhiteSpace(waiver.KeyPattern))
                {
                    Add(carrier.Id, carrier.Origin, 0, $"载体 '{carrier.Id}' 的豁免缺键模式");
                }

                if (string.IsNullOrWhiteSpace(waiver.Reason))
                {
                    Add(carrier.Id, carrier.Origin, 0, $"载体 '{carrier.Id}' 的豁免 '{waiver.KeyPattern}' 缺理由（无理由的豁免等同隐藏缺口）");
                }

                if (waiver.MaxUses < 1)
                {
                    Add(carrier.Id, carrier.Origin, 0, $"载体 '{carrier.Id}' 的豁免 '{waiver.KeyPattern}' 次数上限必须 ≥1，实际 {waiver.MaxUses}");
                }

                if (!waiverKeys.Add($"{waiver.CarrierId}\u0000{waiver.KeyPattern}"))
                {
                    Add(carrier.Id, carrier.Origin, 0, $"载体 '{carrier.Id}' 的豁免键模式重复：'{waiver.KeyPattern}'");
                }
            }
        }

        var externalIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var external in spec.ExternalRegistries)
        {
            if (external is null)
            {
                Add("external", spec.Origin, 0, "外部登记表声明为 null");
                continue;
            }

            if (string.IsNullOrWhiteSpace(external.Id))
            {
                Add("external.id", external.Origin, 0, "外部登记表 id 不能为空");
            }
            else if (!externalIds.Add(external.Id))
            {
                Add(external.Id, external.Origin, 0, $"外部登记表 id 重复：'{external.Id}'");
            }

            if (string.IsNullOrWhiteSpace(external.File))
            {
                Add(external.Id, external.Origin, 0, $"外部登记表 '{external.Id}' 缺 File");
            }

            if (string.IsNullOrWhiteSpace(external.Key))
            {
                Add(external.Id, external.Origin, 0, $"外部登记表 '{external.Id}' 缺 Key（不能靠“读整份文件”当依据）");
            }

            if (string.IsNullOrWhiteSpace(external.CarrierId) || !carrierIds.Contains(external.CarrierId))
            {
                Add(external.Id, external.Origin, 0, $"外部登记表 '{external.Id}' 指向未声明的载体 '{external.CarrierId}'");
            }
        }

        return violations;
    }

    private static void ValidateScope(RegistryCarrier carrier, Action<string, string?, int, string> add)
    {
        var scope = carrier.Scope;
        if (string.IsNullOrWhiteSpace(scope.Id))
        {
            add(carrier.Id, scope.Origin ?? carrier.Origin, 0, $"载体 '{carrier.Id}' 的范围缺 id");
        }

        if (string.IsNullOrWhiteSpace(scope.Root))
        {
            add(carrier.Id, scope.Origin ?? carrier.Origin, 0, $"载体 '{carrier.Id}' 的范围 '{scope.Id}' 缺根（Root 为空）");
        }

        if (scope.ExpectedMinimum is int minimum && minimum < 0)
        {
            add(carrier.Id, scope.Origin ?? carrier.Origin, 0, $"载体 '{carrier.Id}' 的范围 '{scope.Id}' 见证下限不能为负：{minimum}");
        }

        foreach (var witness in scope.EffectiveWitnessKeys)
        {
            if (string.IsNullOrWhiteSpace(witness))
            {
                add(carrier.Id, scope.Origin ?? carrier.Origin, 0, $"载体 '{carrier.Id}' 的范围 '{scope.Id}' 含空见证键");
            }
        }
    }
}
