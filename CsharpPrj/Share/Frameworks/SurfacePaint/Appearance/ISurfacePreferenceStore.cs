#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using UiBackend;

namespace Share.SurfacePaint.Appearance;

/// <summary>
/// 用户态画质覆盖（载体无关形态）。
/// <para>存储形状（<c>surface</c> 优先、旧 <c>panels</c> 兜底）留在载体侧；框架只拿「已解析的覆盖值」。</para>
/// </summary>
/// <param name="EngineEnabled">引擎帧开关（null ⇒ 未设置）。</param>
/// <param name="EngineQuality">引擎质量档（null ⇒ 未设置）。</param>
/// <param name="Tier">画质上限（null ⇒ 未设置）。</param>
/// <param name="AmbientEnabled">页面场装饰开关。</param>
/// <param name="RadialAlpha">径向光强度覆盖。</param>
/// <param name="EdgeWidth">边缘光宽度覆盖。</param>
/// <param name="PointerEnabled">鼠标光源开关。</param>
public readonly record struct SurfaceQualityOverrides(
    bool? EngineEnabled,
    string? EngineQuality,
    GlassTier? Tier,
    bool? AmbientEnabled,
    float? RadialAlpha,
    float? EdgeWidth,
    bool? PointerEnabled)
{
    /// <summary>用户选择的壁纸 id（null ⇒ 未设置，走 Profile 声明值；<c>off</c> ⇒ 显式关闭）。</summary>
    public string? WallpaperId { get; init; }

    /// <summary>材质令牌 alpha 设计值（0..255；null ⇒ 跟随声明）。令牌 <c>face_fill</c>。</summary>
    public int? FaceFillAlpha { get; init; }

    /// <summary>材质令牌 alpha 设计值（0..255；null ⇒ 跟随声明）。令牌 <c>control_fill</c>。</summary>
    public int? ControlFillAlpha { get; init; }

    /// <summary>材质令牌 alpha 设计值（0..255；null ⇒ 跟随声明）。令牌 <c>card_fill</c>。</summary>
    public int? CardFillAlpha { get; init; }

    /// <summary>无覆盖（全部走声明缺省）。</summary>
    public static readonly SurfaceQualityOverrides Empty = new(null, null, null, null, null, null, null);

    /// <summary>
    /// 参与解析的令牌形态（覆盖项的唯一投影）：两载体与缓存键都经选择源读到同一份。
    /// <para>alpha 覆盖以 <c>&lt;token&gt;_alpha</c> 形式发布，由 <see cref="SurfaceResolver"/> 在令牌解析处
    /// 换算成 <c>#AARRGGBB</c>（保留声明 RGB；缺声明令牌 ⇒ 跳过，不在无 RGB 的情况下造色）。</para>
    /// </summary>
    public IReadOnlyDictionary<string, string> ToTokenOverrides()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (AmbientEnabled is { } ambient) map["ambient_enabled"] = ambient ? "1" : "0";
        if (RadialAlpha is { } radial)
            map["ambient_radial_alpha"] = radial.ToString("R", CultureInfo.InvariantCulture);
        if (EdgeWidth is { } edge)
            map["ambient_edge_width"] = edge.ToString("R", CultureInfo.InvariantCulture);
        if (WallpaperId is { } wallpaper) map["page_wallpaper"] = wallpaper;
        if (FaceFillAlpha is { } faceFillAlpha) map["face_fill_alpha"] = faceFillAlpha.ToString(CultureInfo.InvariantCulture);
        if (ControlFillAlpha is { } controlFillAlpha) map["control_fill_alpha"] = controlFillAlpha.ToString(CultureInfo.InvariantCulture);
        if (CardFillAlpha is { } cardFillAlpha) map["card_fill_alpha"] = cardFillAlpha.ToString(CultureInfo.InvariantCulture);
        return map;
    }
}

/// <summary>
/// 表面档偏好存储（端口；实现留在载体侧，存储形状不进框架）。
/// <para>读：启动装配读已提交档，运行期换档读请求档；写：只有一次原子切换成功后才提交。</para>
/// </summary>
public interface ISurfacePreferenceStore
{
    /// <summary>已提交档（启动装配的唯一依据；未提交 ⇒ null）。</summary>
    string? CommittedProfile();

    /// <summary>用户请求档（草稿优先；未改过 ⇒ 回落已提交档）。</summary>
    string? RequestedProfile();

    /// <summary>读取用户态覆盖项（无记录 ⇒ <see cref="SurfaceQualityOverrides.Empty"/>）。</summary>
    SurfaceQualityOverrides LoadOverrides();

    /// <summary>提交档选择（只在切档事务成功后调用一次）。</summary>
    /// <param name="profile">生效档名。</param>
    /// <param name="fingerprint">选择当时的表面声明指纹（诊断关联）。</param>
    void CommitSelection(string profile, string fingerprint);

    /// <summary>
    /// 用户选择的壁纸 id（<c>surface.values.wallpaper</c>）：null ⇒ 未设置（走 Profile 声明值）；
    /// <c>off/none/-/0</c> ⇒ 显式关闭；<c>auto</c> ⇒ 按主题提示选图。
    /// </summary>
    string? WallpaperId();

    /// <summary>提交壁纸选择（null/空 ⇒ 清除用户值，回到 Profile 声明值；不触发重装配）。</summary>
    /// <param name="id">壁纸 id / auto / off / null。</param>
    void CommitWallpaper(string? id);
}