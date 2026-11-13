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

                // 属性通道不产出像素：PropertyOwned 只证明 BackColor 被写过一次，不证明渲染正确。
                // 结论必须是「不适用/不可判定」，不得再以结构事实冒充像素判据的 Pass。
                return JudgmentFact.NotApplicable(
                    axis, subject, "skin.property-channel-pixels-undecidable",
                    $"控件 '{subject}' 的属性通道已接管（propertyOwned=1, catalog={catalog}），"
                    + "但该通道不产出像素证据：渲染正确性不可判定；"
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
}
