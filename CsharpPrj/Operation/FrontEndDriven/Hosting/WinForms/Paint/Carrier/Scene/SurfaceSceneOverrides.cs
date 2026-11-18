#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Carrier.Scene;

/// <summary>
/// 区域灰度开关（**试点用受控参数**）：只让指定卡走「原生玻璃/原生文字」，其余仍走已烘卡面。
/// <para>为什么要灰度：原生层会改变该卡像素（玻璃改为采样下层、文字改为层字形），
/// 一次性全量切换无法归因；按卡键试点才能算出「哪一类区域变好了/变坏了」。</para>
/// <para>参数全部来自环境变量，缺省即「不启用」（空集）⇒ 与既有行为逐像素一致。</para>
/// </summary>
internal sealed class SurfaceSceneOverrides
{
    private const int DefaultTintArgb = unchecked((int)0x40FFFFFF);
    private const float DefaultSigmaDip = 6f;
    private const int DefaultMaskThreshold = 128;

    private static readonly string[] Empty = Array.Empty<string>();

    private readonly int? _tintArgb;
    private readonly float? _sigmaDip;
    private readonly int? _threshold;

    private SurfaceSceneOverrides(
        IReadOnlyCollection<string> glassKeys, IReadOnlyCollection<string> textKeys,
        int? tintArgb, float? sigmaDip, int? threshold)
    {
        GlassKeys = glassKeys;
        TextKeys = textKeys;
        _tintArgb = tintArgb;
        _sigmaDip = sigmaDip;
        _threshold = threshold;
    }

    /// <summary>走「采样下层」玻璃的卡键。</summary>
    internal IReadOnlyCollection<string> GlassKeys { get; }

    /// <summary>走「控件文字入层」的卡键。</summary>
    internal IReadOnlyCollection<string> TextKeys { get; }

    /// <summary>是否启用任何灰度（false ⇒ 走既有的整卡面前向合成）。</summary>
    internal bool Any => GlassKeys.Count > 0 || TextKeys.Count > 0;

    /// <summary>
    /// 解析本卡的玻璃参数（**声明优先**：窗口级 <see cref="SurfaceGlassSpec"/> 的 tint/σ）。
    /// <para>环境变量只作试点覆盖；都没有则用内置缺省。声明为「不透明且无模糊」的规格
    /// 直接返回 false —— 否则整卡会被纯色盖住（那不是玻璃重合成，是遮盖）。</para>
    /// </summary>
    /// <param name="spec">窗口级玻璃规格（可空）。</param>
    /// <param name="tintArgb">生效着色。</param>
    /// <param name="sigmaDip">生效 σ（DIP）。</param>
    /// <param name="threshold">遮罩阈值。</param>
    internal bool TryGlass(
        SurfaceGlassSpec? spec, out int tintArgb, out float sigmaDip, out int threshold)
    {
        var declaredTint = spec?.TintArgb ?? DefaultTintArgb;
        var declaredSigma = spec is { SupportsBlur: true } ? spec.BlurSigma : 0f;
        var declaredAlpha = (declaredTint >>> 24) & 0xFF;

        tintArgb = _tintArgb ?? declaredTint;
        sigmaDip = _sigmaDip ?? declaredSigma;
        threshold = _threshold ?? DefaultMaskThreshold;

        // 没有任何显式覆盖、声明又是「不透明无模糊」⇒ 本卡不做玻璃重合成。
        if (_tintArgb is null && _sigmaDip is null && declaredAlpha == 0xFF && declaredSigma <= 0f)
        {
            return false;
        }

        return true;
    }

    /// <summary>当前进程的灰度设置（每次读取环境变量；未设置 ⇒ 空集）。</summary>
    internal static SurfaceSceneOverrides FromEnvironment()
    {
        var glass = ReadKeys("WF_SURFACE_SCENE_GLASS_KEYS");
        var text = ReadKeys("WF_SURFACE_SCENE_TEXT_KEYS");
        if (glass.Count == 0 && text.Count == 0)
        {
            return new SurfaceSceneOverrides(Empty, Empty, null, null, null);
        }

        return new SurfaceSceneOverrides(
            glass,
            text,
            ReadArgb("WF_SURFACE_SCENE_GLASS_TINT"),
            ReadFloat("WF_SURFACE_SCENE_GLASS_SIGMA"),
            ReadInt("WF_SURFACE_SCENE_GLASS_THRESHOLD"));
    }

    private static IReadOnlyCollection<string> ReadKeys(string name)
    {
        var raw = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(raw)) return Empty;

        var keys = new List<string>();
        foreach (var part in raw.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var key = part.Trim();
            if (key.Length > 0) keys.Add(key);
        }

        return keys.Count == 0 ? Empty : keys;
    }

    private static int? ReadArgb(string name)
    {
        var raw = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(raw)) return null;

        var trimmed = raw.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) trimmed = trimmed.Substring(2);
        return uint.TryParse(trimmed, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)
            ? unchecked((int)value)
            : null;
    }

    private static float? ReadFloat(string name)
    {
        var raw = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    private static int? ReadInt(string name)
    {
        var raw = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }
}
