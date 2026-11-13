#nullable enable

using Share.Conversation.Rendering.Surface;

namespace Share.SurfacePaint.Materials;

/// <summary>属性面材质命中的段位（用于可见化与兼容规则计数）。</summary>
public enum SurfacePropertyMaterialSource
{
    /// <summary>无命中（无声明槽且无全局属性材质）。</summary>
    None = 0,

    /// <summary>① 族属性槽（仅登记族）。</summary>
    FamilySlot,

    /// <summary>② 描述符 Id 容器槽。</summary>
    DescriptorId,

    /// <summary>③ 描述符 Name 容器槽（Id 容器不存在时才看）。</summary>
    DescriptorName,

    /// <summary>④ 全局属性材质。</summary>
    GlobalProperty,

    /// <summary>
    /// **兼容规则**（显式打标）：②/③ 命中但材质自带回退（<c>FallbackUsed</c> 非空）且族**未登记** ⇒ 降为 ④。
    /// <para>这是改前「未登记族按 fallback 覆盖成全局属性材质」的行为，逐输入等价保留；是否删除须单独判据，
    /// 不得在本策略内顺手去掉（会让带 fallback 的族属性面变色）。</para>
    /// </summary>
    LegacyFallbackOverride,
}

/// <summary>属性面材质决策结果。</summary>
/// <param name="Material">选中材质（无命中 ⇒ null，调用方回落到纯属性着色）。</param>
/// <param name="UsedGlobalFallback">最终材质是否来自 ④ 全局属性材质（含兼容规则降级）。</param>
/// <param name="Source">命中段位（<see cref="SurfacePropertyMaterialSource"/>）。</param>
public sealed record SurfacePropertyMaterial(
    ResolvedMaterial? Material,
    bool UsedGlobalFallback,
    SurfacePropertyMaterialSource Source);

/// <summary>
/// 属性面「用哪条材质」的**唯一段序实现**（纯函数 + 同工程目录查询，零窗口/控件类型）。
/// <para>段序（顺序即判据，禁在载体侧另排一遍）：
/// ① 族属性槽（仅登记族参与）→ ② 描述符 Id 容器槽 → ③ 描述符 Name 容器槽 → ④ 全局属性材质。</para>
/// <para>②/③ 的容器选择保留改前语义：<c>ForProperty(Id) ?? ForProperty(Name)</c> ——
/// **Id 容器存在时即便没有背景槽也不再查 Name 容器**，直接进 ④。</para>
/// <para>为什么单源：同一问题曾由「属性面分支 + 未登记族分支 + 描述符三级链」三处各答一次，
/// 且「是否用全局属性材质」在两条路径上答案相反（同族不同登记状态 ⇒ 不同材质）。</para>
/// </summary>
public static class SurfacePropertyMaterialPolicy
{
    /// <summary>按段序解析属性面材质（无命中 ⇒ <see cref="SurfacePropertyMaterialSource.None"/> + null）。</summary>
    /// <param name="id">描述符 Id（容器键）。</param>
    /// <param name="name">描述符 Name（容器键）。</param>
    /// <param name="familySlot">族属性材质槽（未登记族传 null）。</param>
    /// <param name="familyRegistered">族是否已登记（决定 ① 是否参与、兼容规则是否生效）。</param>
    public static SurfacePropertyMaterial Resolve(
        string? id, string? name, string? familySlot, bool familyRegistered)
    {
        // ① 族属性槽：只有登记族参与；未登记族不得凭槽名取材质（否则族槽顶替声明槽）。
        if (familyRegistered && SurfaceMaterialCatalog.FamilyProperty(familySlot) is { } familyMaterial)
        {
            return new SurfacePropertyMaterial(
                familyMaterial, UsedGlobalFallback: false, SurfacePropertyMaterialSource.FamilySlot);
        }

        // ②/③ 声明容器槽：Id 容器优先，Id 容器存在即不再看 Name 容器（改前 `??` 语义）。
        var byId = SurfaceMaterialCatalog.ForProperty(id);
        var byName = byId is null ? SurfaceMaterialCatalog.ForProperty(name) : null;
        var declared = SurfaceSlotSelection.SelectBackground(byId ?? byName);
        var declaredSource = byId is not null
            ? SurfacePropertyMaterialSource.DescriptorId
            : byName is not null
                ? SurfacePropertyMaterialSource.DescriptorName
                : SurfacePropertyMaterialSource.None;

        if (declared is not null)
        {
            // 兼容规则：未登记族 + 声明命中带回退 ⇒ 降为全局属性材质（打标，便于统计其是否还有发生）。
            if (!familyRegistered
                && declared.FallbackUsed is { Length: > 0 }
                && SurfaceMaterialCatalog.GlobalProperty is { } legacyGlobal)
            {
                return new SurfacePropertyMaterial(
                    legacyGlobal, UsedGlobalFallback: true, SurfacePropertyMaterialSource.LegacyFallbackOverride);
            }

            return new SurfacePropertyMaterial(
                declared, UsedGlobalFallback: false, declaredSource);
        }

        // ④ 全局属性材质。
        return SurfaceMaterialCatalog.GlobalProperty is { } global
            ? new SurfacePropertyMaterial(global, UsedGlobalFallback: true, SurfacePropertyMaterialSource.GlobalProperty)
            : new SurfacePropertyMaterial(null, UsedGlobalFallback: false, SurfacePropertyMaterialSource.None);
    }
}
