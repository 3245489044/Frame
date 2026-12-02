#nullable enable

using System;
using System.Collections.Generic;
using Card.Contract.Plan;
using FrontEndDriven.WinForms.Paint.Carrier.Skin;
using Modules.CapabilityResolution;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Carrier;
using SurfaceMaterial.Framework;

namespace FrontEndDriven.InputSurface;

/// <summary>文本输入面的兑现路径（按「谁拥有客户区」区分，不按控件类型）。</summary>
public enum TextInputPath
{
    /// <summary>P1：属性预合成面；原生内容/光标/选区/IME 全保留。</summary>
    PrecompositeFace = 0,

    /// <summary>P2a：宿主面承接 face，控件自己不画面（要求内容可独立成层）。</summary>
    HostUnderlay = 1,

    /// <summary>P2b：进程内子类化，把宿主面快照 blit 进客户区（静态快照，封顶 L1）。</summary>
    SubclassHost = 2,

    /// <summary>P3：自绘编辑器，face 与全部 chrome 由适配器拥有（仅显式 opt-in）。</summary>
    CustomEditor = 3,
}

/// <summary>路径代价（只用于裁决与文档排序，不参与渲染）。</summary>
public enum TextInputPathCost
{
    Low = 0,
    Medium = 1,
    High = 2,
    VeryHigh = 3,
}

/// <summary>文本输入面的六个独立维度（只有 Face 产生面像素）。</summary>
public enum TextInputAspect
{
    Face = 0,
    Caret = 1,
    Selection = 2,
    ImeComposition = 3,
    Scroll = 4,
    Dpi = 5,
}

/// <summary>维度归属（谁负责该维度的像素/行为）。</summary>
public enum TextInputAspectOwner
{
    /// <summary>属性投影器写 BackColor（唯一属性写点）。</summary>
    PropertyFace = 0,

    /// <summary>宿主/窗口面承接，控件自己不写该像素。</summary>
    HostFace = 1,

    /// <summary>平台/控件类绘制；本栈只记账。</summary>
    Platform = 2,

    /// <summary>本栈适配器/自绘编辑器绘制。</summary>
    Adapter = 3,

    /// <summary>显式不可兑现（带原因码）。</summary>
    Unsupported = 4,
}

/// <summary>单个维度的归属结果。</summary>
/// <param name="Aspect">维度。</param>
/// <param name="Owner">归属。</param>
public sealed record TextInputAspectOwnership(TextInputAspect Aspect, TextInputAspectOwner Owner);

/// <summary>路径裁决的输入（全部为能力/声明事实，不含控件实例与控件类型）。</summary>
/// <param name="Profile">语义 profile（部件声明单源）。</param>
/// <param name="Carrier">载体能力（含原生输入能力位）。</param>
/// <param name="HostFace">宿主/页面 face 事实。</param>
/// <param name="SubclassHostOptIn">是否显式允许 P2b 子类化。</param>
/// <param name="CustomEditorOptIn">是否显式允许 P3 自绘编辑器。</param>
/// <param name="RealBackdropRequired">是否要求实时背板（模糊/动画跟随）。</param>
/// <param name="ControlEditable">控件可编辑事实（仅影响 Content/Chrome 的可适用性）。</param>
public sealed record TextInputPathRequest(
    InputSurfaceProfile Profile,
    InputSurfaceCarrierContext Carrier,
    InputHostFace HostFace,
    bool SubclassHostOptIn = false,
    bool CustomEditorOptIn = false,
    bool RealBackdropRequired = false,
    bool ControlEditable = true);

/// <summary>
/// 路径生效的载体/face 变体（执行端唯一输入）：C3/C4 只读本结构，不再各自写一份规范化。
/// </summary>
/// <param name="Carrier">该路径下的有效载体能力。</param>
/// <param name="Face">该路径下的有效 face 绑定。</param>
public readonly record struct TextInputPathVariant(
    InputSurfaceCarrierContext Carrier,
    InputSurfacePartBinding Face);

/// <summary>路径裁决结果：路径 + 代价 + face 解析 + 六维归属 + 原因码。</summary>
/// <param name="Path">选中的路径。</param>
/// <param name="Cost">结构代价。</param>
/// <param name="Face">face 部件的解析结果（alpha/step/writer 来自既有单点）。</param>
/// <param name="Aspects">六维归属（Face 与五个 chrome 维度）。</param>
/// <param name="Reasons">原因码（空 = 无降级/无附加说明）。</param>
/// <param name="SatisfiesRealBackdrop">该路径能否兑现实时背板。</param>
/// <param name="NeedsRegressionBudget">是否需要 IME/无障碍/滚动等回归预算。</param>
/// <param name="Variant">该路径生效的载体/face 变体（执行端唯一输入）。</param>
public sealed record TextInputPathDecision(
    TextInputPath Path,
    TextInputPathCost Cost,
    InputSurfacePartResolution Face,
    IReadOnlyList<TextInputAspectOwnership> Aspects,
    IReadOnlyList<string> Reasons,
    bool SatisfiesRealBackdrop,
    bool NeedsRegressionBudget,
    TextInputPathVariant Variant)
{
    /// <summary>某维度的归属（维度必在六项内；缺失返回 Unsupported，不静默）。</summary>
    /// <param name="aspect">维度。</param>
    public TextInputAspectOwner OwnerOf(TextInputAspect aspect)
    {
        foreach (var ownership in Aspects)
        {
            if (ownership.Aspect == aspect) return ownership.Owner;
        }

        return TextInputAspectOwner.Unsupported;
    }
}

/// <summary>路径级原因码（与 <see cref="InputSurfaceReasons"/> 共用词表，不重复定义面级原因）。</summary>
public static class TextInputPathReasons
{
    /// <summary>实时背板可用。</summary>
    public const string RealtimeBackdrop = "realtime-backdrop";

    /// <summary>要求实时背板但当前路径不可兑现。</summary>
    public const string RealBackdropUnreachable = "real-backdrop-unreachable";

    /// <summary>宿主面首帧尚不可用；执行端先回退原生擦除，捕获成功后接管。</summary>
    public const string HostFacePending = "host-face-pending";

    /// <summary>自绘编辑器拥有 face。</summary>
    public const string OwnedFace = "owned-face";
}

/// <summary>
/// 文本输入面路径裁决（**唯一入口**）：能力位 × 宿主面 × opt-in ⇒ 路径 + 六维归属。
/// <para>本类只做两件事：选择载体变体（P2b 置 <c>CanSkipErase</c>、P3 置 <c>FaceContentCoupled=false</c>）
/// 与输出维度归属。face 的 alpha/step/writer 仍由 <see cref="InputSurfacePolicy"/> 与既有裁决点给出，
/// 本类不复制任何阈值或算术。</para>
/// <para>禁止在本类读控件实例、控件类型或场景名；高风险路径未经 opt-in 不得被选中。</para>
/// </summary>
public static class TextInputPathPolicy
{
    private static readonly TextInputAspectOwnership[] PrecompositeAspects =
    {
        new(TextInputAspect.Face, TextInputAspectOwner.PropertyFace),
        new(TextInputAspect.Caret, TextInputAspectOwner.Platform),
        new(TextInputAspect.Selection, TextInputAspectOwner.Platform),
        new(TextInputAspect.ImeComposition, TextInputAspectOwner.Platform),
        new(TextInputAspect.Scroll, TextInputAspectOwner.Platform),
        new(TextInputAspect.Dpi, TextInputAspectOwner.Platform),
    };

    private static readonly TextInputAspectOwnership[] HostUnderlayAspects =
    {
        new(TextInputAspect.Face, TextInputAspectOwner.HostFace),
        new(TextInputAspect.Caret, TextInputAspectOwner.Adapter),
        new(TextInputAspect.Selection, TextInputAspectOwner.Adapter),
        new(TextInputAspect.ImeComposition, TextInputAspectOwner.Adapter),
        new(TextInputAspect.Scroll, TextInputAspectOwner.Adapter),
        new(TextInputAspect.Dpi, TextInputAspectOwner.Adapter),
    };

    private static readonly TextInputAspectOwnership[] SubclassHostAspects =
    {
        new(TextInputAspect.Face, TextInputAspectOwner.HostFace),
        new(TextInputAspect.Caret, TextInputAspectOwner.Platform),
        new(TextInputAspect.Selection, TextInputAspectOwner.Platform),
        new(TextInputAspect.ImeComposition, TextInputAspectOwner.Platform),
        new(TextInputAspect.Scroll, TextInputAspectOwner.Platform),
        new(TextInputAspect.Dpi, TextInputAspectOwner.Platform),
    };

    private static readonly TextInputAspectOwnership[] CustomEditorAspects =
    {
        new(TextInputAspect.Face, TextInputAspectOwner.Adapter),
        new(TextInputAspect.Caret, TextInputAspectOwner.Adapter),
        new(TextInputAspect.Selection, TextInputAspectOwner.Adapter),
        new(TextInputAspect.ImeComposition, TextInputAspectOwner.Adapter),
        new(TextInputAspect.Scroll, TextInputAspectOwner.Adapter),
        new(TextInputAspect.Dpi, TextInputAspectOwner.Adapter),
    };

    /// <summary>按能力与 opt-in 裁决路径；默认（无 opt-in）恒为 P1/P2a。</summary>
    /// <param name="request">路径裁决输入。</param>
    public static TextInputPathDecision Decide(TextInputPathRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Profile);
        ArgumentNullException.ThrowIfNull(request.Carrier);
        ArgumentNullException.ThrowIfNull(request.HostFace);

        var native = request.Carrier.Native;

        // 1) 内容可独立成层：宿主面可直接承接（HTML 等替换元素）。
        if (!native.FaceContentCoupled)
        {
            if (native.CanSkipErase && request.HostFace.Available)
            {
                var hostFace = request.Carrier.Native.SupportsRealtimeBackdrop
                    ? request.HostFace
                    : Snapshot(request.HostFace);
                return Build(
                    request,
                    TextInputPath.HostUnderlay,
                    TextInputPathCost.Low,
                    ResolveFace(request, request.Carrier, hostFace),
                    extraReasons: null,
                    satisfiesRealBackdrop: !hostFace.IsSnapshot,
                    needsRegressionBudget: false,
                    aspects: HostUnderlayAspects);
            }

            return Build(
                request,
                TextInputPath.PrecompositeFace,
                TextInputPathCost.Low,
                ResolveFace(request, request.Carrier, InputHostFace.None),
                extraReasons: null,
                satisfiesRealBackdrop: false,
                needsRegressionBudget: false,
                aspects: PrecompositeAspects);
        }

        // 2) face 与内容同 DC：真背板只能由 P3 提供，P2b 上限是静态快照。
        if (request.RealBackdropRequired)
        {
            if (request.CustomEditorOptIn && request.HostFace.Available && !request.HostFace.IsSnapshot)
            {
                return BuildCustomEditor(
                    request,
                    realtimeBackdrop: true,
                    new[] { TextInputPathReasons.RealtimeBackdrop });
            }

            return Build(
                request,
                TextInputPath.PrecompositeFace,
                TextInputPathCost.Low,
                ResolveFace(request, request.Carrier, InputHostFace.None),
                extraReasons: new[] { TextInputPathReasons.RealBackdropUnreachable },
                satisfiesRealBackdrop: false,
                needsRegressionBudget: false,
                aspects: PrecompositeAspects);
        }

        if (request.SubclassHostOptIn && !request.CustomEditorOptIn && native.SupportsSubclassHost)
        {
            // P2b：子类化把 face 变成可独立绘制的一层（跳过擦除 + 不再与内容同 DC）。
            // 宿主面尚无快照时按「待捕获」处理：执行端先回退原生擦除，捕获成功再接管；
            // 不得因为首帧无快照就把默认路径退回实心面。
            var variant = VariantOf(request, TextInputPath.SubclassHost);
            var pending = !request.HostFace.Available;
            var hostFace = pending
                ? new InputHostFace(true, SurfaceFallbackStep.L2SolidFace, true)
                : Snapshot(request.HostFace);
            return Build(
                request,
                TextInputPath.SubclassHost,
                TextInputPathCost.High,
                ResolveFace(request, variant.Carrier, hostFace, variant.Face),
                extraReasons: pending ? new[] { TextInputPathReasons.HostFacePending } : null,
                satisfiesRealBackdrop: false,
                needsRegressionBudget: true,
                aspects: SubclassHostAspects);
        }

        if (request.CustomEditorOptIn)
        {
            var realtime = request.HostFace.Available && !request.HostFace.IsSnapshot;
            return BuildCustomEditor(
                request,
                realtimeBackdrop: realtime,
                realtime ? new[] { TextInputPathReasons.OwnedFace, TextInputPathReasons.RealtimeBackdrop } : new[] { TextInputPathReasons.OwnedFace });
        }

        return Build(
            request,
            TextInputPath.PrecompositeFace,
            TextInputPathCost.Low,
            ResolveFace(request, request.Carrier, InputHostFace.None),
            extraReasons: null,
            satisfiesRealBackdrop: false,
            needsRegressionBudget: false,
            aspects: PrecompositeAspects);
    }

    /// <summary>
    /// 路径生效的载体/face 变体（**唯一规范化点**）：P2b 把 face 变成宿主面、P3 变成自绘面；
    /// P1/P2a 原样返回。
    /// </summary>
    /// <param name="request">路径裁决输入。</param>
    /// <param name="path">已选中的路径。</param>
    public static TextInputPathVariant VariantOf(TextInputPathRequest request, TextInputPath path)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Profile);
        ArgumentNullException.ThrowIfNull(request.Carrier);

        var native = request.Carrier.Native;
        return path switch
        {
            // P2b：跳过擦除 + face 不再与内容同 DC ⇒ 宿主面语义。
            TextInputPath.SubclassHost => new(
                request.Carrier with { Native = native with { FaceContentCoupled = false, CanSkipErase = true } },
                request.Profile.Face with
                {
                    Participation = SurfaceParticipation.Borrowed,
                    Outlet = SurfaceOutletClass.HostUnderlay,
                }),

            // P3：face 由适配器拥有。
            TextInputPath.CustomEditor => new(
                request.Carrier with { Native = native with { FaceContentCoupled = false } },
                request.Profile.Face with
                {
                    Participation = SurfaceParticipation.Owned,
                    Outlet = SurfaceOutletClass.Face,
                }),

            _ => new(request.Carrier, request.Profile.Face),
        };
    }

    /// <summary>P1/P2a/P2b 的 face 解析：委托既有输入面解析器，不重算 alpha/step。</summary>
    private static InputSurfacePartResolution ResolveFace(
        TextInputPathRequest request,
        InputSurfaceCarrierContext carrier,
        InputHostFace hostFace,
        InputSurfacePartBinding? face = null)
        => InputSurfacePolicy.Decide(
            request.Profile,
            face ?? request.Profile.Face,
            carrier,
            hostFace,
            request.ControlEditable);

    /// <summary>
    /// P3 的 face 解析：自绘编辑器拥有 face（Owned+Face），内容由适配器承接。
    /// <para>alpha/step 仍走 <see cref="UiSurfacePolicy"/> 的值域与 <see cref="SurfaceFaceFallbackPolicy"/> 的档位裁决；
    /// 无实时背板时显式预合成（L2），不把自绘面宣传成 L0。</para>
    /// </summary>
    private static TextInputPathDecision BuildCustomEditor(
        TextInputPathRequest request,
        bool realtimeBackdrop,
        IReadOnlyList<string> pathReasons)
    {
        var alpha = realtimeBackdrop
            ? UiAlphaHandling.Preserve
            : UiAlphaHandling.PrecompositeOpaque;
        var plan = SurfaceFaceFallbackPolicy.Negotiate(
            alpha,
            InputSurfaceReasons.PrecompositeOpaque,
            carrierCanBackdrop: realtimeBackdrop,
            declaresBackdrop: true);
        var step = SurfaceFaceFallbackPolicy.Decide(
            new SurfaceFaceFacts(plan, HasSolidFace: true, Degraded: !realtimeBackdrop, FallbackUsed: null)).Step;

        var writer = SurfacePixelPlanRules.WriterOf(
            SurfaceRenderOwner.Composer, SurfaceForms.Slice, composed: false).Writer;
        var reasons = new List<string>(pathReasons);
        var face = new InputSurfacePartResolution(
            request.Profile.ComponentId,
            request.Profile.Face.Part,
            InputPartKind.Face,
            SurfaceParticipation.Owned,
            SurfaceOutletClass.Face,
            UiWriteOutlet.CompositeSlice,
            writer,
            alpha,
            step,
            SurfaceContentOwner.None,
            false,
            true,
            reasons);

        return Build(
            request,
            TextInputPath.CustomEditor,
            TextInputPathCost.VeryHigh,
            face,
            extraReasons: null,
            satisfiesRealBackdrop: realtimeBackdrop,
            needsRegressionBudget: true,
            aspects: CustomEditorAspects);
    }

    private static TextInputPathDecision Build(
        TextInputPathRequest request,
        TextInputPath path,
        TextInputPathCost cost,
        InputSurfacePartResolution face,
        IReadOnlyList<string>? extraReasons,
        bool satisfiesRealBackdrop,
        bool needsRegressionBudget,
        IReadOnlyList<TextInputAspectOwnership> aspects)
    {
        var reasons = new List<string>();
        foreach (var reason in face.Reasons)
        {
            if (!reasons.Contains(reason)) reasons.Add(reason);
        }

        if (extraReasons is not null)
        {
            foreach (var reason in extraReasons)
            {
                if (!reasons.Contains(reason)) reasons.Add(reason);
            }
        }

        if (request.RealBackdropRequired
            && !satisfiesRealBackdrop
            && !reasons.Contains(TextInputPathReasons.RealBackdropUnreachable))
        {
            reasons.Add(TextInputPathReasons.RealBackdropUnreachable);
        }

        return new TextInputPathDecision(
            path,
            cost,
            face,
            aspects,
            reasons,
            satisfiesRealBackdrop,
            needsRegressionBudget,
            VariantOf(request, path));
    }

    /// <summary>宿主面按快照处理，且档位不优于 L1（P2b 的上限；更差的宿主档原样保留）。</summary>
    private static InputHostFace Snapshot(InputHostFace hostFace)
        => hostFace with
        {
            Step = hostFace.Step < SurfaceFallbackStep.L1Emulated
                ? SurfaceFallbackStep.L1Emulated
                : hostFace.Step,
            IsSnapshot = true,
        };
}
