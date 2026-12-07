#nullable enable

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using Card.Contract.Plan;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.WinForms.Paint.Carrier.Skin;
using Modules.CapabilityResolution;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Carrier;
using SurfaceMaterial.Framework;

namespace FrontEndDriven.InputSurface;

/// <summary>输入面载体类别（只用于写出口选择，不进入 profile 声明）。</summary>
public enum InputSurfaceCarrierKind
{
    WinForms = 0,
    Html = 1,
}

/// <summary>原生输入能力（由载体能力提供者声明；解析器不按控件类型判断）。</summary>
/// <param name="FaceContentCoupled">face 与内容同 DC 绘制，face 不能独立合成。</param>
/// <param name="CanSkipErase">能跳过不透明擦除并让宿主 face 透出。</param>
/// <param name="SupportsTransparentBackColor">允许写 A&lt;255 的 BackColor（仍是父级快照）。</param>
/// <param name="SupportsHostFace">宿主/页面可提供 face 采样。</param>
public sealed record InputSurfaceNativeCapability(
    bool FaceContentCoupled,
    bool CanSkipErase,
    bool SupportsTransparentBackColor,
    bool SupportsHostFace)
{
    /// <summary>
    /// 能否取得**实时**背板像素（而非父级快照/静态位图）。
    /// <para>决定层栈是否允许完整档：false ⇒ 只能预合成或快照封顶；禁止再用载体类别推断。</para>
    /// </summary>
    public bool SupportsRealtimeBackdrop { get; init; }

    /// <summary>
    /// 原生控件能否让出客户区背景（P2b 子类化前提）。
    /// <para>EDIT 可（父级 WM_CTLCOLOREDIT + 跳过擦除）；RichEdit/ComboBox 面暂不可，按能力位落 P1。</para>
    /// </summary>
    public bool SupportsSubclassHost { get; init; }
}

/// <summary>载体能力 + 原生输入能力（结构事实，不含控件类型分支）。</summary>
/// <param name="Kind">载体类别（仅数据行选择与诊断，不参与逐部件裁决）。</param>
/// <param name="Composition">合成通道。</param>
/// <param name="Native">原生输入能力。</param>
/// <param name="SupportsNativeContent">载体支持原生内容。</param>
/// <param name="SupportsAdapterContent">载体支持适配器内容。</param>
/// <param name="OwnedFaceOutlet">Owned 面的写出口（数据行）。</param>
/// <param name="BorrowedFaceOutlet">Borrowed 面的写出口（数据行）。</param>
/// <param name="HostUnderlayOutlet">宿主面缺失时的降级出口（数据行）。</param>
public sealed record InputSurfaceCarrierContext(
    InputSurfaceCarrierKind Kind,
    UiCarrierComposition Composition,
    InputSurfaceNativeCapability Native,
    bool SupportsNativeContent,
    bool SupportsAdapterContent,
    UiWriteOutlet OwnedFaceOutlet,
    UiWriteOutlet BorrowedFaceOutlet,
    UiWriteOutlet HostUnderlayOutlet)
{
    /// <summary>WinForms 文本输入：原生 EDIT，face/content 同 DC；可子类化让出客户区背景。</summary>
    public static readonly InputSurfaceCarrierContext WinFormsText = new(
        InputSurfaceCarrierKind.WinForms, UiCarrierComposition.None,
        new InputSurfaceNativeCapability(true, false, false, true) { SupportsSubclassHost = true }, true, false,
        UiWriteOutlet.CompositeSlice, UiWriteOutlet.ControlBackColor, UiWriteOutlet.ControlBackColor);

    /// <summary>
    /// WinForms 富文本：RichEdit 自带不透明背景模型。
    /// <para>实测（C3 probe）：即使安装子类化，客户区 0% 背板像素、96.7% 仍为自身背景 ⇒ 能力位必须为 false。</para>
    /// </summary>
    public static readonly InputSurfaceCarrierContext WinFormsRichText = new(
        InputSurfaceCarrierKind.WinForms, UiCarrierComposition.None,
        new InputSurfaceNativeCapability(true, false, false, true), true, false,
        UiWriteOutlet.CompositeSlice, UiWriteOutlet.ControlBackColor, UiWriteOutlet.ControlBackColor);

    /// <summary>WinForms 选择框：客户区含按钮/弹出面，暂不支持子类化宿主面。</summary>
    public static readonly InputSurfaceCarrierContext WinFormsChoice = new(
        InputSurfaceCarrierKind.WinForms, UiCarrierComposition.None,
        new InputSurfaceNativeCapability(true, false, false, true), true, false,
        UiWriteOutlet.CompositeSlice, UiWriteOutlet.ControlBackColor, UiWriteOutlet.ControlBackColor);

    /// <summary>WinForms 按钮/复选：face 可由合成器切片，内容仍由原生控件绘制。</summary>
    public static readonly InputSurfaceCarrierContext WinFormsButton = new(
        InputSurfaceCarrierKind.WinForms, UiCarrierComposition.None,
        new InputSurfaceNativeCapability(false, false, false, true), true, false,
        UiWriteOutlet.CompositeSlice, UiWriteOutlet.ControlBackColor, UiWriteOutlet.ControlBackColor);

    /// <summary>HTML 输入：替换元素，CSS 面与 DOM 内容可分层。</summary>
    public static readonly InputSurfaceCarrierContext HtmlInput = new(
        InputSurfaceCarrierKind.Html, UiCarrierComposition.Dwm,
        new InputSurfaceNativeCapability(false, true, true, true) { SupportsRealtimeBackdrop = true }, false, true,
        UiWriteOutlet.CssBackground, UiWriteOutlet.CssBackground, UiWriteOutlet.CssBackground);

    /// <summary>HTML 按钮：CSS 面与 DOM 内容可分层。</summary>
    public static readonly InputSurfaceCarrierContext HtmlButton = new(
        InputSurfaceCarrierKind.Html, UiCarrierComposition.Dwm,
        new InputSurfaceNativeCapability(false, false, true, true) { SupportsRealtimeBackdrop = true }, false, true,
        UiWriteOutlet.CssBackground, UiWriteOutlet.CssBackground, UiWriteOutlet.CssBackground);

    /// <summary>按参与方式取有效 face 出口（数据行，不得在此写载体分支）。</summary>
    /// <param name="participation">参与方式。</param>
    public UiWriteOutlet FaceOutlet(SurfaceParticipation participation) => participation switch
    {
        SurfaceParticipation.Owned => OwnedFaceOutlet,
        SurfaceParticipation.Borrowed => BorrowedFaceOutlet,
        _ => UiWriteOutlet.Platform,
    };
}

/// <summary>宿主/页面是否已有可用 face，以及它的回落档。</summary>
/// <param name="Available">宿主/页面 face 可用。</param>
/// <param name="Step">宿主 face 的回落档。</param>
/// <param name="IsSnapshot">宿主 face 是快照（P2），不是实时背板。</param>
public sealed record InputHostFace(
    bool Available,
    SurfaceFallbackStep Step,
    bool IsSnapshot)
{
    /// <summary>无宿主 face（显式缺值，不伪造）。</summary>
    public static readonly InputHostFace None = new(false, SurfaceFallbackStep.L5Unsupported, false);
}

/// <summary>单个部件的解析产物；face 之外 Step 为 null（⊥，不参与玻璃放行）。</summary>
public sealed record InputSurfacePartResolution(
    string ComponentId,
    string Part,
    InputPartKind Kind,
    SurfaceParticipation Participation,
    SurfaceOutletClass Outlet,
    UiWriteOutlet? ConcreteOutlet,
    SurfaceWriterKind Writer,
    UiAlphaHandling Alpha,
    SurfaceFallbackStep? Step,
    SurfaceContentOwner ContentOwner,
    bool Editable,
    bool Applicable,
    IReadOnlyList<string> Reasons)
{
    /// <summary>是否 face 部件。</summary>
    public bool IsFace => Kind == InputPartKind.Face;
}

/// <summary>
/// 输入面兑现计划（**声明 → 有效出口**的唯一产物）：同一份 profile 在载体上解析出的逐部件出口，
/// 差异只体现在 <c>ConcreteOutlet/Alpha/Step/ContentOwner/Reasons</c>。
/// <para>本类型不读控件实例；<see cref="ControlType"/> 仅作诊断标签，来源于元素构造/运行时类型识别的入参。</para>
/// </summary>
public sealed record InputSurfacePlan(
    string ControlType,
    string ProfileId,
    InputSurfaceCarrierKind Carrier,
    bool IsSupported,
    bool Editable,
    InputSurfacePartResolution? Face,
    IReadOnlyList<InputSurfacePartResolution> Parts,
    IReadOnlyList<string> Reasons);

/// <summary>输入面原因码（封闭枚举；禁止只写日志字符串）。</summary>
public static class InputSurfaceReasons
{
    public const string FaceContentCoupled = "face-content-coupled";
    public const string EditCannotSkipErase = "edit-cannot-skip-erase";
    public const string HostFace = "host-face";
    public const string HostFaceSnapshot = "host-face-snapshot";
    public const string HostFaceMissing = "host-face-missing";
    public const string BorrowedSnapshot = "borrowed-snapshot";
    public const string PrecompositeOpaque = "precomposite-opaque";
    public const string ContentNative = "content-native";
    public const string ContentAdapter = "content-adapter";
    public const string ContentPlatform = "content-platform";
    public const string ContentUnsupported = "content-unsupported";
    public const string PlatformChrome = "platform-chrome";
    public const string NotEditable = "not-editable";
    public const string UnsupportedPart = "unsupported-part";
    public const string UnsupportedProfile = "unsupported-profile";

    /// <summary>调用方未提供载体能力；当前 carrier 仅为 profile 级兼容默认，不能视为运行时能力事实。</summary>
    public const string CarrierCapabilityDefault = "carrier-capability-default";
}

/// <summary>
/// 输入面解析器（**只编排**）：按 profile 的部件三元组选择有效出口，
/// alpha 委托 <see cref="UiSurfacePolicy.AlphaOf"/>，step 委托 <see cref="SurfaceFaceFallbackPolicy"/>，
/// writer 委托 <see cref="SurfacePixelPlanRules.WriterOf"/>。
/// <para>本类不读控件实例、不按控件类型分支；控件类型只经 <see cref="InputSurfaceControlMap"/> 映射到 profile。</para>
/// </summary>
public static class InputSurfacePolicy
{
    /// <summary>解析一个部件。</summary>
    public static InputSurfacePartResolution Decide(
        InputSurfaceProfile profile,
        InputSurfacePartBinding part,
        InputSurfaceCarrierContext carrier,
        InputHostFace hostFace,
        bool controlEditable)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(carrier);
        ArgumentNullException.ThrowIfNull(hostFace);

        var editable = part.Editable switch
        {
            ContentEditMode.Always => true,
            ContentEditMode.Declared => controlEditable,
            _ => false,
        };

        if (part.Kind != InputPartKind.Face)
            return ResolveContentOrChrome(profile, part, carrier, editable);

        return ResolveFace(profile, part, carrier, hostFace);
    }

    /// <summary>
    /// 按语义 id + 部件名解析（唯一公开入口）：未知 profile/part 走显式 Unsupported，不默认成任一控件行为。
    /// </summary>
    /// <param name="profileId">语义 profile id（如 <c>field.text.single</c>）。</param>
    /// <param name="partName">部件名（如 <c>face</c> / <c>value</c>）。</param>
    /// <param name="carrier">载体能力事实。</param>
    /// <param name="hostFace">宿主/页面 face 事实。</param>
    /// <param name="controlEditable">控制绑定声明的可编辑性（仅 <see cref="ContentEditMode.Declared"/> 消费）。</param>
    public static InputSurfacePartResolution Decide(
        string? profileId,
        string? partName,
        InputSurfaceCarrierContext carrier,
        InputHostFace hostFace,
        bool controlEditable)
    {
        ArgumentNullException.ThrowIfNull(carrier);
        ArgumentNullException.ThrowIfNull(hostFace);

        var profile = InputSurfaceProfiles.Profile(profileId);
        if (profile is null) return InputSurfaceUnresolved.Profile(profileId);

        var part = profile.Part(partName);
        return part is null
            ? InputSurfaceUnresolved.Part(profile.ComponentId, partName)
            : Decide(profile, part, carrier, hostFace, controlEditable);
    }

    /// <summary>解析一个 profile 的全部部件（用于 shadow 对比/契约测试）。</summary>
    public static IReadOnlyList<InputSurfacePartResolution> ResolveProfile(
        InputSurfaceProfile profile,
        InputSurfaceCarrierContext carrier,
        InputHostFace hostFace,
        bool controlEditable)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return profile.Parts
            .Select(part => Decide(profile, part, carrier, hostFace, controlEditable))
            .ToArray();
    }

    /// <summary>
    /// 控件类型 → profile → 逐部件有效出口（**两载体共用入口**）。
    /// <para>控件类型只在这里经 <see cref="InputSurfaceControlMap"/> 映射一次；后续裁决不再读控件类型。</para>
    /// </summary>
    /// <param name="controlType">控件类型键（元素构造/运行时类型识别的输出）。</param>
    /// <param name="multiline">是否多行（仅 textbox 有意义）。</param>
    /// <param name="editable">控件声明的可编辑性（null ⇒ 取数据映射的缺省）。</param>
    /// <param name="carrierKind">载体类别（只用于未提供 <paramref name="carrier"/> 时的兼容默认选择）。</param>
    /// <param name="hostFace">宿主/页面 face 事实。</param>
    /// <param name="carrier">
    /// 可选的载体能力事实。生产入口必须由控件/元素识别边界传入（如 RichTextBox、ComboBox）；
    /// 为 null 时仅保留旧签名的兼容默认，不能代表具体控件的原生能力。
    /// </param>
    public static InputSurfacePlan PlanForControl(
        string? controlType,
        bool multiline,
        bool? editable,
        InputSurfaceCarrierKind carrierKind,
        InputHostFace hostFace,
        InputSurfaceCarrierContext? carrier = null)
    {
        ArgumentNullException.ThrowIfNull(hostFace);

        var binding = InputSurfaceControlMap.Resolve(controlType, multiline, editable);
        if (!binding.IsSupported)
        {
            return new InputSurfacePlan(
                binding.ControlType, binding.ProfileId, carrierKind, false, binding.Editable,
                null, Array.Empty<InputSurfacePartResolution>(), new[] { binding.Reason });
        }

        var profile = InputSurfaceProfiles.Profile(binding.ProfileId);
        if (profile is null)
        {
            return new InputSurfacePlan(
                binding.ControlType, binding.ProfileId, carrierKind, false, binding.Editable,
                null, Array.Empty<InputSurfacePartResolution>(),
                new[] { InputSurfaceReasons.UnsupportedProfile });
        }

        // 兼容重载没有能力事实：不能从 controlType 猜 RichText/Choice，也不能把非按钮都当普通 EDIT。
        // 只在首次走到该默认路径时留一条可见诊断；返回值仍是明确的“兼容默认”，而非生产能力声明。
        var usedCompatibilityDefault = carrier is null;
        if (usedCompatibilityDefault)
        {
            WarnLegacyCarrierDefault(binding);
            carrier = CarrierContextFor(profile, carrierKind);
        }

        return PlanForProfile(
            profile, carrier, hostFace, binding.Editable, binding.ControlType,
            usedCompatibilityDefault);
    }

    /// <summary>
    /// 旧签名兼容入口（测试/调用方尚未提供载体能力时使用）。
    /// <para>新代码应调用带 <see cref="InputSurfaceCarrierContext"/> 的重载；本入口不会按控件类型补猜能力。</para>
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static InputSurfacePlan PlanForControl(
        string? controlType,
        bool multiline,
        bool? editable,
        InputSurfaceCarrierKind carrierKind,
        InputHostFace hostFace)
        => PlanForControl(controlType, multiline, editable, carrierKind, hostFace, carrier: null);

    private static int _legacyCarrierDefaultWarned;

    private static void WarnLegacyCarrierDefault(InputSurfaceControlBinding binding)
    {
        if (Interlocked.Exchange(ref _legacyCarrierDefaultWarned, 1) != 0) return;
        FrontEndDrivenLog.Log("InputSurfacePlan_legacy_carrier_default", new
        {
            controlType = binding.ControlType,
            profileId = binding.ProfileId,
            reason = "carrier-capability-omitted; using compatibility default; production callers must pass carrier",
        });
    }

    /// <summary>
    /// 按语义 profile 解析逐部件有效出口（**兑现路径入口**：载体只提供能力事实，不提供控件类型）。
    /// </summary>
    /// <param name="profileId">语义 profile id。</param>
    /// <param name="carrierKind">载体类别。</param>
    /// <param name="hostFace">宿主/页面 face 事实。</param>
    /// <param name="controlEditable">控制绑定声明的可编辑性。</param>
    /// <param name="controlType">诊断标签（不参与裁决）。</param>
    public static InputSurfacePlan PlanForProfile(
        string? profileId,
        InputSurfaceCarrierKind carrierKind,
        InputHostFace hostFace,
        bool controlEditable,
        string controlType = "")
    {
        ArgumentNullException.ThrowIfNull(hostFace);

        var profile = InputSurfaceProfiles.Profile(profileId);
        if (profile is null)
        {
            return new InputSurfacePlan(
                controlType, profileId ?? string.Empty, carrierKind, false, controlEditable,
                null, Array.Empty<InputSurfacePartResolution>(),
                new[] { InputSurfaceReasons.UnsupportedProfile });
        }

        var carrier = CarrierContextFor(profile, carrierKind);
        return PlanForProfile(profile, carrier, hostFace, controlEditable, controlType);
    }

    private static InputSurfacePlan PlanForProfile(
        InputSurfaceProfile profile,
        InputSurfaceCarrierContext carrier,
        InputHostFace hostFace,
        bool controlEditable,
        string controlType,
        bool usedCompatibilityDefault = false)
    {
        var parts = ResolveProfile(profile, carrier, hostFace, controlEditable);
        var reasons = new List<string>();
        if (usedCompatibilityDefault) reasons.Add(InputSurfaceReasons.CarrierCapabilityDefault);
        InputSurfacePartResolution? face = null;
        foreach (var part in parts)
        {
            if (part.IsFace) face = part;
            foreach (var reason in part.Reasons)
            {
                if (!reasons.Contains(reason, StringComparer.Ordinal)) reasons.Add(reason);
            }
        }

        return new InputSurfacePlan(
            controlType, profile.ComponentId, carrier.Kind, true, controlEditable, face, parts, reasons);
    }

    /// <summary>
    /// 未提供能力事实时的 profile 级兼容默认，不是具体控件的能力识别。
    /// 生产 WinForms 必须在识别边界选择 Text/RichText/Choice/Button；HTML 只有 Input/Button 两类已知变体。
    /// </summary>
    private static InputSurfaceCarrierContext CarrierContextFor(
        InputSurfaceProfile profile,
        InputSurfaceCarrierKind kind)
    {
        var action = string.Equals(
            profile.ComponentId, InputSurfaceProfiles.ActionButton, StringComparison.OrdinalIgnoreCase);
        return kind switch
        {
            InputSurfaceCarrierKind.Html => action
                ? InputSurfaceCarrierContext.HtmlButton
                : InputSurfaceCarrierContext.HtmlInput,
            _ => action
                ? InputSurfaceCarrierContext.WinFormsButton
                : InputSurfaceCarrierContext.WinFormsText,
        };
    }

    private static InputSurfacePartResolution ResolveFace(
        InputSurfaceProfile profile,
        InputSurfacePartBinding part,
        InputSurfaceCarrierContext carrier,
        InputHostFace hostFace)
    {
        var reasons = new List<string>();
        UiWriteOutlet? concrete;
        var alpha = UiAlphaHandling.Unavailable;
        var alphaReason = string.Empty;
        var degraded = false;
        SurfaceFallbackStep? step;

        if (part.Outlet == SurfaceOutletClass.Platform)
        {
            concrete = UiWriteOutlet.Platform;
            alpha = UiAlphaHandling.Unavailable;
            alphaReason = "unsupported-outlet";
            reasons.Add(InputSurfaceReasons.PlatformChrome);
        }
        else if (part.Outlet == SurfaceOutletClass.HostUnderlay
                 && carrier.Native.FaceContentCoupled
                 && !carrier.Native.CanSkipErase)
        {
            // 原生 EDIT：无法跳过不透明擦除，宿主方案不可兑现；收束到属性预合成。
            concrete = UiWriteOutlet.ControlBackColor;
            alpha = UiAlphaHandling.PrecompositeOpaque;
            alphaReason = InputSurfaceReasons.EditCannotSkipErase;
            degraded = true;
            reasons.Add(InputSurfaceReasons.EditCannotSkipErase);
        }
        else if (part.Outlet == SurfaceOutletClass.HostUnderlay)
        {
            if (hostFace.Available)
            {
                // 零面部件：部件自身不写 face；step 由宿主 face 的既有回落结果提供。
                concrete = null;
                alpha = UiAlphaHandling.Preserve;
                step = hostFace.Step;
                reasons.Add(hostFace.IsSnapshot ? InputSurfaceReasons.HostFaceSnapshot : InputSurfaceReasons.HostFace);
                return FaceResolution(profile, part, concrete, alpha, step, reasons);
            }

            concrete = carrier.HostUnderlayOutlet;
            // 声明了宿主面但宿主面不可用：没有任何 backdrop 可透，HTML 与 WinForms 一律预合成 L2。
            // HTML 若在此保留 alpha 会得到伪 L1（透明背景透出页色，却被记成玻璃降级）。
            alpha = UiAlphaHandling.PrecompositeOpaque;
            alphaReason = InputSurfaceReasons.HostFaceMissing;
            degraded = true;
            reasons.Add(InputSurfaceReasons.HostFaceMissing);
        }
        else if (part.Outlet == SurfaceOutletClass.Face
                 && carrier.Native.FaceContentCoupled)
        {
            // face 与内容同 DC：任何“独立 face”都不能成立，收束到属性面。
            concrete = UiWriteOutlet.ControlBackColor;
            alpha = UiAlphaHandling.PrecompositeOpaque;
            alphaReason = InputSurfaceReasons.FaceContentCoupled;
            degraded = true;
            reasons.Add(InputSurfaceReasons.FaceContentCoupled);
        }
        else
        {
            concrete = carrier.FaceOutlet(part.Participation);
            var (policyAlpha, policyReason) = UiSurfacePolicy.AlphaOf(concrete.Value, carrier.Composition);
            alpha = policyAlpha;
            alphaReason = policyReason;

            if (concrete == UiWriteOutlet.ControlBackColor
                && (!carrier.Native.SupportsTransparentBackColor || carrier.Native.FaceContentCoupled))
            {
                alpha = UiAlphaHandling.PrecompositeOpaque;
                alphaReason = InputSurfaceReasons.PrecompositeOpaque;
                degraded = true;
                reasons.Add(InputSurfaceReasons.PrecompositeOpaque);
            }
            else if (concrete == UiWriteOutlet.ControlBackColor
                     && carrier.Native.SupportsTransparentBackColor
                     && hostFace.Available)
            {
                // 属性面即使保留 alpha，也只是父级快照，不得标 L0。
                degraded = true;
                reasons.Add(InputSurfaceReasons.BorrowedSnapshot);
            }
            else if (concrete == UiWriteOutlet.ControlBackColor)
            {
                // 支持 A<255 但没有宿主 face：父级快照不可用，回预合成，不伪造 backdrop。
                alpha = UiAlphaHandling.PrecompositeOpaque;
                alphaReason = InputSurfaceReasons.PrecompositeOpaque;
                degraded = true;
                reasons.Add(InputSurfaceReasons.PrecompositeOpaque);
            }
            else if (concrete == UiWriteOutlet.CssBackground && hostFace.Available)
            {
                step = hostFace.Step;
                reasons.Add(hostFace.IsSnapshot ? InputSurfaceReasons.HostFaceSnapshot : InputSurfaceReasons.HostFace);
                return FaceResolution(profile, part, concrete, alpha, step, reasons);
            }
        }

        step = ResolveStep(alpha, alphaReason, carrier, degraded, reasons);
        return FaceResolution(profile, part, concrete, alpha, step, reasons);
    }

    private static InputSurfacePartResolution ResolveContentOrChrome(
        InputSurfaceProfile profile,
        InputSurfacePartBinding part,
        InputSurfaceCarrierContext carrier,
        bool editable)
    {
        var reasons = new List<string>();
        if (part.EditableOnly && !editable)
        {
            reasons.Add(InputSurfaceReasons.NotEditable);
            return new InputSurfacePartResolution(
                profile.ComponentId, part.Part, part.Kind, part.Participation, part.Outlet,
                UiWriteOutlet.Platform, SurfaceWriterKind.Platform,
                UiAlphaHandling.Unavailable, null, SurfaceContentOwner.None, false, false, reasons);
        }

        var owner = ResolveContentOwner(part, carrier);
        reasons.Add(owner switch
        {
            SurfaceContentOwner.Native => InputSurfaceReasons.ContentNative,
            SurfaceContentOwner.Adapter => InputSurfaceReasons.ContentAdapter,
            SurfaceContentOwner.Platform => InputSurfaceReasons.ContentPlatform,
            _ => InputSurfaceReasons.ContentUnsupported,
        });

        var writer = SurfacePixelPlanRules.WriterOf(
            SurfaceRenderOwner.Platform, SurfaceForms.None, composed: false).Writer;

        return new InputSurfacePartResolution(
            profile.ComponentId, part.Part, part.Kind, part.Participation, part.Outlet,
            UiWriteOutlet.Platform, writer, UiAlphaHandling.Unavailable,
            null, owner, editable, true, reasons);
    }

    private static InputSurfacePartResolution FaceResolution(
        InputSurfaceProfile profile,
        InputSurfacePartBinding part,
        UiWriteOutlet? concrete,
        UiAlphaHandling alpha,
        SurfaceFallbackStep? step,
        IReadOnlyList<string> reasons)
    {
        var writer = WriterOf(concrete);
        return new InputSurfacePartResolution(
            profile.ComponentId, part.Part, part.Kind, part.Participation, part.Outlet,
            concrete, writer, alpha, step, SurfaceContentOwner.None, false, true, reasons);
    }

    private static SurfaceFallbackStep ResolveStep(
        UiAlphaHandling alpha,
        string alphaReason,
        InputSurfaceCarrierContext carrier,
        bool degraded,
        ICollection<string> reasons)
    {
        var plan = SurfaceFaceFallbackPolicy.Negotiate(
            alpha,
            alphaReason,
            carrierCanBackdrop: carrier.Native.SupportsRealtimeBackdrop,
            declaresBackdrop: true);
        var decision = SurfaceFaceFallbackPolicy.Decide(
            new SurfaceFaceFacts(plan, HasSolidFace: true, Degraded: degraded, FallbackUsed: null));
        if (!string.IsNullOrEmpty(decision.Reason)) reasons.Add(decision.Reason);
        return decision.Step;
    }

    private static SurfaceContentOwner ResolveContentOwner(
        InputSurfacePartBinding part,
        InputSurfaceCarrierContext carrier)
        => SurfaceContentOwnership.Decide(
            part.Content,
            part.Participation,
            carrier.SupportsNativeContent,
            carrier.SupportsAdapterContent);

    private static SurfaceWriterKind WriterOf(UiWriteOutlet? concrete)
        => concrete switch
        {
            null => SurfacePixelPlanRules.WriterOf(
                SurfaceRenderOwner.Platform, SurfaceForms.None, composed: false).Writer,
            UiWriteOutlet.CompositeSlice => SurfacePixelPlanRules.WriterOf(
                SurfaceRenderOwner.Composer, SurfaceForms.Slice, composed: false).Writer,
            UiWriteOutlet.BitmapFace => SurfacePixelPlanRules.WriterOf(
                SurfaceRenderOwner.Composer, SurfaceForms.Image, composed: false).Writer,
            UiWriteOutlet.ControlBackColor => SurfacePixelPlanRules.WriterOf(
                SurfaceRenderOwner.Property, SurfaceForms.Property, composed: false).Writer,
            UiWriteOutlet.CssBackground => SurfacePixelPlanRules.WriterOf(
                SurfaceRenderOwner.Platform, SurfaceForms.None, composed: false).Writer,
            _ => SurfacePixelPlanRules.WriterOf(
                SurfaceRenderOwner.Platform, SurfaceForms.None, composed: false).Writer,
        };
}

/// <summary>
/// 输入面兑现开关（M2-b/M3-a 的可回滚入口）：默认全部开启。
/// <para>环境变量 <c>TRAE_INPUT_MARKUP_LEGACY=1</c> 关闭 HTML 标记层；
/// <c>TRAE_INPUT_WINFORMS_LEGACY=1</c> 关闭 WinForms 属性面的计划接线。只认 1/true。</para>
/// </summary>
internal static class InputSurfaceSwitches
{
    static InputSurfaceSwitches()
    {
        PartMarkupEnabled = !ReadFlag("TRAE_INPUT_MARKUP_LEGACY");
        WinFormsPlanEnabled = !ReadFlag("TRAE_INPUT_WINFORMS_LEGACY");
    }

    /// <summary>HTML 元素是否输出 <c>data-part</c> 并启用 RichTextBox 可编辑映射（关闭 ⇒ 逐字回到旧标记）。</summary>
    public static bool PartMarkupEnabled { get; set; }

    /// <summary>WinForms 属性面 alpha 是否以输入面计划为唯一来源（关闭 ⇒ 回到 Card 决策旧路径）。</summary>
    public static bool WinFormsPlanEnabled { get; set; }

    /// <summary>恢复默认（测试/回滚用）。</summary>
    public static void Reset()
    {
        PartMarkupEnabled = true;
        WinFormsPlanEnabled = true;
    }

    private static bool ReadFlag(string name)
        => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
           && (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase));
}

/// <summary>显式未命中（未知 profile/part）的解析出口，避免静默默认成某个控件行为。</summary>
public static class InputSurfaceUnresolved
{
    /// <summary>未知 profile。</summary>
    public static InputSurfacePartResolution Profile(string? componentId)
        => new(
            componentId ?? string.Empty, string.Empty, InputPartKind.Chrome,
            SurfaceParticipation.Platform, SurfaceOutletClass.Platform,
            UiWriteOutlet.Platform, SurfaceWriterKind.Platform,
            UiAlphaHandling.Unavailable, null, SurfaceContentOwner.Unsupported,
            false, false, new[] { InputSurfaceReasons.UnsupportedProfile });

    /// <summary>未知部件。</summary>
    public static InputSurfacePartResolution Part(string componentId, string? part)
        => new(
            componentId, part ?? string.Empty, InputPartKind.Chrome,
            SurfaceParticipation.Platform, SurfaceOutletClass.Platform,
            UiWriteOutlet.Platform, SurfaceWriterKind.Platform,
            UiAlphaHandling.Unavailable, null, SurfaceContentOwner.Unsupported,
            false, false, new[] { InputSurfaceReasons.UnsupportedPart });
}
