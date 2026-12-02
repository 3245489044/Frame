#nullable enable

using System;
using System.Collections.Generic;

namespace Share.SurfacePaint.Ambient;

/// <summary>
/// 壁纸选择的**唯一解析入口**：声明令牌 → 生效 id → 目录项。
/// <para>过去 Profile 值 / 令牌 / 用户覆盖 / auto 文件名推断四方各自决策；现在「生效令牌表」是唯一来源
/// （用户覆盖由 SurfacePlanBuilder 投影进令牌，Profile 回退已删），本类只把该来源接到
/// <see cref="SurfaceWallpaperRuntime.Resolve"/>。</para>
/// <para>构建期已校验令牌值存在对应壁纸文件（Invoke-UiConfigGeneration），运行期不再需要猜测 typo。</para>
/// </summary>
public static class SurfaceWallpaperSelection
{
    /// <summary>壁纸声明令牌键（唯一定义；消费方不再各自写字面量）。</summary>
    public const string TokenKey = "page_wallpaper";

    /// <summary>取生效令牌表中的声明 id（空 ⇒ 未声明；不做 Profile/文件名兜底）。</summary>
    public static string ResolveDeclaredId(IReadOnlyDictionary<string, string>? tokens)
    {
        if (tokens is null || !tokens.TryGetValue(TokenKey, out var value) || string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        return value.Trim();
    }

    /// <summary>单入口解析：声明 id → 目录项（<c>off</c>/空 ⇒ null，走程序化渐变）。</summary>
    public static SurfaceWallpaperSpec? Resolve(IReadOnlyDictionary<string, string>? tokens, string? uiSkin)
    {
        var declared = ResolveDeclaredId(tokens);
        return string.IsNullOrEmpty(declared) ? null : SurfaceWallpaperRuntime.Resolve(declared, uiSkin);
    }
}
