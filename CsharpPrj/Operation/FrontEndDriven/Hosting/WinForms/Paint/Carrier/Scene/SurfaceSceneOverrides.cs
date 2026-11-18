#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Carrier.Scene;

/// <summary>
/// 场景叠加参数（**只覆盖参数，不覆盖判据**）：玻璃走不走 Underlay 由帧快照的 <c>SurfaceCardFace.Glass</c> 决定，
/// 本类只提供 tint/σ/阈值的试点覆盖与「文字入层」的灰度键。
/// <para>为什么不再有 <c>WF_SURFACE_SCENE_GLASS_KEYS</c>：玻璃归属已是合成器写出的单源事实，
/// 再用环境变量挑卡就是第二判据（同一条事实两处决定，必然漂移）。</para>
/// <para>参数全部来自环境变量，缺省即「声明优先」。</para>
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
        IReadOnlyCollection<string> textKeys,
        int? tintArgb, float? sigmaDip, int? threshold)
    {
        TextKeys = textKeys;
        _tintArgb = tintArgb;
        _sigmaDip = sigmaDip;
        _threshold = threshold;
    }

    /// <summary>走「控件文字入层」的卡键（灰度）。</summary>
    internal IReadOnlyCollection<string> TextKeys { get; }

    /// <summary>是否启用任何灰度（false ⇒ 不做文字入层）。</summary>
    internal bool Any => TextKeys.Count > 0;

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
        var text = ReadKeys("WF_SURFACE_SCENE_TEXT_KEYS");
        if (text.Count == 0)
        {
            return new SurfaceSceneOverrides(Empty, null, null, null);
        }

        return new SurfaceSceneOverrides(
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
