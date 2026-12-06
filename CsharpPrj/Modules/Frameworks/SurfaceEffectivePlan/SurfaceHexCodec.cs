using System;
using System.Globalization;

namespace Modules.Frameworks.SurfaceEffectivePlan;

/// <summary>CSS RGBA 与 Card ARGB 的唯一显式边界编解码器。</summary>
public static class SurfaceHexCodec
{
    public static bool TryParse(string? text, SurfaceHexDialect dialect, out ArgbColor color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        text = text.Trim();
        if (text.Length == 0 || text[0] != '#')
        {
            return false;
        }

        var hex = text.AsSpan(1);
        if (!IsHex(hex))
        {
            return false;
        }

        if (hex.Length == 6)
        {
            if (!TryReadByte(hex[..2], out var red)
                || !TryReadByte(hex.Slice(2, 2), out var green)
                || !TryReadByte(hex.Slice(4, 2), out var blue))
            {
                return false;
            }

            color = ArgbColor.FromArgb(255, red, green, blue);
            return true;
        }

        if (hex.Length != 8 || dialect is SurfaceHexDialect.Unspecified)
        {
            return false;
        }

        if (!TryReadByte(hex[..2], out var first)
            || !TryReadByte(hex.Slice(2, 2), out var second)
            || !TryReadByte(hex.Slice(4, 2), out var third)
            || !TryReadByte(hex.Slice(6, 2), out var fourth))
        {
            return false;
        }

        color = dialect == SurfaceHexDialect.CssRgba
            ? ArgbColor.FromArgb(fourth, first, second, third)
            : ArgbColor.FromArgb(first, second, third, fourth);
        return true;
    }

    public static ArgbColor Parse(string? text, SurfaceHexDialect dialect)
    {
        if (TryParse(text, dialect, out var color))
        {
            return color;
        }

        throw new FormatException($"无法按 {dialect} 方言解析十六进制颜色：{text ?? "<null>"}");
    }

    public static bool TryParseCss(string? text, out ArgbColor color)
        => TryParse(text, SurfaceHexDialect.CssRgba, out color);

    public static bool TryParseCard(string? text, out ArgbColor color)
        => TryParse(text, SurfaceHexDialect.CardArgb, out color);

    private static bool IsHex(ReadOnlySpan<char> text)
    {
        foreach (var character in text)
        {
            if (!Uri.IsHexDigit(character))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryReadByte(ReadOnlySpan<char> text, out byte value)
        => byte.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
}
