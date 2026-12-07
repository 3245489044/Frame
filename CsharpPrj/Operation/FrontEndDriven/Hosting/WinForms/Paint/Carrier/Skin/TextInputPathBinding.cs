#nullable enable

using System;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.InputSurface;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;
using Modules.CapabilityResolution;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Carrier;
using SurfaceMaterial.Framework;

namespace FrontEndDriven.WinForms.Paint.Carrier.Skin;

/// <summary>
/// 文本输入路径在 WinForms 装配期的**唯一接线点**（C2 shadow）：只计算并缓存决策，不写像素。
/// <para>开关全关 ⇒ 决策恒为 P1，像素行为与接线前完全一致；开启只改变 shadow 决策，
/// 执行端（子类化/自绘）仍留到 C3/C4。</para>
/// <para>控件类型只在本绑定层映射为语义 profile（<see cref="InputSurfaceControlMap"/>），
/// 裁决器 <see cref="TextInputPathPolicy"/> 不读控件实例或类型。</para>
/// </summary>
internal static class TextInputPathBinding
{
    private sealed record Shadow(string Signature, TextInputPathDecision Decision);

    private static readonly ConditionalWeakTable<Control, Shadow> Shadows = new();

    /// <summary>装配期观察一次：解析 profile/宿主面事实，缓存决策，签名变化才记账。</summary>
    /// <param name="control">目标控件。</param>
    internal static void Observe(Control control)
    {
        if (control.IsDisposed) return;

        var profile = ProfileOf(control);
        if (profile is null) return;

        var options = TextInputPathSwitches.Current;
        var request = new TextInputPathRequest(
            profile,
            CarrierOf(control),
            HostFaceOf(control),
            options.SubclassHostOptIn,
            options.CustomEditorOptIn,
            options.RealBackdropRequired,
            EditableOf(control) ?? true);

        var decision = TextInputPathPolicy.Decide(request);
        var signature = SignatureOf(decision);
        var applied = decision.Path == TextInputPath.SubclassHost;
        if (Shadows.TryGetValue(control, out var current) && current.Signature == signature)
        {
            // 同签名也必须核对执行端租约：外部 Dispose/Detach 后，下一次 Observe 是自愈入口。
            if (applied) TextInputHostSubclass.EnsureInstalled(control);
            return;
        }

        Shadows.AddOrUpdate(control, new Shadow(signature, decision));

        // C3 执行端：只有 P2b 会真正接管客户区背景；P3 尚无执行端（默认关），一律回原生绘制。
        if (applied) TextInputHostSubclass.Install(control);
        else TextInputHostSubclass.Detach(control);

        FrontEndDrivenLog.Log("TextInputPath_decision", new
        {
            component = profile.ComponentId,
            path = decision.Path.ToString(),
            cost = decision.Cost.ToString(),
            alpha = decision.Face.Alpha.ToString(),
            step = decision.Face.Step?.ToString() ?? string.Empty,
            face = decision.OwnerOf(TextInputAspect.Face).ToString(),
            realtime = decision.SatisfiesRealBackdrop,
            budget = decision.NeedsRegressionBudget,
            applied,
            reasons = string.Join(",", decision.Reasons),
        });
    }

    /// <summary>停用并删除该控件的路径签名/执行端（所有通道 Detach、Disable 的共同清理点）。</summary>
    internal static void Deactivate(Control control)
    {
        Shadows.Remove(control);
        TextInputHostSubclass.Detach(control);
    }

    /// <summary>读取已缓存的路径决策（执行端 C3/C4 使用；未接线 ⇒ false）。</summary>
    /// <param name="control">目标控件。</param>
    /// <param name="decision">路径决策。</param>
    internal static bool TryGet(Control control, out TextInputPathDecision decision)
    {
        if (Shadows.TryGetValue(control, out var shadow))
        {
            decision = shadow.Decision;
            return true;
        }

        decision = null!;
        return false;
    }

    /// <summary>控件 → 语义 profile：只走数据映射，不在此判材质/alpha/写者。</summary>
    private static InputSurfaceProfile? ProfileOf(Control control)
    {
        var binding = InputSurfaceControlMap.Resolve(
            TypeKeyOf(control), MultilineOf(control), EditableOf(control));
        if (!binding.IsSupported) return null;

        var profile = InputSurfaceProfiles.Profile(binding.ProfileId);
        // 只接带「可编辑文本值」的输入面；按钮等非文本 profile 不进入本路径。
        return profile?.Part("value") is { Kind: InputPartKind.Content, Content: SurfaceContentKind.Text }
            ? profile
            : null;
    }

    /// <summary>控件族 → 载体能力（绑定层数据选择；裁决器只读能力位）。</summary>
    private static InputSurfaceCarrierContext CarrierOf(Control control)
        => control switch
        {
            RichTextBox => InputSurfaceCarrierContext.WinFormsRichText,
            ComboBox => InputSurfaceCarrierContext.WinFormsChoice,
            _ => InputSurfaceCarrierContext.WinFormsText,
        };

    /// <summary>文本族运行时类型键（绑定层唯一类型映射；裁决器不读类型）。</summary>
    private static string TypeKeyOf(Control control)
        => control switch
        {
            RichTextBox => "richtextbox",
            MaskedTextBox => "maskedtextbox",
            TextBoxBase => "textbox",
            ComboBox => "combobox",
            _ => string.Empty,
        };

    private static bool MultilineOf(Control control)
        => control is TextBoxBase text && text.Multiline;

    private static bool? EditableOf(Control control)
        => control switch
        {
            TextBoxBase text => !text.ReadOnly,
            ComboBox combo => combo.DropDownStyle != ComboBoxStyle.DropDownList,
            _ => null,
        };

    /// <summary>
    /// 宿主面事实（只读）：WinForms 只有整窗合成快照，没有实时采样。
    /// <para>有快照 ⇒ 宿主 face 可用，但必须标 <c>IsSnapshot</c> 且档位不得优于 L2。</para>
    /// </summary>
    private static InputHostFace HostFaceOf(Control control)
    {
        var form = control.FindForm();
        if (form is null || form.IsDisposed) return InputHostFace.None;

        var lookup = SurfaceRefreshHost.LookupSnapshot(form);
        if (lookup.Snapshot is null) return InputHostFace.None;

        return new InputHostFace(true, SurfaceFallbackStep.L2SolidFace, true);
    }

    private static string SignatureOf(TextInputPathDecision decision)
        => string.Join(
            "|",
            decision.Path,
            decision.Cost,
            decision.Face.Alpha,
            decision.Face.Step?.ToString() ?? string.Empty,
            decision.SatisfiesRealBackdrop,
            decision.NeedsRegressionBudget,
            string.Join(",", decision.Reasons));
}
