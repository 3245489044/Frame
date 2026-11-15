#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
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
/// 皮肤装饰器·判据分部：单控件换肤通道的**唯一读取面**（断言/诊断只经这里取结论，不穿透状态表）。
/// <para>owner-draw 判像素材质是否挂载；property 通道只判结构归属，**不产出 Pass**（属性写过 ≠ 渲染正确）。</para>
/// <para>property 通道的可判定失败只有两种：投影未接管、档位越过**族声明的最低档**
/// （<see cref="SurfaceControlFamilySpec.MinimumStep"/>）。「声明玻璃但只到 L2」不在此列——
/// 那是族声明已接受的降级，必须留降级记录而不是恒红。</para>
/// </summary>
public static partial class SkinDecorator
{
    /// <summary>
    /// 单控件换肤判据（断言/诊断的唯一读取面）：按通道给出"该通道下是否达成"。
    /// <para>owner-draw ⇒ 绘制材质必须挂载；property ⇒ **只判结构归属，不产出 Pass**：
    /// 「属性被投影器写过」不构成像素证据，渲染正确性在该通道下不可判定（NotApplicable），
    /// 需要像素导出 / 区域采样 / 期望色（金样）另行判定。</para>
    /// <para>目录未装载（<c>catalog=0</c>）判 <c>Pending</c>（⊥，不是"未挂载材质"）。</para>
    /// </summary>
    /// <param name="control">目标控件。</param>
    public static JudgmentFact Judge(Control? control)
    {
        const string axis = "skin.channel";
        var subject = SubjectOf(control);
        if (control is null)
        {
            return JudgmentFact.NotApplicable(axis, subject, "no-control", "控件为 null（无判据主体）");
        }

        if (!Enabled)
        {
            return JudgmentFact.Fail(axis, subject, "skin.disabled", "皮肤装饰未启用（Enabled=false）");
        }

        var catalog = SkinMaterialCatalog.Count;
        switch (ResolveChannel(control))
        {
            case SurfaceChannelKind.Property:
            {
                var owned = IsPropertyChannelOwned(control);
                if (!owned)
                {
                    var counts = JudgmentCounts.Of(("catalog", catalog), ("propertyOwned", 0));
                    return JudgmentFact.Fail(axis, subject, "skin.property-channel-unowned",
                        $"控件 '{subject}' 走属性通道但材质投影未接管", counts);
                }

                // 期望值只取族声明（最低档），不在判据侧另立阈值；族缺失时按未登记处理（通道已判 Property，必非 null）。
                var family = WinFormsControlFamilyMap.Resolve(control, null);

                // 归属事实只读装配期定稿的同一份（Attach 写入），不在断言路径重解析材质。
                PropertyFaceFacts.TryGetValue(control, out var face);

                // 可判定失败：档位越过**族声明的最低档** ⇒ 真降级（L3 取父色 / L4 强调色 / L5 不可表达）。
                // 期望值取自族声明（SurfaceControlFamilySpec.MinimumStep），不在此另写一个阈值。
                if (face?.Face.Step is { } step && family is not null
                    && !SurfaceFallbackStepPolicy.MeetsMinimum(step, family.MinimumStep))
                {
                    return JudgmentFact.Fail(axis, subject, "skin.face-below-minimum",
                        $"控件 '{subject}' 的属性面档位 {step} 越过族 '{family.TypeKey}' 声明的最低档 "
                        + $"{family.MinimumStep}（reason={face.Face.Reason}, slot={face.Face.Slot}）");
                }

                // 属性通道不产出像素：PropertyOwned 只证明 BackColor 被写过一次，不证明渲染正确。
                // 结论必须是「不适用/不可判定」，不得再以结构事实冒充像素判据的 Pass。
                // 声明玻璃而只到 L2（alpha 已预合成）、或该槽在属性通道契约里没有裁决，都是**已登记的降级**，
                // 不是失败：期望值 = 族声明最低档；契约覆盖缺口由 contract-* 判据负责，不在逐控件断言里重复判红。
                var degraded = face is null
                    ? string.Empty
                    : face.Face.Verdict is null
                        ? $"；slot-verdict=missing, reason={face.Face.Reason}"
                        : face.Face.Verdict == SurfaceGlassVerdict.Glass && !face.Face.GlassIntent
                            ? $"；declared=glass, delivered={face.Face.Step?.ToString() ?? "-"}, reason={face.Face.Reason}"
                            : string.Empty;
                return JudgmentFact.NotApplicable(
                    axis, subject, "skin.property-channel-pixels-undecidable",
                    $"控件 '{subject}' 的属性通道已接管（propertyOwned=1, catalog={catalog}）" + degraded
                    + "，但该通道不产出像素证据：渲染正确性不可判定；"
                    + "需要像素导出 / 区域采样 / 期望色（金样 PNG）才能判定");
            }

            case SurfaceChannelKind.OwnerDraw:
            {
                var material = MaterialOf(control);
                var counts = JudgmentCounts.Of(("catalog", catalog), ("material", material is null ? 0 : 1));
                if (material is not null)
                {
                    return JudgmentFact.Pass(axis, subject, counts, "owner-draw:" + material.MaterialId);
                }

                return catalog == 0
                    ? JudgmentFact.Pending(axis, subject, "skin.catalog-not-ready",
                        "材质目录尚未装载（catalog=0；装饰早于目录）", counts)
                    : JudgmentFact.Fail(axis, subject, "skin.material-unresolved",
                        $"目录已装载 {catalog} 条，但控件 '{subject}' 无绘制通道材质", counts);
            }

            default:
                return JudgmentFact.Fail(axis, subject, "skin.unsupported-control",
                    $"控件类型 {control.GetType().Name} 不在任何换肤通道（永不换肤）");
        }
    }

    private static string SubjectOf(Control? control)
        => control is null
            ? "(null)"
            : string.IsNullOrWhiteSpace(control.Name) ? control.GetType().Name : control.Name;

    /// <summary>该控件的属性通道（BackColor）是否已由材质投影器接管（唯一写者判据）。</summary>
    /// <param name="control">目标控件。</param>
    public static bool IsPropertyChannelOwned(Control? control)
        => control is not null && PropertyOwned.TryGetValue(control, out _);

    /// <summary>
    /// 属性面归属（**唯一读取面**）：同一张逐槽裁决表（属性通道契约）+ 解析器档位 ⇒ 本控件的玻璃归属与可枚举限制。
    /// <para><b>fail-closed</b>：<see cref="SurfaceGlassVerdict.Glass"/> 只是槽级**声明**；本面是否真的按玻璃兑现，
    /// 必须由可透面能力推出（<see cref="ResolvedMaterial.FallbackStep"/> ≤ <see cref="SurfaceFallbackStep.L1Emulated"/>）。
    /// 属性通道的实心面只接受不透明值 ⇒ 解析期判 <see cref="SurfaceFallbackStep.L2SolidFace"/>（alpha 已预合成 A=255），
    /// 此时**不得**再记 <c>glass-emulated</c>：<see cref="PropertyFaceVerdict.GlassIntent"/> 为 false，
    /// 原因码落 <c>carrier-unmet:backdrop</c>，档位在 <see cref="PropertyFaceVerdict.Step"/> 显式给出 L2。
    /// 材质未解析同样按不可兑现处理（<c>face-unsupported</c>），不假设「未知即可透」。</para>
    /// <para><see cref="SurfaceGlassVerdict.NonGlass"/> = 该槽显式不承接 backdrop（<c>decor=""</c> 或叶子槽例外），
    /// 实心是**该槽的声明结论**，不是「整条属性通道早退」。</para>
    /// </summary>
    /// <param name="control">目标控件（提供族兜底）。</param>
    /// <param name="family">族声明（可空 ⇒ 按控件解析）。</param>
    /// <param name="material">属性通道材质（可空 ⇒ 只给槽级结论，限制项为空）。</param>
    public static PropertyFaceVerdict PropertyFaceOf(
        Control? control, SurfaceControlFamilySpec? family = null, ResolvedMaterial? material = null)
    {
        family ??= control is null ? null : WinFormsControlFamilyMap.Resolve(control, null);
        var slot = family?.MaterialSlot ?? string.Empty;
        var contract = SkinDiagnostics.PropertyContract;
        // 属性通道契约缺失 ⇒ 显式「契约缺失」，**不得**回落到 draw 契约裁决（两个通道的准入不是同一事实）。
        if (contract.SlotVerdicts.Count == 0)
        {
            return new PropertyFaceVerdict(
                slot, null, contract.BackdropAdmission, false, material?.FallbackStep,
                SurfaceReasonCode.Of(SurfaceReason.PropertyContractMissing),
                Array.Empty<string>());
        }

        SurfaceSlotVerdict? row = null;
        foreach (var verdict in contract.SlotVerdicts)
        {
            if (!string.Equals(verdict.Slot, slot, StringComparison.Ordinal)) continue;
            row = verdict;
            break;
        }

        // 限制项 = 解析器按「层 × 图元 × 通道」逐条给出的问题码（声明投影，不是按控件类型另立的名单）。
        var limits = material is null
            ? Array.Empty<string>()
            : material.Issues.Select(issue => issue.Code + ":" + issue.Detail).ToArray();
        var verdictOfSlot = row?.Verdict;
        // 声明要玻璃 ≠ 本通道能兑现玻璃：可透能力是唯一判据，缺一即 fail-closed。
        var glassIntent = verdictOfSlot == SurfaceGlassVerdict.Glass && IsGlassCapable(material);
        var reason = verdictOfSlot switch
        {
            SurfaceGlassVerdict.Glass => glassIntent
                ? SurfaceReasonCode.GlassEmulated(SurfaceReasonCode.ChannelPropertyFace)
                : material is null
                    ? SurfaceReasonCode.Of(SurfaceReason.FaceUnsupported)
                    : SurfaceReasonCode.CarrierUnmet(SurfaceReasonCode.CapabilityBackdrop),
            SurfaceGlassVerdict.NonGlass => SurfaceReasonCode.SlotNotGlass(slot),
            SurfaceGlassVerdict.CarrierUnmet => SurfaceReasonCode.CarrierUnmet(SurfaceReasonCode.CapabilityBackdrop),
            SurfaceGlassVerdict.NotDelivered or SurfaceGlassVerdict.Undeclared
                => SurfaceReasonCode.Declaration(verdictOfSlot.Value.ToString().ToLowerInvariant()),
            _ => slot.Length == 0
                ? SurfaceReasonCode.Of(SurfaceReason.FamilyUnregistered)
                : SurfaceReasonCode.SlotUnclaimed(slot),
        };

        return new PropertyFaceVerdict(
            slot,
            verdictOfSlot,
            contract.BackdropAdmission,
            glassIntent,
            material?.FallbackStep,
            reason,
            limits);
    }

    /// <summary>
    /// 该属性面在**本通道**是否具备兑现玻璃的可透能力（fail-closed 的唯一判据）。
    /// <para><b>这不是阈值，是对一条可反驳前提的引用</b>：「L2SolidFace 的定义就是 alpha 已被预合成成 A=255，
    /// 从 L2 起该面不可能通透」（<see cref="SurfaceFallbackStep.L2SolidFace"/> 的枚举注释）。</para>
    /// <para>前提的生产者（全链可追）：
    /// ① <c>SurfaceResolver.ResolveMaterial</c> 在 <c>SurfaceResolver.cs:484-488</c> 把该通道 fill/gradient 的 alpha 能力
    /// 读成 <c>faceAcceptsAlpha</c>（属性通道声明 <c>property_fill=supported-opaque</c> ⇒ false）；
    /// ② <c>SurfaceTransparencyPolicy.Negotiate</c>（<c>SurfaceTransparencyPolicy.cs:97-102</c>）据此给 <c>PrecompositeOpaque</c>；
    /// ③ <c>SurfaceTransparencyPolicy.Decide</c>（<c>:123-126</c>）把 <c>PrecompositeOpaque</c> 落成
    /// <c>L2SolidFace</c> + <c>alpha-opaque-only</c>；④ <c>SurfaceResolver.cs:594</c> 把它写进 <see cref="ResolvedMaterial.FallbackStep"/>。
    /// 符号形态的同一事实见 <c>SurfaceTransparencyPolicy.cs:147</c>（<c>plan.Alpha != PrecompositeOpaque</c> = 保留 alpha）：
    /// 本判据是该式在「已解析材质」上的投影，两者不一致即为缺陷。</para>
    /// <para><b>前提变化时本判据必须跟着变</b>：若 ③ 不再把「预合成不透明」映射到 L2，或 ① 的属性通道出现接受 alpha 的
    /// 实心面图元（<c>property_fill</c> 改为 supported），则「L2 = 不可透」不成立，此处应按
    /// <see cref="SurfaceAlphaHandling"/> 的裁决结果改写，而不是继续按档位名比较。
    /// 反向验证：把 <c>property_fill</c> 改成接受 alpha 后重跑，若本函数仍返回 false（档位仍停在 L2）⇒ ③ 才是真正的生产者；
    /// 若档位随声明变到 L0/L1 ⇒ ① 是生产者。两者只可能有一个成立。</para>
    /// </summary>
    /// <param name="material">属性通道材质（null ⇒ false：不猜「未知即可透」）。</param>
    private static bool IsGlassCapable(ResolvedMaterial? material)
        => material is not null
           && material.FallbackStep is SurfaceFallbackStep.L0Full or SurfaceFallbackStep.L1Emulated;

    /// <summary>
    /// 属性面归属的结构事实（由 <see cref="PropertyFaceOf"/> 产出；不可判定用 <see cref="Verdict"/> = <c>null</c> 表达，
    /// 不伪造 NonGlass）。
    /// <para><see cref="GlassIntent"/> = 声明要求玻璃 **且** 本通道可透能力够（fail-closed）；只有它为真时
    /// 才允许输出 <c>glass-emulated</c>。为假而 <see cref="Verdict"/> 仍为 Glass，表示「声明要、兑现不了」——
    /// 该组合是**已登记的降级**（原因码 + L2 档位），由 <see cref="Judge"/> 写进证据串，不判红。</para>
    /// </summary>
    /// <param name="Slot">族声明的材质槽。</param>
    /// <param name="Verdict">逐槽裁决（<c>null</c> = 该槽未进裁决表）。</param>
    /// <param name="Admission">属性通道的 backdrop 准入等级（由声明三态映射一次）。</param>
    /// <param name="GlassIntent">是否按声明**且按本通道能力**参与玻璃（fail-closed 结论）。</param>
    /// <param name="Step">属性通道材质的回落档位（L2 = alpha 已预合成，玻璃不可兑现）。</param>
    /// <param name="Reason">稳定原因码（Glass/NonGlass/CarrierUnmet/声明未兑现/未登记族）。</param>
    /// <param name="Limits">可枚举限制（解析器逐层问题码；空 = 材质无受限层）。</param>
    public readonly record struct PropertyFaceVerdict(
        string Slot,
        SurfaceGlassVerdict? Verdict,
        SurfaceBackdropAdmission Admission,
        bool GlassIntent,
        SurfaceFallbackStep? Step,
        string Reason,
        IReadOnlyList<string> Limits);

    /// <summary>最近一次属性面投影的结构事实（<see cref="Attach"/> 写、<see cref="Judge"/> 读；卸除即清，禁陈旧）。</summary>
    private static readonly ConditionalWeakTable<Control, PropertyFaceRecord> PropertyFaceFacts = new();

    /// <summary>属性面事实（归属结论 + 是否真的落笔；两者分开，写失败不得改写归属）。</summary>
    private sealed class PropertyFaceRecord
    {
        internal PropertyFaceRecord(in PropertyFaceVerdict face, bool themed)
        {
            Face = face;
            Themed = themed;
        }

        internal PropertyFaceVerdict Face { get; }

        internal bool Themed { get; }
    }

    /// <summary>装配期定稿一份属性面事实（与落笔结果一起存）。</summary>
    /// <param name="control">目标控件。</param>
    /// <param name="face">归属结论。</param>
    /// <param name="themed">属性面是否真的被写过。</param>
    internal static void RecordPropertyFace(Control control, in PropertyFaceVerdict face, bool themed)
        => PropertyFaceFacts.AddOrUpdate(control, new PropertyFaceRecord(face, themed));

    /// <summary>清掉属性面事实（卸除/换通道/切 owner-draw 时调用；禁让断言读到上一次的结论）。</summary>
    /// <param name="control">目标控件。</param>
    private static void ClearPropertyFace(Control control) => PropertyFaceFacts.Remove(control);

    /// <summary>属性面归属的最后一条已落盘结论（按 槽|裁决|准入|档|落笔 去重；换档/换材质会重新提示）。</summary>
    private static readonly ConditionalWeakTable<Control, string> PropertyFaceLogged = new();

    /// <summary>落一条属性面归属事实（每控件同结论只一条；<c>limits</c> 是可枚举的不支持理由）。</summary>
    /// <param name="control">目标控件。</param>
    /// <param name="family">族声明。</param>
    /// <param name="material">属性通道材质。</param>
    /// <param name="face">归属结论。</param>
    /// <param name="themed">属性面是否真的被写过（false = 无可用不透明面）。</param>
    private static void LogPropertyFace(
        Control control, SurfaceControlFamilySpec? family, ResolvedMaterial? material,
        in PropertyFaceVerdict face, bool themed)
    {
        // 去重键含 reason/limits：材质换色/换档但 verdict/step 未变时，旧键会把新事实折叠掉
        // （诊断 07 A3：alpha-opaque-only 落在 limits，不进键就看不见）。
        var key = string.Join(
            "|", face.Slot, face.Verdict?.ToString() ?? "-", face.Admission.ToString(),
            face.Step?.ToString() ?? "-", themed ? "1" : "0",
            face.Reason, string.Join(";", face.Limits));
        if (PropertyFaceLogged.TryGetValue(control, out var last) && string.Equals(last, key, StringComparison.Ordinal))
            return;

        PropertyFaceLogged.AddOrUpdate(control, key);
        FrontEndDrivenLog.Log("SkinDecorator_property_face", new
        {
            type = control.GetType().Name,
            control = control.Name,
            family = family?.TypeKey,
            slot = face.Slot,
            verdict = face.Verdict?.ToString() ?? "-",
            admission = face.Admission.ToString(),
            glassIntent = face.GlassIntent,
            reason = themed ? face.Reason : SurfaceReasonCode.Of(SurfaceReason.FaceUnsupported),
            step = face.Step?.ToString(),
            material = material?.MaterialId,
            limits = string.Join(";", face.Limits),
        });
    }
}
