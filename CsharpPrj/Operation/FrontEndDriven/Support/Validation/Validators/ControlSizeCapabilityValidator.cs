#nullable enable

using System.Globalization;
using ECS.Core;
using TConfig.ECS.Components;

namespace FrontEndDriven.Validation.Validators;

/// <summary>
/// 声明期尺寸能力校验（B3 的根）：对「声明了控件不会执行的尺寸」在 ECS 声明层直接报出，
/// 不再等到实机量测才发现（node3DStatus 声明 0.12、实测 32px 时此前无任何告警）。
/// 判定依据 = <see cref="ControlSizeCapability"/> 能力表（与布局写入内核共用同一张表）：
///   · 内核已适配（TextBoxBase.AutoSize=false）→ Warning：可执行，但依赖内核适配，禁止绕过内核写 Bounds；
///   · 无适配 → Error：声明值会被控件原生能力静默忽略，必须改声明或补适配。
/// 本校验随渲染审计阶段执行（audit-only，不阻断渲染）。
/// </summary>
public class ControlSizeCapabilityValidator : IEntityValidator
{
    public string ValidatorName => "ControlSizeCapability";

    public ValidationCategory Category => ValidationCategory.Layout;

    public void Validate(Entity entity, EntityManager entityManager,
                         ValidationContext context, ValidationResult result)
    {
        if (!entityManager.TryGetComponent<ControlTypeComponent>(entity, out var typeComp))
            return;
        if (string.IsNullOrWhiteSpace(typeComp.Type))
            return;

        bool multiline = entityManager.TryGetComponent<ControlBehaviorComponent>(entity, out var behavior)
                         && behavior.Multiline;
        var rule = ControlSizeCapability.Resolve(typeComp.Type, multiline);
        if (rule.HonorsWidth && rule.HonorsHeight)
            return;

        if (entityManager.TryGetComponent<ProportionalLayoutComponent>(entity, out var proportional))
        {
            Check(entity, typeComp, rule, "比例", nameof(ProportionalLayoutComponent),
                proportional.Width, proportional.Height, result);
            return;
        }

        if (entityManager.TryGetComponent<PixelLayoutComponent>(entity, out var pixel))
            Check(entity, typeComp, rule, "像素", nameof(PixelLayoutComponent),
                pixel.Width, pixel.Height, result);
    }

    private static void Check(
        Entity entity,
        ControlTypeComponent typeComp,
        ControlSizeRule rule,
        string declaredBy,
        string componentName,
        float width,
        float height,
        ValidationResult result)
    {
        var entityName = typeComp.Name ?? $"Entity#{entity.Id}";

        if (!rule.HonorsWidth && width > 0)
            Report(entity, entityName, typeComp.Type, rule, declaredBy, componentName, "宽度", "Width", width, result);

        if (!rule.HonorsHeight && height > 0)
            Report(entity, entityName, typeComp.Type, rule, declaredBy, componentName, "高度", "Height", height, result);
    }

    private static void Report(
        Entity entity,
        string entityName,
        string controlType,
        ControlSizeRule rule,
        string declaredBy,
        string componentName,
        string axisLabel,
        string propName,
        float value,
        ValidationResult result)
    {
        string declared = value.ToString("0.###", CultureInfo.InvariantCulture);

        if (rule.Adaptation == SizeAdaptation.LayoutKernelAutoSizeOff)
        {
            result.AddWarning(new ValidationError(
                entity, entityName, ValidationCategory.Layout,
                $"{controlType}.{entityName} 声明了{declaredBy}{axisLabel} {declared}，但控件原生会{rule.Reason}；" +
                "已由布局内核（PropertyApplier.ApplyBounds 强制 AutoSize=false）适配，该声明可执行——" +
                "禁止绕过内核直接 SetBounds（比例投影已收敛到内核）。",
                ValidationSeverity.Warning,
                componentName));
            return;
        }

        result.AddError(new ValidationError(
            entity, entityName, ValidationCategory.Layout,
            $"{controlType}.{entityName} 声明了{declaredBy}{axisLabel} {declared}，但控件不会执行：{rule.Reason}。" +
            $"该声明当前无适配，会被静默忽略（属性 {propName}）——请改为不依赖该{axisLabel}，或补能力适配。",
            ValidationSeverity.Error,
            componentName));
    }
}
