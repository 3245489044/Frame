#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using Card.Contract.Plan;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using ContractFramework.Runtime;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using MathematicalAlgorithms.Lighting;
using MathematicalAlgorithms.Surface;
using Modules.CapabilityResolution;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint;
using Share.SurfacePaint.Geometry;
using Share.SurfacePaint.Compat;
using Share.SurfacePaint.Hosting;
using Share.SurfacePaint.Materials;
using SurfacePaint.Contracts;
using UiBackend;
// 缺口判定的唯一实现已迁到 Materials；Compat 只留同名转发别名，此处显式取框架实现，避免两处同名歧义。
using SurfaceMaterialGap = Share.SurfacePaint.Materials.SurfaceMaterialGap;

namespace FrontEndDriven.WinForms.Paint.Carrier.Skin;

/// <summary>
/// 皮肤装饰器·材质分部：材质解析（声明→族槽→目录→全局）、批次汇总、降级可见化与通道判定。
/// <para>解析只调一次 <see cref="SurfaceMaterialResolver.Resolve"/>；宿主只把「各级命中情况」查成结构事实。</para>
/// </summary>
public static partial class SkinDecorator
{
    /// <summary>控件当前生效材质（未挂载 ⇒ null；断言/诊断读取面）。</summary>
    /// <param name="control">目标控件。</param>
    public static ResolvedMaterial? MaterialOf(Control? control)
        => control is not null && States.TryGetValue(control, out var state) ? state.Session?.Material : null;

    /// <summary>
    /// 控件所属换肤通道（唯一判据入口：绘制与断言共用；禁在断言侧再组合白名单 + 材质）。
    /// <para>取值域 = 框架 <see cref="SurfaceChannelKind"/>，判定 = <see cref="UiChannelPolicy"/>；
    /// 本方法只补「控件 → 族」这一层载体事实，宿主不再持有通道规则。</para>
    /// </summary>
    /// <param name="control">目标控件。</param>
    public static SurfaceChannelKind ResolveChannel(Control? control) => ResolveChannel(control, null, null);

    /// <summary>同一判据的带族重载（装配期已有族声明时禁再解析一次）。</summary>
    private static SurfaceChannelKind ResolveChannel(
        Control? control, ISurfaceDescriptor? descriptor, SurfaceControlFamilySpec? family)
    {
        if (control is null) return SurfaceChannelKind.Unsupported;
        family ??= WinFormsControlFamilyMap.Resolve(control, descriptor?.Type);
        return ResolveChannelOf(family);
    }

    /// <summary>
    /// 族声明 → 通道（**唯一映射**：判定在 Card，机制层只把结果翻成对外词）。
    /// </summary>
    /// <param name="family">族声明（可空 ⇒ 不支持）。</param>
    public static SurfaceChannelKind ResolveChannelOf(SurfaceControlFamilySpec? family)
        => UiChannelPolicy.Decide(family?.Strategy ?? UiControlStrategy.Unsupported);

    /// <summary>通道 → 对外词（**唯一翻译点**）：台账/明细载荷都读它，禁在别处手写 <c>"property"</c>。</summary>
    /// <param name="channel">换肤通道。</param>
    private static string ChannelWord(SurfaceChannelKind channel) => channel switch
    {
        SurfaceChannelKind.OwnerDraw => "owner-draw",
        SurfaceChannelKind.Property => "property",
        _ => "unsupported",
    };

    /// <summary>是否属于 owner-draw 白名单（**兼容别名**：委托 <see cref="ResolveChannel"/>，不构成第二套判据）。</summary>
    /// <param name="control">目标控件。</param>
    public static bool IsOwnerDrawSupported(Control? control)
        => ResolveChannel(control) == SurfaceChannelKind.OwnerDraw;

    /// <summary>
    /// 非 owner-draw 控件的属性级换肤：**委托属性通道投影器**（唯一写点；不透明化与幂等比对都在投影器内）。
    /// </summary>
    private static bool ApplyFallbackTheme(Control control, ResolvedMaterial material, int? tintArgb = null)
    {
        if (!WinFormsPropertyProjector.TryApply(control, material, tintArgb, out _)) return false;
        PropertyOwned.Remove(control);
        PropertyOwned.Add(control, PropertyOwnedMarker);
        return true;
    }

    /// <summary>
    /// 声明材质：**一次 <see cref="SurfaceMaterialResolver.Resolve"/> 调用**得到闭合三态（不再手工三级 if）。
    /// <para>段序与键规则全在框架：声明 → 族槽 → 目录 → 全局 → Pending/Unresolved；宿主只负责把
    /// 「各级是否命中 + 命中到什么」查成结构事实（<see cref="SurfaceMaterialQuery"/>）。</para>
    /// <para>通道分流在调用前完成：<paramref name="needsDrawMaterial"/> 为 false（属性通道 / 未登记族）时
    /// 不进 Resolver、不产生 binding、不记缺口；逐控件行只留 Debug，Info 面由一次遍历一条汇总承担。</para>
    /// </summary>
    /// <param name="control">目标控件。</param>
    /// <param name="descriptor">描述符。</param>
    /// <param name="family">族声明（可空 = 未登记族）。</param>
    /// <param name="channel">该控件的通道（<see cref="ResolveChannel"/> 的同一事实；台账与日志都读它）。</param>
    /// <param name="needsDrawMaterial">是否需要绘制材质（owner-draw 或自绘外壳族）。</param>
    private static ResolvedMaterial? ResolveDeclaredMaterial(
        Control control, ISurfaceDescriptor descriptor, SurfaceControlFamilySpec? family,
        SurfaceChannelKind channel, bool needsDrawMaterial)
    {
        var controlType = control.GetType().Name;
        if (!needsDrawMaterial)
        {
            // 不需要绘制材质：这不是缺口，也不占 MaterialMissLogged 的「每控件一条」去重位。
            // 通道必须是**实读**的（属性通道 / 未登记族），不得在日志里一律写 property——
            // 否则「台账说属性通道、Attach 却已经不给它着色、判据说永不换肤」三处再次互斥。
            MaterialMissLogged.Forget(control);
            if (MaterialNotApplicableLogged.TryMark(control))
            {
                FrontEndDrivenLog.Log("SkinDecorator_material_not_applicable", new
                {
                    type = controlType,
                    descriptorType = descriptor.Type,
                    id = descriptor.Id,
                    name = descriptor.Name,
                    channel = ChannelWord(channel),
                });
            }

            return null;
        }

        var byName = SkinMaterialCatalog.For(descriptor.Name);
        var binding = SurfaceMaterialResolver.Resolve(new SurfaceMaterialQuery
        {
            DeclaredCount = descriptor.SkinRefs is { Count: > 0 } refs ? refs.Count : 0,
            Declared = descriptor.SkinRefs is { Count: > 0 } skinRefs ? SelectMaterial(skinRefs) : null,
            FamilySlot = family?.MaterialSlot,
            FamilySlotMaterial = family is null ? null : SkinMaterialCatalog.FamilyDraw(family.MaterialSlot),
            CatalogKey = descriptor.Name,
            CatalogContainerHit = byName is not null,
            CatalogMaterial = SelectMaterial(byName),
            CatalogCount = SkinMaterialCatalog.Count,
            Global = SkinMaterialCatalog.Global,
        });

        switch (binding)
        {
            case SurfaceMaterialBinding.Bound bound:
                MarkResolved(control, bound);
                return bound.Material;

            case SurfaceMaterialBinding.Pending pending:
                if (MaterialMissLogged.TryMark(control))
                {
                    // Pending 不是缺口：不调 RecordGap，只提示「目录还没装载」。
                    LogMaterialBinding(
                        "SkinDecorator_material_pending", control, descriptor, family,
                        pending.Trace, SurfaceGapKind.CatalogNotReady);
                }

                return null;

            case SurfaceMaterialBinding.Unresolved unresolved:
                if (MaterialMissLogged.TryMark(control))
                {
                    var gap = unresolved.Reason switch
                    {
                        SurfaceMaterialMissReason.NoBackgroundSlot => SurfaceGapKind.NoBackgroundSlot,
                        _ => SurfaceGapKind.KeyNamespaceMismatch,
                    };
                    // 真缺口才入账；「非缺口不入账」的闸门仍在 RecordGap 内部（自带 IsGap）。
                    SkinDiagnostics.RecordGap(gap);
                    LogMaterialBinding(
                        "SkinDecorator_material_unresolved", control, descriptor, family, unresolved.Trace, gap);
                }

                return null;

            default:
                // 三态闭合（构造私有），不可达。
                return null;
        }
    }

    /// <summary>缺口/Pending 的统一日志载荷（码、逐级证据与尝试链都取自框架 trace，宿主不重算）。</summary>
    private static void LogMaterialBinding(
        string eventId, Control control, ISurfaceDescriptor descriptor, SurfaceControlFamilySpec? family,
        SurfaceMaterialTrace trace, SurfaceGapKind gap)
    {
        FrontEndDrivenLog.Log(eventId, new
        {
            type = control.GetType().Name,
            descriptorType = descriptor.Type,
            id = descriptor.Id,
            name = descriptor.Name,
            skinRefs = trace.DeclaredCount,
            family = family?.TypeKey,
            familySlot = trace.FamilySlot,
            catalogKey = trace.CatalogKey,
            catalogMiss = SurfaceMaterialGap.Code(gap),
            catalogEntries = trace.CatalogCount,
            fallback = trace.Render(),
            attempts = string.Join(",", trace.Attempts),
        });
    }

    /// <summary>
    /// 解析成功：撤销 miss 标记，并在「此前记过 miss」或「首次命中全局回退」时补一条 resolved。
    /// <para>日志是事件流，不得让历史 miss 顶替当前状态；<c>source=global</c> 让「全局回退命中」可见
    /// （渲染后端会用它落笔，绑定必须与渲染同口径）。</para>
    /// </summary>
    private static void MarkResolved(Control control, SurfaceMaterialBinding.Bound bound)
    {
        var recovered = MaterialMissLogged.Forget(control);
        MaterialNotApplicableLogged.Forget(control);
        // 材质身份入批（判据：backdrop 层只该出现在卡面这一层；区域层 0 层）。
        var globalHit = bound.Source == SurfaceMaterialSource.Global;
        var globalFirst = globalHit && GlobalFallbackLogged.TryMark(control);
        // 离开全局回退后重置，下一次回退才能再报一次（命中期间不重置，避免每次重挂都刷）。
        if (!globalHit) GlobalFallbackLogged.Forget(control);
        if (!recovered && !globalFirst) return;

        // 「恢复/首次回退」是本批的可解释子集：逐控件行只留 Debug 明细。
        FrontEndDrivenLog.Log("SkinDecorator_material_resolved", new
        {
            type = control.GetType().Name,
            name = control.Name,
            material = bound.Material.MaterialId,
            source = bound.Source.ToString().ToLowerInvariant(),
        });
    }

    /// <summary>槽优先选择（唯一实现：<see cref="SurfaceSlotSelection"/>）。</summary>
    private static ResolvedMaterial? SelectMaterial(IReadOnlyDictionary<string, ResolvedMaterial>? materials)
        => SurfaceSlotSelection.SelectBackground(materials);

    /// <summary>
    /// 面降级诊断去重（每控件一条，键 = 族|材质|档位|两个判定位）。
    /// <para>与 <see cref="MaterialMissLogged"/> 分表；键随材质/档位变化，换档后仍能重新提示。</para>
    /// </summary>
    private static readonly ConditionalWeakTable<Control, FaceDiagnosticState> FaceDiagnosticLogged = new();

    /// <summary>材质未命中的逐级诊断（每控件一条；与面降级分表，互不吞并）。</summary>
    private static readonly PerControlOnce<Control> MaterialMissLogged = new();

    /// <summary>「属性通道不需要绘制材质」的逐控件明细（每控件一条；**不是缺口**，不占 <see cref="MaterialMissLogged"/>）。</summary>
    private static readonly PerControlOnce<Control> MaterialNotApplicableLogged = new();

    /// <summary>首次命中全局回退（每控件一条；离开回退后重置，再次回退可再报）。</summary>
    private static readonly PerControlOnce<Control> GlobalFallbackLogged = new();

    private sealed class FaceDiagnosticState
    {
        /// <summary>最近一次已落盘的降级键（空 = 当前无降级）。</summary>
        internal string Key = string.Empty;
    }

    /// <summary>解析器是否把该面记为「alpha 被压平」（唯一判据 = 材质 issues 的 face-degraded + alpha-opaque-only）。</summary>
    private static bool HasAlphaOpaqueFlattening(ResolvedMaterial material)
    {
        foreach (var issue in material.Issues)
        {
            if (!string.Equals(issue.Code, "face-degraded", StringComparison.Ordinal)) continue;
            if (issue.Detail.IndexOf(
                    UiAlphaRules.ReasonOpaqueOnly, StringComparison.Ordinal) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>面降级的三个判定位（**单一判定**）：任一为真即降级；<see cref="Reason"/> 是受控码。</summary>
    private readonly record struct FaceDegradation(
        SurfaceFallbackStep Step,
        bool BelowMinimum,
        bool GlassSimulationLost,
        bool OpaqueFlattened)
    {
        internal bool Any => BelowMinimum || GlassSimulationLost || OpaqueFlattened;

        internal string Reason => BelowMinimum
            ? "below-minimum"
            : GlassSimulationLost
                ? "glass-simulation-lost"
                : OpaqueFlattened ? "alpha-opaque-flattened" : "-";
    }

    /// <summary>
    /// 面降级的唯一判定实现（日志与帧事实共用；禁在别处重写这三个谓词）。
    /// <para>三者在 <c>MinimumStep=L2SolidFace</c> 时并不等价（前两者都假、第三者为真），故三个判定位都保留。</para>
    /// </summary>
    private static FaceDegradation DescribeDegradation(
        SurfaceControlFamilySpec family, ResolvedMaterial material)
    {
        var step = material.FallbackStep;
        // 回落梯度裁决（单一入口）：越级事实与玻璃仿真丢失由 FallbackLadder 给出，宿主不再各写一个比较。
        var judgment = FallbackLadder.Judge(
            step, family.MinimumStep, family.FallbackPolicy == SurfaceFallbackPolicy.RequireGlassFace);
        var belowMinimum = judgment.BelowMinimum;
        var glassSimulationLost = judgment.GlassSimulationLost;
        // 第三判位（诊断 07 A3）：属性通道的 alpha 被预合成（L2）既不越过族最低档、也不「丢失玻璃仿真」，
        // 两道旧判位都为假 ⇒ 平涂静默。这里只认解析器给出的结构事实（issues 里的 alpha-opaque-only）。
        var opaqueFlattened = step == SurfaceFallbackStep.L2SolidFace
                              && ResolveChannelOf(family) == SurfaceChannelKind.Property
                              && HasAlphaOpaqueFlattening(material);
        return new FaceDegradation(step, belowMinimum, glassSimulationLost, opaqueFlattened);
    }

    /// <summary>
    /// 控件面降级读面（帧事实来源）：<paramref name="reason"/>=null ⇒ 未降级。
    /// <para>与 <see cref="LogFaceDegradation"/> 共用 <see cref="DescribeDegradation"/>，不构成第二套判定。</para>
    /// </summary>
    public static void TryGetDegradation(
        Control control, ResolvedMaterial material, out string step, out string? reason)
    {
        step = material.FallbackStep.ToString();
        reason = null;
        var family = WinFormsControlFamilyMap.Resolve(control, null);
        if (family is null) return;

        var degradation = DescribeDegradation(family, material);
        if (degradation.Any) reason = degradation.Reason;
    }

    /// <summary>
    /// C2 降级可见化（**一次判定、一条日志**）：越过族契约最低档用专用键；
    /// 其余降级（玻璃仿真丢失 / alpha 压平）只进帧事实账（<c>ui_frame_facts.degradedByReason</c>），不再逐控件落 Info。
    /// <para>去重键 = 族 + 材质 + 档位 + 三个判定位：换档/换材质会重新提示，状态恢复后再次降级也会重新提示。</para>
    /// </summary>
    private static void LogFaceDegradation(Control control, SurfaceControlFamilySpec family, ResolvedMaterial material)
    {
        var degradation = DescribeDegradation(family, material);
        var step = degradation.Step;

        var state = FaceDiagnosticLogged.GetValue(control, static _ => new FaceDiagnosticState());
        if (!degradation.Any)
        {
            state.Key = string.Empty;
            return;
        }

        // G7 单源：去重键 = 主体(类型|族|材质) + 形状(档位|玻璃丢失|压平)，放行由 EmitOnShape 决定。
        var subject = control.GetType().Name + "|" + family.TypeKey + "|" + material.MaterialId;
        var shape = step.ToString()
                    + "|" + (degradation.BelowMinimum ? "1" : "0")
                    + "|" + (degradation.GlassSimulationLost ? "1" : "0")
                    + "|" + (degradation.OpaqueFlattened ? "1" : "0");
        // 诊断快照只保留最近形状（观测面，不参与放行判定）。
        state.Key = shape;

        // 模板占位符已冻结：只有「越过最低档」保留专用键（带 minimum/policy），其余降级由事实账承载。
        if (!degradation.BelowMinimum) return;

        SurfaceLogEmission.EmitOnShape(
            SurfaceLogEmission.FaceBelowMinimumKey,
            subject,
            shape,
            () => FrontEndDrivenLog.Log("SkinDecorator_fallback_below_minimum", new
            {
                type = control.GetType().Name,
                family = family.TypeKey,
                material = material.MaterialId,
                step = step.ToString(),
                minimum = family.MinimumStep.ToString(),
                policy = family.FallbackPolicy.ToString(),
            }));
    }

    /// <summary>
    /// 属性通道材质：段序（声明 Id → 声明 Name → 全局属性材质）的**唯一实现在 <see cref="SurfacePropertyMaterialPolicy"/>**，此处只转发。
    /// <para>族属性槽与「未登记族的兼容回退」由装配分部（<c>Attach</c>）按族登记状态处理，故本入口按
    /// 「已登记族、无族槽」调用：既不在这里第二次决定族槽，也不重复兼容规则
    /// （该规则在 <see cref="SurfacePropertyMaterialSource.LegacyFallbackOverride"/> 处打标）。</para>
    /// </summary>
    private static ResolvedMaterial? SelectPropertyMaterial(ISurfaceDescriptor descriptor)
        => SurfacePropertyMaterialPolicy.Resolve(
            descriptor.Id, descriptor.Name, familySlot: null, familyRegistered: true).Material;
}
