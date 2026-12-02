#nullable enable

using System;
using Card.Surface.Contract;
using Card.Surface.Contract.Scene;
using UiBackend;

namespace Share.SurfacePaint.Hosting.Backdrop;

/// <summary>
/// 窗口作用域键（背板场/模糊/face 缓存的命名空间）：同一时刻一个窗口一份场，控件只按矩形取样。
/// </summary>
/// <param name="WindowId">窗口标识（多窗口命名空间的唯一键）。</param>
/// <param name="Dpi">窗口当前 DPI。</param>
/// <param name="WidthPx">客户区像素宽。</param>
/// <param name="HeightPx">客户区像素高。</param>
/// <param name="Quality">声明质量档（进缓存键，不参与像素推导）。</param>
/// <param name="GeometryRevision">几何修订（尺寸/DPI 变化时递增；face 据此失效）。</param>
public readonly record struct WindowSurfaceKey(
    string WindowId,
    int Dpi,
    int WidthPx,
    int HeightPx,
    string Quality,
    long GeometryRevision)
{
    /// <summary>键是否可用于取样（窗口标识与像素尺寸都必须成立）。</summary>
    public bool IsValid => !string.IsNullOrEmpty(WindowId) && WidthPx > 0 && HeightPx > 0;
}

/// <summary>
/// 背板需求（**声明面**）：允许哪些来源、可接受的最大陈旧时间。
/// <para>来源是声明结果，不是调用点临时猜测：同一份控件绑定必须能表达「WinForms 允许整窗合成、
/// 不允许桌面」与「HTML 允许父合成、允许页场」这两种不同需求。</para>
/// <para>缺省需求见 <see cref="SurfaceBackdropDemand.Default"/>：窗口/父/页场/引擎纹理可用，桌面不可用。
/// <c>default(struct)</c> 表示全不允许，调用方应显式取 <see cref="SurfaceBackdropDemand.Default"/>。</para>
/// </summary>
/// <param name="AllowsWindowComposite">允许整窗合成（窗口客户区控件树）。</param>
/// <param name="AllowsDesktop">允许桌面捕获（逐像素桌面透明）。</param>
/// <param name="AllowsEngineTexture">允许引擎纹理。</param>
/// <param name="MaxAgeMs">可接受的最大陈旧时间（毫秒；≤0 = 不限）。</param>
/// <param name="AllowsParentComposite">允许父面板合成（控件所在父容器的子树）。</param>
/// <param name="AllowsPageField">允许声明页场（无控件内容）。</param>
public readonly record struct SurfaceBackdropDemand(
    bool AllowsWindowComposite = true,
    bool AllowsDesktop = false,
    bool AllowsEngineTexture = true,
    int MaxAgeMs = 2000,
    bool AllowsParentComposite = true,
    bool AllowsPageField = true)
{
    /// <summary>缺省需求（窗口/父/页场/引擎纹理可用，桌面不可用）。</summary>
    public static SurfaceBackdropDemand Default { get; } = new(
        AllowsWindowComposite: true,
        AllowsDesktop: false,
        AllowsEngineTexture: true,
        MaxAgeMs: 2000,
        AllowsParentComposite: true,
        AllowsPageField: true);
}

/// <summary>
/// 一次背板取样的**唯一产物**：来源种类 + 版本 + 内容态 + 该矩形像素 + 原点/DPI + 原因。
/// <para><see cref="Pixels"/> 是本次合成期内可读的光栅帧；不属于场本体，调用方不得跨帧长期持有。</para>
/// </summary>
/// <param name="Kind">来源种类（None 不等于失败；不可用必须带原因）。</param>
/// <param name="Version">内容版本（进模糊/face 缓存键；内容变化必须递增）。</param>
/// <param name="Content">内容层像素事实（决定哪些依赖背板像素的光学项可兑现）。</param>
/// <param name="Pixels">该取样矩形的像素（不可用时为 null）。</param>
/// <param name="OriginXDip">取样矩形左上角的屏幕 DIP X。</param>
/// <param name="OriginYDip">取样矩形左上角的屏幕 DIP Y。</param>
/// <param name="Dpi">取样像素所属 DPI。</param>
/// <param name="Reason">不可用原因码（可用时为空串）。</param>
public readonly record struct SurfaceBackdropSample(
    SurfaceBackdropKind Kind,
    long Version,
    SurfaceBackdropContent Content,
    SurfaceRasterFrame Pixels,
    float OriginXDip,
    float OriginYDip,
    int Dpi,
    string Reason);

/// <summary>
/// 背板场（窗口级）：声明需求 → 唯一来源 → 按矩形取样。
/// <para>背板是窗口级场，不是控件级截图；一个窗口一份场，控件按矩形取样，不自己拍父级。</para>
/// <para>来源是裁决结果：<see cref="SurfaceBackdropKind.None"/> 不等于失败，只有不可用才降档；
/// 等待态（未请求/进行中）不得据此扣档，也不得冒充已有像素。</para>
/// </summary>
public interface ISurfaceBackdropField
{
    /// <summary>
    /// 按窗口 + 矩形 + 需求取一帧背板样本。
    /// </summary>
    /// <param name="window">窗口作用域键。</param>
    /// <param name="region">取样矩形（屏幕 DIP；与 <see cref="SurfaceRectDip"/> 的口径一致）。</param>
    /// <param name="demand">来源需求声明。</param>
    /// <param name="sample">成功时的样本；失败时为默认值（不得读）。</param>
    /// <param name="reason">失败原因码（成功时为空串）。</param>
    bool TryCapture(
        in WindowSurfaceKey window,
        in SurfaceRectDip region,
        in SurfaceBackdropDemand demand,
        out SurfaceBackdropSample sample,
        out string reason);
}

/// <summary>
/// 来源选择的**唯一规则表**：声明来源 × 需求 ⇒ 实际来源。
/// <para>声明来源是首选；不被需求允许时按固定回退序选择，不允许调用点各写一份 <c>if</c> 链。</para>
/// </summary>
public static class SurfaceBackdropFieldRules
{
    /// <summary>该需求是否允许指定来源。</summary>
    /// <param name="demand">需求声明。</param>
    /// <param name="kind">来源种类。</param>
    public static bool Allows(in SurfaceBackdropDemand demand, SurfaceBackdropKind kind) => kind switch
    {
        SurfaceBackdropKind.PageField => demand.AllowsPageField,
        SurfaceBackdropKind.ParentComposite => demand.AllowsParentComposite,
        SurfaceBackdropKind.WindowComposite => demand.AllowsWindowComposite,
        SurfaceBackdropKind.EngineTexture => demand.AllowsEngineTexture,
        SurfaceBackdropKind.Desktop => demand.AllowsDesktop,
        _ => false,
    };

    /// <summary>
    /// 选择来源：声明来源优先；否则按「父合成 → 整窗合成 → 页场 → 引擎纹理 → 桌面」回退。
    /// </summary>
    /// <param name="declared">声明来源。</param>
    /// <param name="demand">需求声明。</param>
    /// <param name="chosen">实际来源（无可用来源时为 <see cref="SurfaceBackdropKind.None"/>）。</param>
    /// <param name="reason">无可用来源时的原因码。</param>
    public static bool TryChoose(
        SurfaceBackdropKind declared,
        in SurfaceBackdropDemand demand,
        out SurfaceBackdropKind chosen,
        out string reason)
    {
        reason = string.Empty;
        if (Allows(demand, declared))
        {
            chosen = declared;
            return true;
        }

        ReadOnlySpan<SurfaceBackdropKind> fallback = new[]
        {
            SurfaceBackdropKind.ParentComposite,
            SurfaceBackdropKind.WindowComposite,
            SurfaceBackdropKind.PageField,
            SurfaceBackdropKind.EngineTexture,
            SurfaceBackdropKind.Desktop,
        };

        for (var i = 0; i < fallback.Length; i++)
        {
            if (Allows(demand, fallback[i]))
            {
                chosen = fallback[i];
                return true;
            }
        }

        chosen = SurfaceBackdropKind.None;
        reason = "backdrop-source-not-allowed";
        return false;
    }

    /// <summary>来源 → 稳定词（Detail/日志/断言共用，不含执行者叙述）。</summary>
    /// <param name="kind">来源种类。</param>
    public static string TokenOf(SurfaceBackdropKind kind) => kind switch
    {
        SurfaceBackdropKind.PageField => "pagefield",
        SurfaceBackdropKind.ParentComposite => "parent-composite",
        SurfaceBackdropKind.WindowComposite => "window-composite",
        SurfaceBackdropKind.EngineTexture => "engine-texture",
        SurfaceBackdropKind.Desktop => "desktop",
        _ => "none",
    };
}
