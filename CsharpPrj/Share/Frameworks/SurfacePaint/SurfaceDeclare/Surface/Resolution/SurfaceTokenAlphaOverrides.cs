#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using UiBackend;

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// 令牌 alpha 设计值覆盖（**唯一实现**）：把 <c>&lt;token&gt;_alpha=0..255</c> 覆盖项换算成该令牌的
/// <c>#RRGGBBAA</c>（保留声明 RGB；声明缺失/非 hex ⇒ 跳过，不在缺少 RGB 的情况下造色）。
/// <para>为什么需要：设计值（透明度）应由 <c>GraphicsSettings.json</c> 声明式可调，而不是在代码里写死；
/// 声明令牌仍是缺省值，用户态只提供 alpha 分量。</para>
/// <para>多色标：令牌值可以是逗号分隔的多个色标（<c>card_fill_gradient</c> / <c>face_fill_gradient</c> /
/// <c>metal_body</c> 都是）。alpha 覆盖的语义是「**这个令牌**的 alpha」，因此必须逐色标改写；
/// 旧实现只认单色，遇到渐变整条跳过 ⇒ 用户调 <c>*_alpha</c> 对真正参与像素的渐变令牌无效
/// （卡面画的是 <c>card_fill_gradient</c>，而 <c>card_fill</c> 只服务 quiet 面）。</para>
/// <para>全有或全无：任一段解析失败即整条跳过，绝不半写（否则会产出「首端改了、末端没改」的半截渐变）。</para>
internal static class SurfaceTokenAlphaOverrides
{
    private const string AlphaSuffix = "_alpha";

    /// <summary>就地应用 alpha 覆盖。</summary>
    /// <param name="values">令牌表（声明 + 显式覆盖已并入；在原地被改写）。</param>
    /// <param name="overrides">用户态覆盖（键含 <c>&lt;token&gt;_alpha</c> 时生效）。</param>
    internal static void Apply(Dictionary<string, string> values, IReadOnlyDictionary<string, string> overrides)
    {
        foreach (var pair in overrides)
        {
            if (!pair.Key.EndsWith(AlphaSuffix, StringComparison.Ordinal)) continue;
            if (!int.TryParse(pair.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var alpha)
                || alpha is < 0 or > 255)
            {
                continue;
            }

            var token = pair.Key.Substring(0, pair.Key.Length - AlphaSuffix.Length);
            if (token.Length == 0 || !values.TryGetValue(token, out var raw) || string.IsNullOrWhiteSpace(raw)) continue;

            var stops = raw.Split(',');
            var rewritten = new string[stops.Length];
            var parsedAll = true;
            for (var i = 0; i < stops.Length; i++)
            {
                // 唯一颜色协议：字符串为 #RRGGBBAA，GDI ARGB 只存在于 SurfaceColor 解析后的整数中。
                // 先解析再替换 alpha，禁止手工按 ARGB 拼回字符串（曾导致 RGB 被覆盖、alpha 原样保留）。
                if (!SurfaceColor.TryParseHex(stops[i].Trim(), out var argb))
                {
                    parsedAll = false;
                    break;
                }

                var rgb = argb & 0x00FFFFFF;
                rewritten[i] = SurfaceColor.ToCssHex(unchecked((int)((uint)rgb | ((uint)alpha << 24))));
            }

            if (!parsedAll) continue;
            values[token] = string.Join(",", rewritten);
        }
    }
}
