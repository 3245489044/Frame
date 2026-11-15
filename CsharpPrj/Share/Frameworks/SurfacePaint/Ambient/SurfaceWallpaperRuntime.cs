#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using Share.SurfacePaint.Appearance;

namespace Share.SurfacePaint.Ambient;

/// <summary>
/// 壁纸运行时（**唯一切换入口**）：目录 + 用户选择 + 场景失效。
/// <para>本类只改「用户选择」与「壁纸目录」，不碰光框架：页场缓存键不含光签名，玻璃/背板仍按既有光链运行。</para>
/// <para>持久化经 <see cref="ISurfacePreferenceStore.WallpaperId"/> / <see cref="ISurfacePreferenceStore.CommitWallpaper"/>；
/// 未注入存储 ⇒ 明确失败，不静默假装生效。</para>
/// </summary>
public static class SurfaceWallpaperRuntime
{
    /// <summary><c>auto</c>：按当前档 <c>ui_skin</c> 选 `ThemeHint` 匹配的图（dark ⇒ 深色，其余 ⇒ 浅色）。</summary>
    public const string AutoId = "auto";

    private static readonly string[] DisabledIds = { "off", "none", "-", "0" };
    private static readonly object Gate = new();
    private static string? _currentId;
    private static RectangleF? _worldBounds;

    /// <summary>壁纸切换成功（参数 = 生效 id；null = 关闭/回退程序化渐变）。</summary>
    public static event Action<string?>? Changed;

    /// <summary>最近一次装配实际选中的壁纸 id（null = 未启用）。</summary>
    public static string? CurrentId
    {
        get
        {
            lock (Gate)
            {
                return _currentId;
            }
        }
    }

    /// <summary>
    /// 世界坐标窗口（屏幕 DIP）。
    /// <para>null ⇒ 每窗口各自 cover（单窗口正确）；由宿主注入虚拟屏幕矩形后，多窗口/多显示器共享同一张图的不同切片。</para>
    /// </summary>
    public static RectangleF? WorldBounds
    {
        get
        {
            lock (Gate)
            {
                return _worldBounds;
            }
        }
    }

    /// <summary>注入壁纸目录（宿主组合根调用；幂等）。</summary>
    /// <param name="directory">目录绝对路径（null/空 ⇒ 关闭壁纸）。</param>
    public static void ConfigureDirectory(string? directory) => SurfaceWallpaperCatalog.Configure(directory);

    /// <summary>注入世界坐标窗口（屏幕 DIP；null ⇒ 每窗口各自 cover）。</summary>
    /// <param name="boundsDip">虚拟屏幕矩形（DIP）。</param>
    public static void ConfigureWorldBounds(RectangleF? boundsDip)
    {
        lock (Gate)
        {
            _worldBounds = boundsDip;
        }
    }

    /// <summary>目录项（同 <see cref="SurfaceWallpaperCatalog.List"/>）。</summary>
    public static IReadOnlyList<SurfaceWallpaperSpec> List() => SurfaceWallpaperCatalog.List();

    /// <summary>
    /// 令牌 id → 目录项：空 ⇒ null（不启用）；<c>off/none/-/0</c> ⇒ null；<c>auto</c> ⇒ 按主题提示选。
    /// </summary>
    /// <param name="id">令牌值。</param>
    /// <param name="uiSkin">当前档的 <c>ui_skin</c>（auto 用）。</param>
    public static SurfaceWallpaperSpec? Resolve(string? id, string? uiSkin)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var key = id.Trim();
        if (IsDisabled(key)) return null;
        if (string.Equals(key, AutoId, StringComparison.OrdinalIgnoreCase)) return SurfaceWallpaperCatalog.Auto(uiSkin);
        return SurfaceWallpaperCatalog.Find(key);
    }

    /// <summary>
    /// 切换壁纸：校验 → 持久化用户值 → 重装配（Scene 失效）→ 通知。
    /// <para>返回值只表示「已受理/已生效」；像素由下一次页场绘制产出。</para>
    /// <para>空值 = 清除用户值（回到 Profile 声明）；显式关闭用 <c>off</c>。</para>
    /// </summary>
    /// <param name="id">壁纸 id / auto / off / 空。</param>
    /// <param name="reason">失败原因码（ok / wallpaper-missing / preferences-absent / not-installed / apply-failed）。</param>
    public static bool Apply(string? id, out string reason)
    {
        var normalized = string.IsNullOrWhiteSpace(id) ? string.Empty : id!.Trim();
        if (normalized.Length > 0
            && !IsDisabled(normalized)
            && !string.Equals(normalized, AutoId, StringComparison.OrdinalIgnoreCase)
            && SurfaceWallpaperCatalog.Find(normalized) is null)
        {
            reason = "wallpaper-missing";
            SurfaceAmbientLog.RecordWallpaper("apply-failed", normalized, reason);
            return false;
        }

        var preferences = SurfaceAppearancePorts.Preferences;
        if (preferences is null)
        {
            reason = "preferences-absent";
            return false;
        }

        preferences.CommitWallpaper(normalized.Length == 0 ? null : normalized);

        if (!SurfaceAppearanceSwitch.IsInstalled)
        {
            // 选择已持久化，下一次装配生效（不假装像素已换）。
            reason = "not-installed";
            RaiseChanged(normalized);
            return true;
        }

        var result = SurfaceAppearanceSwitch.ReapplyRequested();
        if (!result.Applied)
        {
            reason = result.Status.ToString();
            SurfaceAmbientLog.RecordWallpaper("apply-failed", normalized, reason);
            return false;
        }

        reason = "ok";
        SurfaceAmbientLog.RecordWallpaper("applied", normalized, SurfaceWallpaperCatalog.Directory);
        RaiseChanged(normalized);
        return true;
    }

    /// <summary>装配期回填：当前实际生效的壁纸（null = 未启用）。</summary>
    /// <param name="spec">解析出的目录项。</param>
    internal static void Accept(SurfaceWallpaperSpec? spec)
    {
        lock (Gate)
        {
            _currentId = spec?.Id;
        }
    }

    private static bool IsDisabled(string id)
    {
        foreach (var disabled in DisabledIds)
        {
            if (string.Equals(id, disabled, StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }

    private static void RaiseChanged(string? id)
    {
        var handlers = Changed;
        if (handlers is null) return;
        foreach (var handler in handlers.GetInvocationList())
        {
            try
            {
                ((Action<string?>)handler)(id);
            }
            catch (Exception ex)
            {
                SurfaceAmbientLog.RecordWallpaper("apply-failed", id ?? string.Empty, ex.GetType().Name);
            }
        }
    }
}