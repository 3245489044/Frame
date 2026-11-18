#nullable enable

using System;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using Card.Contract.Plan;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.WinForms.Paint.Carrier.Planning;
using FrontEndDriven.WinForms.Paint.Carrier.Present;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;
using Modules.CapabilityResolution;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Carrier.Skin;

/// <summary>
/// 宿主合成面（本批只做 A=255 的实心玻璃面）：fill 叠到父链不透明底。
/// <para>属性通道不能承载 alpha，所有 alpha 必须在这里单点落成 A=255；绘制通道不经过本类。</para>
/// </summary>
/// <param name="Argb">不透明 ARGB。</param>
/// <param name="SourceMaterial">来源材质 id。</param>
/// <param name="Step">回落梯度步。</param>
/// <param name="Revision">宿主链底色/DPI 摘要（变更即失效）。</param>
public sealed record SurfaceFace(
    int Argb,
    string SourceMaterial,
    SurfaceFallbackStep Step,
    int Revision)
{
    /// <summary>
    /// 基色来源层（结构化事实：日志/诊断据此区分「合成图 / 真磨砂 / 磨砂页场 / 父链不透明底」）。
    /// <para>默认 <see cref="SurfaceBehindSource.Opaque"/>：未显式赋值时不得被读成「磨砂生效」。</para>
    /// </summary>
    public SurfaceBehindSource Source { get; init; } = SurfaceBehindSource.Opaque;
}

/// <summary>属性通道基色的来源层（封闭枚举；与磨砂取样链同序）。</summary>
public enum SurfaceBehindSource
{
    /// <summary>父链不透明底 / 页底色（确定性下界）。</summary>
    Opaque = 0,

    /// <summary>本窗合成图局部均值。</summary>
    Composite = 1,

    /// <summary>背板内容层（真磨砂）。</summary>
    Content = 2,

    /// <summary>声明页场（磨砂页场；低频背景，不等于有内容）。</summary>
    PageField = 3,
}

/// <summary>
/// 宿主合成器：属性通道的唯一“底色 → 不透明面”实现。
/// <para>父链首个显式上色的不透明底；系统默认/继承背景视为未上色，一路向上到页面底色。</para>
/// </summary>
public static class SurfaceHostCompositor
{
    // 每控件缓存上次 revision（颜色/DPI/尺寸未变 ⇒ 复用，避免重复摘要计算）。
    private static readonly ConditionalWeakTable<Control, RevisionBox> Revisions = new();

    // 本方法给窗体落的页底色（用于区分「应用声明」与「上一轮垫的底色」，主题切换时据此重设）。
    private static readonly ConditionalWeakTable<Form, AppliedBackground> AppliedPageBackgrounds = new();

    /// <summary>
    /// 「是否声明过底色」判据（**不用固定颜色当哨兵**）。
    /// <para>WinForms 没有公开「本地是否赋过 BackColor」的查询（<c>ShouldSerializeBackColor</c> 是 protected），
    /// 因此用**继承语义**判定：本地值与「会被继承到的值」不同 ⇒ 有本地声明。</para>
    /// <list type="bullet">
    /// <item>有父级：与 <c>Parent.BackColor</c>（有效值，含再向上继承）比较。</item>
    /// <item>根窗体：与 <see cref="Control.DefaultBackColor"/> 比较（窗体无父级，非默认值只能是本地声明）。</item>
    /// </list>
    /// <para>这修掉了「声明色恰好等于 <see cref="SystemColors.Control"/> 就被当成未上色」：
    /// 只要它和继承值不同就算声明。残余不可判唯一情形是「显式赋成与继承值相同的颜色」——
    /// WinForms setter 对同值赋值直接 no-op，任何判据都观测不到；该情形像素等价，无视觉后果。</para>
    /// </summary>
    /// <param name="control">待判定控件。</param>
    internal static bool IsStyled(Control control)
        => control.Parent is { } parent
            ? control.BackColor.ToArgb() != parent.BackColor.ToArgb()
            : control.BackColor.ToArgb() != Control.DefaultBackColor.ToArgb();

    /// <summary>
    /// 把页面底色落到窗口根（**底色唯一真源** = Card 计划的 <c>engine.ui.tokens.page_fill</c>）。
    /// <para>计划不可用 ⇒ 不写（禁回落到第二份材质目录值）；Q8 搬迁完成后本注释同步删除。
    /// WinForms 的 <see cref="Control.BackColor"/> 对未声明控件沿父链继承，因此只改根窗体即可让
    /// 「实际像素」与 <see cref="OpaqueBehind"/> 的合成基准同为页底色；否则未上色的面板会画成
    /// <see cref="SystemColors.Control"/>，而玻璃面按页底色预合成，同屏出现两套底色。
    /// 已显式上色的窗体（含测试台）保持声明优先；主题切换时本方法垫的底色会跟随重设。幂等。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    internal static void EnsurePageBackground(Form form)
    {
        // 页色单源（窗口级优先；未建窗口态 ⇒ 进程端口）；未发布 ⇒ 不写（不伪造、不回落第二来源）。
        var pageSource = SurfaceRefreshHost.StateOf(form);
        if ((pageSource?.Current ?? PageColorSource.Current) is not { } planColor) return;
        var argb = unchecked((int)planColor);
        if (IsStyled(form)
            && (!AppliedPageBackgrounds.TryGetValue(form, out var applied) || applied.Argb != form.BackColor.ToArgb()))
        {
            return; // 应用自己声明的底色：不覆盖。
        }

        if (form.BackColor.ToArgb() != argb)
        {
            AppliedPageBackgrounds.AddOrUpdate(form, new AppliedBackground(argb));
            form.BackColor = Color.FromArgb(argb);
        }
        else if (!AppliedPageBackgrounds.TryGetValue(form, out _))
        {
            AppliedPageBackgrounds.AddOrUpdate(form, new AppliedBackground(argb));
        }
    }

    /// <summary>本方法给窗体落下的页底色（主题切换时用来判断「当前本地值是不是我们垫的」）。</summary>
    private sealed class AppliedBackground
    {
        public AppliedBackground(int argb) => Argb = argb;

        public int Argb { get; }
    }

    /// <summary>
    /// 属性通道的唯一基色来源：本窗合成图局部均值 → 背板内容层 → 声明页场 → 父链不透明底。
    /// <para>顺序不可交换：合成图已含页场与下层卡面；背板只含内容层；页场是低频背景；页底色是最后的确定性下界。</para>
    /// </summary>
    /// <param name="control">目标控件。</param>
    private static (int Argb, SurfaceBehindSource Source) BehindOf(Control control)
    {
        if (SurfacePresentHost.TrySampleComposite(control, out var local))
        {
            return (local, SurfaceBehindSource.Composite);
        }

        if (SurfaceFrostedFace.TrySample(control, out var frosted))
        {
            return (frosted.Argb, frosted.Source == SurfaceFrostedFace.FrostSource.Content
                ? SurfaceBehindSource.Content
                : SurfaceBehindSource.PageField);
        }

        return (OpaqueBehind(control), SurfaceBehindSource.Opaque);
    }

    /// <summary>材质 → 不透明合成面（无 fill/gradient ⇒ false）。</summary>
    /// <param name="control">目标控件（提供父链底色）。</param>
    /// <param name="material">已解析材质。</param>
    /// <param name="face">合成面。</param>
    public static bool TrySolidFace(Control control, ResolvedMaterial material, out SurfaceFace face)
    {
        face = default!;
        // 填充取值单源 = SurfaceMaterialFace（与页底色/属性通道同一口径：fill|gradient、A>0 叠底）。
        // 属性通道不能承载 alpha：基色取「控件背后的真实像素」（合成图/背板），再由材质 fill 叠色。
        // 透明度策略唯一运行期读点（UiPlan.AlphaPolicyFor）：结构面（Composed）不得再叠不透明底，
        // Legacy / 属性面（PropertyOpaque）逐值等同旧行为。
        // 声明产物/程序集缺件 ⇒ 记一条并退回逐值相同的不透明口径（禁静默，也禁把像素路径拖崩）。
        UiAlphaPolicy policy;
        try
        {
            policy = CardUiPlanHost.AlphaPolicyFor("property");
        }
        catch (Exception error)
        {
            FrontEndDrivenLog.Log("UiCardPlan_unavailable_at_compositor", new { reason = error.GetType().Name });
            policy = UiAlphaPolicy.PropertyOpaque;
        }

        var behind = policy == UiAlphaPolicy.Structural
            ? (Argb: OpaqueBehind(control), Source: SurfaceBehindSource.Opaque)
            : BehindOf(control);
        if (!UiMaterialFillPolicy.TrySelectFill(SurfaceMaterialFace.FillLayersOf(material), out var selected)) return false;
        var argb = SurfaceColorComposition.Over((int)selected, behind.Argb);

        face = new SurfaceFace(argb, material.MaterialId, material.FallbackStep, RevisionOf(control))
        {
            Source = behind.Source,
        };
        return true;
    }

    /// <summary>
    /// 父链首个**显式声明过**的不透明底色；继承父色（无本地值）视为「未上色」，一路向上。
    /// 全链未上色 ⇒ 页面底色（声明缺失时仍回落 <see cref="SystemColors.Control"/>，零回归）。
    /// </summary>
    /// <param name="control">目标控件。</param>
    public static int OpaqueBehind(Control control)
    {
        for (var parent = control.Parent; parent is not null; parent = parent.Parent)
        {
            if (!IsStyled(parent)) continue;
            var background = parent.BackColor;
            if (background.A == 255) return background.ToArgb();
        }

        // 页色单源：窗口级端口 → 进程端口 → 根窗体已落下的页色 → 平台兜底（未装配测试宿主）。
        // 不再读第二份材质目录，也不直读计划（同一事实两个入口会分歧）。
        var windowState = SurfaceRefreshHost.StateOfControl(control);
        if ((windowState?.Current ?? PageColorSource.Current) is { } pageColor) return unchecked((int)pageColor);
        var form = control.FindForm();
        if (form is not null && IsStyled(form) && form.BackColor.A == 255) return form.BackColor.ToArgb();
        // 显式缺值出口（AX.NoSilentOutlet）：未装配宿主 / 未装载计划走到平台色时必须可归因。
        FrontEndDrivenLog.Log("page-color-unresolved", new
        {
            type = control.GetType().Name,
            control = control.Name,
            reason = "plan-missing",
        });
        return SystemColors.Control.ToArgb();
    }

    /// <summary>宿主链底色/DPI 摘要（颜色或 DPI/尺寸变化 ⇒ revision 变；未变化 ⇒ 复用上次值）。</summary>
    /// <param name="control">目标控件。</param>
    public static int RevisionOf(Control control)
    {
        var box = Revisions.GetValue(control, static _ => new RevisionBox());
        var behind = BehindOf(control).Argb;
        var dpi = control.DeviceDpi;
        var width = control.Width;
        var height = control.Height;
        if (box.Valid && box.Behind == behind && box.Dpi == dpi && box.Width == width && box.Height == height)
        {
            return box.Value;
        }

        box.Behind = behind;
        box.Dpi = dpi;
        box.Width = width;
        box.Height = height;
        box.Value = HashCode.Combine(behind, dpi, width, height);
        box.Valid = true;
        return box.Value;
    }

    private sealed class RevisionBox
    {
        public int Value { get; set; } = -1;
        public int Behind { get; set; }
        public int Dpi { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public bool Valid { get; set; }
    }
}
