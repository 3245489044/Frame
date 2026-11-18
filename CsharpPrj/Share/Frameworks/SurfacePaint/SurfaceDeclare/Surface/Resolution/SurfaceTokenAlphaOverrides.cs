#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// 令牌 alpha 设计值覆盖（**唯一实现**）：把 <c>&lt;token&gt;_alpha=0..255</c> 覆盖项换算成该令牌的
/// <c>#AARRGGBB</c>（保留声明 RGB；声明缺失/非 hex ⇒ 跳过，不在缺少 RGB 的情况下造色）。
/// <para>为什么需要：设计值（透明度）应由 <c>GraphicsSettings.json</c> 声明式可调，而不是在代码里写死；
/// 声明令牌仍是缺省值，用户态只提供 alpha 分量。</para>
/// </summary>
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

            var hex = raw.Trim().TrimStart('#');
            if (hex.Length is not (6 or 8)) continue;
            var hexOnly = true;
            foreach (var c in hex)
            {
                if (!Uri.IsHexDigit(c)) { hexOnly = false; break; }
            }

            if (!hexOnly) continue;

            var rgb = hex.Length == 8 ? hex.Substring(2) : hex;
            values[token] = "#" + alpha.ToString("X2", CultureInfo.InvariantCulture) + rgb.ToUpperInvariant();
        }
    }
}
