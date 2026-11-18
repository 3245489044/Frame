#nullable enable

using System;
using System.Collections.Generic;

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// 材质**显式声明**的装饰能力。
/// <para>旧判据「层栈里有没有 backdrop」是代理推断：换一个不含 backdrop 的材质，装饰就静默消失，
/// 且没有任何记账。这里把意图写成声明，载体只按声明执行。</para>
/// </summary>
[Flags]
public enum SurfaceDecoration
{
    /// <summary>未声明任何装饰能力。</summary>
    None = 0,

    /// <summary>页场承接：本面**不铺不透明底**，背景由页面场（渐变 + 径向光 + 丝带）负责。</summary>
    PageField = 1 << 0,

    /// <summary>卡片 chrome：留白环 + 外发光（同一张页面场的切片）。</summary>
    Chrome = 1 << 1,

    /// <summary>虹彩环（材质层里的 specular/spectral）。</summary>
    Ring = 1 << 2,

    /// <summary>边缘彩带（3.6px 细窄带，只承载族内色相）。</summary>
    EdgeBand = 1 << 3,

    /// <summary>折射纹理（噪声叠加）。</summary>
    Texture = 1 << 4,

    /// <summary>
    /// 玻璃体积：面背后**真的有 backdrop 层**（模糊/折射底层），而不是用不透明色假装透亮。
    /// <para>这是「层次/玻璃体积」在契约层的唯一可断言表达：requires 写了它，结构槽材质必须声明且在层栈里交付。</para>
    /// </summary>
    Backdrop = 1 << 5,
}

/// <summary>载体无关的绘制阶段（两载体共用顺序，载体只决定每阶段怎么落笔）。</summary>
public enum SurfacePaintStage
{
    /// <summary>页面场：渐变 + 径向光 + 丝带。</summary>
    PageField,

    /// <summary>面基底：fill / gradient / backdrop / stroke / shadow（静态层）。</summary>
    Base,

    /// <summary>面上的加法层：光斑 / 虹彩环（随光态变化的 specular 层）。</summary>
    Dynamic,

    /// <summary>卡片 chrome：留白环 + 外发光 + 彩带 + 纹理。</summary>
    Chrome,

    /// <summary>结构宿主的 1px 内衬边。</summary>
    FrameEdge,
}

/// <summary>控件在装饰序列里的角色（与载体无关）。</summary>
public enum SurfaceDecorScope
{
    /// <summary>普通面：只消费自身的装饰声明。</summary>
    Face,

    /// <summary>页场宿主：背景由页面场承载（分割容器 / 结构壳）。</summary>
    PageHost,

    /// <summary>
    /// 卡片自身：在**本矩形内**消费父页场切片（B3）。
    /// <para>与 <see cref="PageHost"/> 的区别只在几何归属：阶段集相同，采样矩形取控件自身。</para>
    /// </summary>
    Material,
}

/// <summary>
/// 边框宿主适用性的**唯一判据**：角色与族声明的边缘归属在这里对上，阶段表与绘制侧都读同一处。
/// <para>此前 `SurfaceDecorPlan.Resolve` 用 <c>scope == PageHost</c> 决定 FrameEdge 阶段，
/// 绘制侧再判一次 <c>edgeMode != FrameHost</c>：两条规则各写一份，改一处漏一处就分叉（RED-07）。</para>
/// </summary>
public static class SurfaceEdgeChannelRules
{
    /// <summary>该角色对应的边缘归属（只有页场宿主进入 FrameHost 通道）。</summary>
    /// <param name="scope">控件角色。</param>
    public static SurfaceEdgeMode EdgeModeOf(SurfaceDecorScope scope)
        => scope == SurfaceDecorScope.PageHost ? SurfaceEdgeMode.FrameHost : SurfaceEdgeMode.Material;

    /// <summary>该角色是否进入 FrameEdge 阶段（= 其边缘归属为 FrameHost）。</summary>
    /// <param name="scope">控件角色。</param>
    public static bool UsesFrameEdge(SurfaceDecorScope scope) => EdgeModeOf(scope) == SurfaceEdgeMode.FrameHost;

    /// <summary>该边缘归属是否由边框宿主承接（绘制侧的唯一判据）。</summary>
    /// <param name="mode">族声明的边缘归属。</param>
    public static bool UsesFrameEdge(SurfaceEdgeMode mode) => mode == SurfaceEdgeMode.FrameHost;
}

/// <summary>
/// 装饰决策的**唯一入口**：由材质声明 + 角色 + 页场可用性算出「这个槽位该画哪些阶段」。
/// <para>
/// 缺声明不静默：材质**没写** <c>decor</c> ⇒ <see cref="Missing"/> 非空（与角色/页场无关，卡片/嵌套/叶子一视同仁）。
/// 想表达「本面不承接装饰」必须显式写 <c>decor = ""</c>。<see cref="Missing"/> 非空即红，调用方必须记账。
/// </para>
/// </summary>
public sealed record SurfaceDecorPlan(
    SurfaceDecoration Declared,
    IReadOnlyList<SurfacePaintStage> Stages,
    string Missing)
{
    /// <summary>规范阶段顺序：页场 → 面基底 → 面上的加法层 → 卡片 chrome → 结构边。</summary>
    private static readonly SurfacePaintStage[] Canonical =
    {
        SurfacePaintStage.PageField,
        SurfacePaintStage.Base,
        SurfacePaintStage.Dynamic,
        SurfacePaintStage.Chrome,
        SurfacePaintStage.FrameEdge,
    };

    /// <summary>空计划（无材质）。</summary>
    public static readonly SurfaceDecorPlan None =
        new(SurfaceDecoration.None, Array.Empty<SurfacePaintStage>(), string.Empty);

    /// <summary>本计划是否执行该阶段。</summary>
    public bool Paints(SurfacePaintStage stage)
    {
        for (var i = 0; i < Stages.Count; i++)
        {
            if (Stages[i] == stage) return true;
        }

        return false;
    }

    /// <summary>本计划是否声明了该能力（chrome 内部特性也据此裁剪）。</summary>
    public bool Declares(SurfaceDecoration capability) => (Declared & capability) == capability;

    /// <summary>
    /// 解析某槽位的装饰计划。
    /// </summary>
    /// <param name="material">已解析材质（能力来自其 <c>decor</c> 声明）。</param>
    /// <param name="scope">控件角色。</param>
    /// <param name="pageFieldAvailable">页面场是否可用（档位未关闭装饰）。</param>
    public static SurfaceDecorPlan Resolve(
        ResolvedMaterial? material, SurfaceDecorScope scope, bool pageFieldAvailable)
    {
        if (material is null)
        {
            return new SurfaceDecorPlan(SurfaceDecoration.None, Array.Empty<SurfacePaintStage>(), "material-missing");
        }

        var declared = material.Decoration;
        // decor 是否写过由产物保真（decor="" = 显式「不承接装饰」）；没写 = 静默缺声明 ⇒ 非空即红。
        var missing = material.DecorDeclared ? string.Empty : "decor-undeclared:" + material.MaterialId;

        var stages = new List<SurfacePaintStage>(Canonical.Length);
        foreach (var stage in Canonical)
        {
            var keep = stage switch
            {
                SurfacePaintStage.PageField => (scope == SurfaceDecorScope.PageHost || scope == SurfaceDecorScope.Material)
                                               && pageFieldAvailable
                                               && (declared & SurfaceDecoration.PageField) != 0,
                SurfacePaintStage.Base => true,
                SurfacePaintStage.Dynamic => true,
                SurfacePaintStage.Chrome => (declared & SurfaceDecoration.Chrome) != 0,
                SurfacePaintStage.FrameEdge => SurfaceEdgeChannelRules.UsesFrameEdge(scope),
                _ => false,
            };
            if (keep) stages.Add(stage);
        }

        return new SurfaceDecorPlan(declared, stages, missing);
    }

    /// <summary>解析材质 <c>decor</c> 列（逗号/分号/竖线/空白分隔，大小写不敏感）。</summary>
    /// <param name="text">声明原文。</param>
    /// <param name="unknown">未识别词（非空 ⇒ 声明写错，调用方应记账）。</param>
    public static SurfaceDecoration Parse(string? text, out IReadOnlyList<string> unknown)
    {
        var errors = new List<string>();
        unknown = errors;
        if (string.IsNullOrWhiteSpace(text)) return SurfaceDecoration.None;

        var result = SurfaceDecoration.None;
        foreach (var raw in text!.Split(new[] { ',', ';', '|', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
        {
            switch (raw.Trim().ToLowerInvariant())
            {
                case "pagefield":
                case "page_field":
                    result |= SurfaceDecoration.PageField;
                    break;
                case "chrome":
                    result |= SurfaceDecoration.Chrome;
                    break;
                case "ring":
                    result |= SurfaceDecoration.Ring;
                    break;
                case "edgeband":
                case "edge_band":
                    result |= SurfaceDecoration.EdgeBand;
                    break;
                case "texture":
                    result |= SurfaceDecoration.Texture;
                    break;
                case "backdrop":
                    result |= SurfaceDecoration.Backdrop;
                    break;
                default:
                    errors.Add(raw);
                    break;
            }
        }

        return result;
    }
}
