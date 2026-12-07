#nullable enable

using System;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using Card.Contract.Plan;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.InputSurface;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using FrontEndDriven.WinForms.Paint.Carrier.Adapter;
using MathematicalAlgorithms.Surface;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint;
using Share.SurfacePaint.Carrier;
using Share.SurfacePaint.Compat;
using Share.SurfacePaint.Hosting.Composition;
using Share.SurfaceVolume;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Carrier.Skin;

/// <summary>
/// 属性通道投影器（**唯一 Control.BackColor 写点**）：把已解析材质投到控件属性面。
/// <para>可承载透明背景的控件（Label / GroupBox 等）直写带 alpha 的 <c>BackColor</c>，由控件绘制父面时叠色；
/// 其余控件（<c>Control.BackColor</c> 对 A&lt;255 抛异常或忽略 alpha）回退为叠到父级不透明底，
/// 复用 <see cref="SurfaceColorDomain"/> / <see cref="SurfaceColorComposition"/> 单点实现。</para>
/// <para>描边色取材质自身的 <c>stroke</c> 层（声明唯一来源）；无声明才保留旧派生色（零回归）。</para>
/// </summary>
public static class WinFormsPropertyProjector
{
    /// <summary>通道 id（与声明面 caps 键前缀一致）。</summary>
    public const string ChannelId = "property";

    /// <summary>把材质底色投到控件属性面（不抛；不可投影 ⇒ false + 原因）。</summary>
    /// <param name="control">目标控件。</param>
    /// <param name="material">已解析材质。</param>
    /// <param name="reason">不可投影原因（可空）。</param>
    public static bool TryApply(Control? control, ResolvedMaterial? material, out string? reason)
        => TryApply(control, material, tintArgb: null, out reason);

    /// <summary>把材质底色投到控件属性面（可选旧样式 accent tint；不抛）。</summary>
    /// <param name="control">目标控件。</param>
    /// <param name="material">已解析材质。</param>
    /// <param name="tintArgb">C 类 accent 色（null = 无色）。</param>
    /// <param name="reason">不可投影原因（可空）。</param>
    public static bool TryApply(Control? control, ResolvedMaterial? material, int? tintArgb, out string? reason)
        => TryApplyCore(control, material, tintArgb, allowForeignOwner: false, out reason);

    /// <summary>
    /// 执行计划已裁决的最终 ARGB 纯色出口（不再解析材质/取色）；仍走统一适配器与槽位契约。
    /// </summary>
    internal static bool TryApplyPlannedColor(Control control, int argb, out string reason)
    {
        if (control is null || control.IsDisposed)
        {
            reason = SurfaceCarrierReasons.TargetDisposed;
            return false;
        }

        var alpha = (argb >> 24) & 0xFF;
        if (alpha == 255)
        {
            return WinFormsSurfaceCarrierAdapter.Instance.TryApplyBackColor(
                control, argb, BackColorContract(control), out reason);
        }

        if (!CanCarryTransparentBackColor(control))
        {
            // 与材质投影同一收束：不能承载 alpha 时预合成到真实父底，禁止直写拒绝 alpha 的控件。
            var composite = SurfaceColorComposition.Over(
                Color.FromArgb(argb), SurfaceHostCompositor.OpaqueBehind(control));
            return WinFormsSurfaceCarrierAdapter.Instance.TryApplyBackColor(
                control, composite.ToArgb(), BackColorContract(control), out reason);
        }

        try
        {
            control.BackColor = Color.FromArgb(argb);
            reason = string.Empty;
            return true;
        }
        catch (ArgumentException)
        {
            RefusedTransparentBackColor.AddOrUpdate(control, TransparentRefusedMarker);
            reason = SurfaceCarrierReasons.AlphaRejected;
            return false;
        }
    }

    /// <summary>
    /// 绘制链失败时的**显式降级写入口**：允许像素归属非 Property 的控件落属性实心面。
    /// <para>唯一例外点（调用方 = <c>SkinDecorator.ApplyDegradedFace</c>）：owner-draw 控件的绘制像素归 Composer，
    /// 常规 <see cref="TryApply(Control?, ResolvedMaterial?, int?, out string?)"/> 会被归属守卫拒绝，
    /// 于是「绘制失败 ⇒ 降级实心面」从未发生。此处仍走本类同一写点，不产生第二写者。</para>
    /// </summary>
    /// <param name="control">目标控件。</param>
    /// <param name="material">已解析材质。</param>
    /// <param name="reason">不可投影原因（可空）。</param>
    internal static bool TryApplyDegraded(Control? control, ResolvedMaterial? material, out string? reason)
        => TryApplyCore(control, material, tintArgb: null, allowForeignOwner: true, out reason);

    private static bool TryApplyCore(
        Control? control, ResolvedMaterial? material, int? tintArgb, bool allowForeignOwner, out string? reason)
    {
        reason = null;
        if (control is null || material is null) { reason = "no-material"; return false; }

        // 像素归属守卫（INV-1）：已裁决为非属性 owner ⇒ 拒绝。
        // 未裁决（null，未装配/单测直调）保持旧行为，不把「未知」当 Property 放行成第二写者判据。
        // 降级入口显式豁免：绘制链已失败，属性实心面是该控件当前唯一的可见像素出口。
        if (!allowForeignOwner
            && SkinDecorator.RenderOwnerOf(control) is { } owner && owner != SurfaceRenderOwner.Property)
        {
            reason = "owner-" + owner.ToString().ToLowerInvariant();
            return false;
        }

        // 对齐是属性面契约的一部分：即使材质无实心底（透明标签）也必须落，故先于底色判定。
        ApplyTextAlignment(control);

        // 色值来源唯一：单一解析器按序取（半透明声明面 → 本帧数据面 → 合成图局部 → 父链不透明底），
        // 只在此处决定来源；来源变化时落一条可归因日志（禁把四个来源散落在调用方）。
        if (!TryResolvePropertyColor(control, material, out var baseArgb, out var colorSource))
        {
            reason = "no-opaque-base";
            return false;
        }

        // 半透明属性面保留材质 alpha；alpha 随来源一起入账，便于确认「玻璃面是否真的带 alpha 上屏」。
        var baseAlpha = (baseArgb >> 24) & 0xFF;
        NotePropertyColorSource(control, material, colorSource, baseAlpha);

        // accent tint 只叠在不透明底上；半透明属性面保留材质 alpha，避免 tint 把玻璃面重新压成实色。
        if (tintArgb is { } tint && baseAlpha == 255)
        {
            baseArgb = SurfaceColorComposition.Over(tint, baseArgb);
            baseAlpha = (baseArgb >> 24) & 0xFF;
        }

        var baseColor = Color.FromArgb(baseArgb);
        // 文字对比度按「半透明面叠到实际父底」后的可见色算；写入仍是带 alpha 的原值。
        var contrastBase = baseAlpha == 255
            ? baseArgb
            : SurfaceColorComposition.Over(baseArgb, SurfaceHostCompositor.OpaqueBehind(control));
        var contrast = Color.FromArgb(SurfaceForegroundPolicy.ForegroundFor(contrastBase));
        var needsBackColor = control.BackColor.ToArgb() != baseArgb;
        var needsForeColor = control.ForeColor.ToArgb() != contrast.ToArgb();
        var framed = control is ButtonBase or ComboBox;
        var stroke = DeclaredStroke(material);
        // 描边是否「已落笔」与底色无关：颜色或宽度没落笔也必须重投影（E6 / 诊断 07 B7）。
        var strokeStale = stroke is { } declared && !HasStroke(control, material, declared);
        if (!needsBackColor && !needsForeColor && !framed && !strokeStale) return true;

        if (needsBackColor)
        {
            // 不透明属性面统一走载体适配器落笔（出口纪律、圆角 fail-closed 在适配器单点执行）；
            // 只有需要保留声明 alpha 的控件仍直写（该通道不属于 ControlBackColor 的不透明出口）。
            if (baseColor.A == 255)
            {
                if (!WinFormsSurfaceCarrierAdapter.Instance.TryApplyBackColor(
                        control, baseArgb, BackColorContract(control), out var writeReason))
                {
                    reason = writeReason;
                    return false;
                }
            }
            else
            {
                try
                {
                    control.BackColor = baseColor;
                }
                catch (ArgumentException)
                {
                    // 控件拒绝 alpha（能力声明与平台实现不一致）：记一次并负缓存，下一拍起按不透明合成；
                    // 本方法不写第二次色（唯一材质写点，禁兜底制造第二写者）。
                    RefusedTransparentBackColor.AddOrUpdate(control, TransparentRefusedMarker);
                    reason = SurfaceCarrierReasons.AlphaRejected;
                    return false;
                }
            }
        }

        if (needsForeColor) control.ForeColor = contrast;

        ApplyStroke(control, material, baseColor, contrast, stroke);
        return true;
    }

    /// <summary>属性出口的绘制契约（唯一构造点在 <see cref="SurfacePaintContract.PropertyFace"/>）。</summary>
    private static SurfacePaintContract BackColorContract(Control control)
        => SurfacePaintContract.PropertyFace(SkinDecorator.SlotOf(control));

    /// <summary>
    /// 属性面能否承载声明描边（**唯一能力判据**）：只有 <see cref="ButtonBase"/> 有可写的
    /// <c>FlatAppearance.BorderColor/BorderSize</c>；System 风格由平台画边，本通道不改风格。
    /// <para>矩阵/测试与落笔共用本判据，禁在 <see cref="ApplyStroke"/> 与 <see cref="HasStroke"/> 各判一遍。</para>
    /// </summary>
    /// <param name="control">目标控件。</param>
    internal static bool CanExpressStroke(Control? control)
        => control is ButtonBase buttonBase && buttonBase.FlatStyle != FlatStyle.System;

    /// <summary>
    /// 描边落属性面：可表达者取声明色/宽度；不可表达者显式记降级（禁伪造）。
    /// <para>只改颜色与宽度，不改尺寸 / Dock（描边几何不在本批）。</para>
    /// </summary>
    private static void ApplyStroke(Control control, ResolvedMaterial material, Color baseColor, Color contrast, Color? stroke)
    {
        var border = stroke ?? ControlPaint.Dark(baseColor, 0.15f);
        switch (control)
        {
            case ComboBox combo:
                // 系统扁平边框不接受颜色；语义保留「可点击面」，不伪造描边。
                combo.FlatStyle = FlatStyle.Flat;
                LogUnavailable(control, material, stroke);
                return;
            case Button button when CanExpressStroke(button):
                // P1-6·按钮规格统一：描边宽取材质声明（未写 width ⇒ 1 DIP）+ 状态墨色（与 CSS --state-* 同比例），
                // 最小高度 24 DIP（不再是 32 统一），避免「系统 3D 边 + 白岛」。
                ApplyButtonSpec(button, material, baseColor, border, contrast);
                return;
            case ButtonBase buttonBase when CanExpressStroke(buttonBase):
                // 已 Flat 的按钮同样要更新描边色（旧实现只在 Standard 分支落笔 ⇒ 主题切换后边框不变）。
                if (buttonBase.FlatStyle != FlatStyle.Flat) buttonBase.FlatStyle = FlatStyle.Flat;
                buttonBase.FlatAppearance.BorderColor = border;
                WinFormsStateChannel.Bind(buttonBase, baseColor.ToArgb(), contrast.ToArgb());
                return;
            default:
                // 系统风格按钮 / ComboBox / ListBox / Panel / GroupBox / Label / TabPage 等无可用描边通道：
                // 显式记账（禁静默丢弃）。判据同 <see cref="CanExpressStroke"/>。
                LogUnavailable(control, material, stroke);
                return;
        }
    }

    /// <summary>该控件当前是否已经把声明描边落到属性面（判据与落笔同源：能力 + 已写值）。</summary>
    private static bool HasStroke(Control control, ResolvedMaterial material, Color stroke) => control switch
    {
        Button button => button.FlatAppearance.BorderColor.ToArgb() == stroke.ToArgb()
                         && button.FlatAppearance.BorderSize == DeclaredBorderSize(button, material),
        ButtonBase buttonBase => buttonBase.FlatAppearance.BorderColor.ToArgb() == stroke.ToArgb(),
        _ => false,
    };

    /// <summary>
    /// 文字对齐契约（**唯一实现**）：垂直居中，水平保持控件既有声明（Top*/Bottom* 只改纵向）。
    /// <para>单行 <see cref="TextBoxBase"/> 没有垂直对齐属性，强行改 <c>TextAlign</c> 只会伪造水平位移，
    /// 故保持原样（该类控件的「文字贴顶」是平台能力缺口，不在本契约伪造范围内）。</para>
    /// </summary>
    private static void ApplyTextAlignment(Control control)
    {
        if (control is TextBoxBase) return;

        switch (control)
        {
            // LinkLabel 派生自 Label，同一分支已覆盖。
            case Label label:
                label.TextAlign = VerticalCenterOf(label.TextAlign);
                break;
            case ButtonBase button:
                button.TextAlign = VerticalCenterOf(button.TextAlign);
                break;
        }
    }

    /// <summary>保持水平档位、纵向收敛到 Center。</summary>
    private static ContentAlignment VerticalCenterOf(ContentAlignment alignment) => alignment switch
    {
        ContentAlignment.TopLeft or ContentAlignment.MiddleLeft or ContentAlignment.BottomLeft
            => ContentAlignment.MiddleLeft,
        ContentAlignment.TopRight or ContentAlignment.MiddleRight or ContentAlignment.BottomRight
            => ContentAlignment.MiddleRight,
        _ => ContentAlignment.MiddleCenter,
    };

    /// <summary>
    /// 按钮统一规格（P1-6）：Flat + 声明描边宽度 + 居中 + Padding(8,0) + 不画视觉样式背景；
    /// hover/pressed 取状态墨色表（与 CSS <c>--state-*</c> 同源），最小高度 24 DIP。幂等，属性应用可重复调用。
    /// <para>描边宽度是几何：只能取材质声明（<see cref="SurfaceMaterialFace.DeclaredStroke"/>，未写 width ⇒ 1 DIP），
    /// 不得由状态层或载体常量另立。</para>
    /// </summary>
    private static void ApplyButtonSpec(Button button, ResolvedMaterial material, Color baseColor, Color border, Color contrast)
    {
        if (button.FlatStyle != FlatStyle.Flat)
        {
            button.FlatStyle = FlatStyle.Flat;
        }

        // 颜色/宽度每次幂等写：旧实现只在「刚切 Flat」时写色 ⇒ 已 Flat 的按钮换肤后边框不变（07 B7）。
        button.FlatAppearance.BorderColor = border;
        button.FlatAppearance.BorderSize = DeclaredBorderSize(button, material);
        button.Padding = new Padding(SurfaceButtonSpec.PaddingXDip, 0, SurfaceButtonSpec.PaddingXDip, 0);
        button.UseVisualStyleBackColor = false;
        WinFormsStateChannel.Bind(button, baseColor.ToArgb(), contrast.ToArgb());

        var minHeight = SurfaceLocMath.DipsToPixelsRound(
            SurfaceButtonSpec.MinHeightDip, button.DeviceDpi);
        if (button.MinimumSize.Height < minHeight)
            button.MinimumSize = new Size(button.MinimumSize.Width, minHeight);
    }

    /// <summary>
    /// 声明描边宽度 → 像素（**唯一来源** = 材质描边层：未写 <c>width</c> ⇒ 1 DIP，见 BorderSpec.TryParseWidths）。
    /// <para>WinForms <c>BorderSize</c> 只能单值 ⇒ 取四边最大；无描边声明 ⇒ 0（不伪造几何）。</para>
    /// </summary>
    private static int DeclaredBorderSize(Control control, ResolvedMaterial material)
    {
        var stroke = SurfaceMaterialFace.DeclaredStroke(material);
        if (stroke is null || !stroke.HasVisibleWidth) return SurfaceButtonSpec.BorderSize;

        var pixels = SurfaceLocMath.PixelRound(
            BorderUnits.DipsToPixels(stroke.Widths.Max, control.DeviceDpi), MidpointRounding.AwayFromZero);
        return Math.Max(pixels, SurfaceButtonSpec.BorderSize);
    }

    /// <summary>材质声明的描边色（唯一口径 = <see cref="SurfaceMaterialFace.DeclaredStroke"/>：主描边；无声明 ⇒ null）。</summary>
    /// <param name="material">已解析材质。</param>
    public static Color? DeclaredStroke(ResolvedMaterial material)
    {
        var stroke = SurfaceMaterialFace.DeclaredStroke(material);
        return stroke is null ? null : Color.FromArgb(stroke.Colors.Left);
    }

    /// <summary>无法表达描边的一次性降级记账（同结论跨控件只一条，防日志噪声）。</summary>
    private static void LogUnavailable(Control control, ResolvedMaterial material, Color? stroke)
    {
        if (stroke is null) return; // 无声明 = 旧行为，不算降级
        // 键按（类型, 材质, 描边色）而非控件实例：同型控件的结论逐字相同，再发一条不构成新证据。
        SurfaceLogEmission.EmitOnShape(
            SurfaceLogEmission.PropertyStrokeKey,
            control.GetType().Name + "|" + material.MaterialId,
            stroke.Value.ToArgb() + "|control-cannot-express-stroke",
            () => FrontEndDrivenLog.Log("SkinDecorator_property_stroke_unavailable", new
            {
                type = control.GetType().Name,
                material = material.MaterialId,
                stroke = stroke.Value.ToArgb(),
                reason = "control-cannot-express-stroke",
            }));
    }

    /// <summary>
    /// 属性色来源层（封闭枚举；与 <see cref="SurfaceHostCompositor.BehindOf"/> 同序）。
    /// <para>用途只有一个：让「这一笔底色从哪来」可归因（帧数据面 / 合成图局部 / 父链不透明底）。</para>
    /// </summary>
    private enum PropertyColorSource
    {
        /// <summary>本帧数据面（Field 帧的卡样本；与整窗合成同一帧）。</summary>
        Frame = 0,

        /// <summary>本窗合成图局部均值。</summary>
        Composite = 1,

        /// <summary>父链不透明底 / 页底色（确定性下界）。</summary>
        Parent = 2,

        /// <summary>材质声明面（半透明属性面：保留 fill/gradient 的原始 alpha）。</summary>
        Material = 3,
    }

    /// <summary>最近一次属性色来源 + alpha（变化才落日志；每控件一条）。</summary>
    private static readonly ConditionalWeakTable<Control, ColorSourceState> PropertyColorSources = new();

    private sealed class ColorSourceState
    {
        internal PropertyColorSource Source { get; set; }
        internal int Alpha { get; set; } = -1;
    }

    /// <summary>
    /// 属性色的**唯一解析器**：按 alpha 裁决二选一（保留 alpha → 声明面；否则不透明合成），
    /// 不透明路径仍先读本帧数据面、再由 <see cref="SurfaceHostCompositor"/> 落父链/合成图底。
    /// <para>alpha 只来自裁决链（Card 逐槽决策；无决策源按已登记降级口径）；本方法不再按
    /// 「控件类型 + fill alpha」自行分类。</para>
    /// </summary>
    private static bool TryResolvePropertyColor(
        Control control, ResolvedMaterial material, out int argb, out PropertyColorSource source)
    {
        var alpha = ResolveAlpha(control);

        if (alpha == UiAlphaHandling.Preserve
            && SurfaceHostCompositor.TryFace(control, material, preserveAlpha: true, out var translucent))
        {
            argb = translucent.Argb;
            source = PropertyColorSource.Material;
            return true;
        }

        if (TryGetProjectedColor(control, out argb))
        {
            source = PropertyColorSource.Frame;
            return true;
        }

        if (SurfaceHostCompositor.TryFace(control, material, preserveAlpha: false, out var solid))
        {
            argb = solid.Argb;
            source = solid.Source == SurfaceBehindSource.Composite
                ? PropertyColorSource.Composite
                : PropertyColorSource.Parent;
            return true;
        }

        argb = 0;
        source = PropertyColorSource.Parent;
        return false;
    }

    /// <summary>
    /// 属性面 alpha 的**唯一读取点**：Card 逐槽写出口决策 → 处理方式。
    /// <para>无决策源（未装载声明 / 探针 / 单测）时走 <see cref="UiAlphaRules"/> 的已登记降级口径；
    /// 控件不能兑现透明背景时降为预合成不透明（能力单源 = 族声明 <see cref="SurfaceControlFamilySpec.SupportsTransparentBackColor"/>）。</para>
    /// </summary>
    internal static UiAlphaHandling ResolveAlpha(Control control)
    {
        // M3-a：输入面（文本/选择）的 alpha 以共享计划为唯一来源；能力不足仍收束到预合成。
        // 只接管属性出口（ControlBackColor）；HostUnderlay 等由执行端（P2b/P3）接管，属性通道不越权。
        // 关闭开关 ⇒ 逐字回到旧 Card 决策路径（可回滚）。
        if (InputSurfaceSwitches.WinFormsPlanEnabled
            && TextInputPathBinding.TryGet(control, out var planned)
            && planned.Face.ConcreteOutlet == UiWriteOutlet.ControlBackColor)
        {
            var plannedAlpha = planned.Face.Alpha;
            return plannedAlpha == UiAlphaHandling.Preserve && !CanCarryTransparentBackColor(control)
                ? UiAlphaHandling.PrecompositeOpaque
                : plannedAlpha;
        }

        var decision = SkinDecorator.DecisionOf(control);
        var alpha = decision?.Alpha
                    ?? UiAlphaRules.Decide(faceAvailable: true, faceAcceptsAlpha: true);
        if (alpha == UiAlphaHandling.Preserve && !CanCarryTransparentBackColor(control))
        {
            return UiAlphaHandling.PrecompositeOpaque;
        }

        return alpha;
    }

    /// <summary>控件能否兑现透明背景（单一能力声明 = 族标志；反射只负责启用与核验）。</summary>
    private static bool CanCarryTransparentBackColor(Control control)
    {
        if (RefusedTransparentBackColor.TryGetValue(control, out _)) return false;
        var family = WinFormsControlFamilyMap.Resolve(control, null);
        if (family is not { SupportsTransparentBackColor: true }) return false;
        return TryEnableTransparentBackColor(control)
               && ControlStyleAccess.TryGetStyle(control, ControlStyles.SupportsTransparentBackColor, out var enabled)
               && enabled;
    }

    private static readonly ConditionalWeakTable<Control, object> TransparentBackColorEnabled = new();
    private static readonly object TransparentBackColorMarker = new();

    /// <summary>控件拒绝 alpha 的负缓存（避免每拍重复尝试与日志风暴；下一拍起按不透明合成）。</summary>
    private static readonly ConditionalWeakTable<Control, object> RefusedTransparentBackColor = new();
    private static readonly object TransparentRefusedMarker = new();

    /// <summary>启用 WinForms 的透明背景样式（幂等；反射不可用 ⇒ false，调用方回退不透明合成）。</summary>
    private static bool TryEnableTransparentBackColor(Control control)
    {
        if (TransparentBackColorEnabled.TryGetValue(control, out _)) return true;
        if (!ControlStyleAccess.TrySetStyle(control, ControlStyles.SupportsTransparentBackColor, true)) return false;
        TransparentBackColorEnabled.AddOrUpdate(control, TransparentBackColorMarker);
        return true;
    }

    /// <summary>记录属性色来源（每控件「来源 + alpha」不变则不重发；任一变化即重发）。</summary>
    private static void NotePropertyColorSource(
        Control control, ResolvedMaterial material, PropertyColorSource source, int alpha)
    {
        if (PropertyColorSources.TryGetValue(control, out var last)
            && last.Source == source
            && last.Alpha == alpha)
        {
            return;
        }

        PropertyColorSources.AddOrUpdate(control, new ColorSourceState { Source = source, Alpha = alpha });
        FrontEndDrivenLog.Log("SkinDecorator_property_color_source", new
        {
            type = control.GetType().Name,
            control = control.Name,
            material = material.MaterialId,
            source = source.ToString().ToLowerInvariant(),
            alpha,
        });
    }

    /// <summary>
    /// 本帧数据面的属性色（三投影器同一帧）：不可用 ⇒ false，调用方回退材质声明面。
    /// <para>这是「属性通道只做投影」的唯一入口：不采样背板、不重算玻璃。</para>
    /// </summary>
    private static bool TryGetProjectedColor(Control control, out int argb)
    {
        argb = 0;
        if (SurfaceCompositionRoot.Ports.Projection is not { } projection) return false;
        if (control.FindForm() is not { } form) return false;
        return projection.TryProjectColor(SurfaceAmbient.IdOf(form), SurfaceAmbient.IdOf(control), out argb, out _);
    }

    /// <summary>材质底色 → 属性通道可承载的不透明 ARGB（首个 fill/gradient 层）。</summary>
    /// <param name="control">目标控件（提供父级不透明底）。</param>
    /// <param name="material">已解析材质。</param>
    /// <param name="argb">不透明底色（A=255）。</param>
    public static bool TryGetOpaqueBase(Control control, ResolvedMaterial material, out int argb)
    {
        if (SurfaceHostCompositor.TrySolidFace(control, material, out var face))
        {
            argb = face.Argb;
            return true;
        }

        argb = 0;
        return false;
    }

    /// <summary>
    /// 给定面底色的可读前景色：实现单源 = <see cref="SurfaceForegroundPolicy"/>（WCAG 相对亮度 + 对比度比）。
    /// <para>属性通道与自绘外壳（C1）共用本入口，禁在载体侧再写第二份亮度公式。</para>
    /// </summary>
    /// <param name="background">面底色。</param>
    public static Color ForegroundFor(Color background)
        => Color.FromArgb(SurfaceForegroundPolicy.ForegroundFor(background.ToArgb()));

    /// <summary>给定材质与宿主控件的可读前景色（无法取不透明底 ⇒ 深色墨）。</summary>
    /// <param name="control">目标控件（提供父级不透明底）。</param>
    /// <param name="material">已解析材质。</param>
    public static Color ContrastOf(Control control, ResolvedMaterial material)
        => TryGetOpaqueBase(control, material, out var argb)
            ? Color.FromArgb(SurfaceForegroundPolicy.ForegroundFor(argb))
            : Color.FromArgb(SurfaceForegroundPolicy.DarkInkArgb);

    /// <summary>两色 WCAG 对比度比（判据用；1..21）。</summary>
    /// <param name="a">颜色 A。</param>
    /// <param name="b">颜色 B。</param>
    public static double ContrastRatio(Color a, Color b)
        => SurfaceForegroundPolicy.ContrastRatio(a.ToArgb(), b.ToArgb());
}
