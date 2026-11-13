#nullable enable

using System;

namespace MathematicalAlgorithms.Atmosphere;

/// <summary>
/// 全局 1D 距离雾 LUT（256 × f32 = 1 KB）。
///
/// <para><b>唯一的解析式镜像</b>：<c>f(d) = 1 − exp(−max(d − start, 0)·density)</c>，
/// 与 HLSL <c>AtmosphereExtinction</c> 同形。LUT 只是它的分段线性采样；
/// 判据 1 用 <see cref="Analytic"/> 逐值对拍，禁止两端各写一套公式。</para>
///
/// <para><b>采样域 = [start, far]</b>（不是 [0, far]）：<c>d ≤ start</c> 段解析值恒为 0，
/// 把 256 个采样点全花在有雾区间。若从 0 起采样，折点 start 会落在区间内部，
/// 该区间误差上界从 <c>(Δd)²·ρ²/8</c> 抬到 <c>ρ·Δd/4</c>（本项目参数下 ≈3.9e-3，恰好顶到 1 LSB）。</para>
///
/// <para>参数不变时重复 <see cref="Build"/> 结果逐位一致（无状态漂移）。</para>
/// </summary>
public sealed class FogLut
{
    /// <summary>采样点数（256 → 1 KB）。</summary>
    public const int SampleCount = 256;

    /// <summary>LUT 字节数：256 × float = 1024 B。</summary>
    public const int Bytes = SampleCount * sizeof(float);

    private readonly float[] _values = new float[SampleCount];
    private bool _active;
    private float _startCm;
    private float _density;
    private float _farCm;

    /// <summary>按 (起点, 密度, 远平面) 构建 LUT；<paramref name="farCm"/> 至少为 1 cm。</summary>
    public FogLut(float startCm, float density, float farCm) => Build(startCm, density, farCm);

    /// <summary>LUT 采样值（只读；上传常量缓冲/SRV 时直接取用）。</summary>
    public ReadOnlySpan<float> Values => _values;

    /// <summary>是否为「有雾」状态（密度 &gt; 0 且 start &lt; far）；否则全零、查询恒 0。</summary>
    public bool IsActive => _active;

    public float StartCm => _startCm;

    public float Density => _density;

    public float FarCm => _farCm;

    /// <summary>
    /// 重建 LUT。参数三元组是重建的唯一依据（Engine 侧缓存据此判「参数不变不重建」）。
    /// <para>退化参数（密度 ≤ 0、start ≥ far、start 非有限）视为显式「无大气」：全零，不保留旧值。</para>
    /// </summary>
    public void Build(float startCm, float density, float farCm)
    {
        _startCm = startCm;
        _density = density;
        _farCm = MathF.Max(farCm, 1f);
        _active = float.IsFinite(startCm) && density > 0f && startCm < _farCm;

        if (!_active)
        {
            Array.Clear(_values);
            return;
        }

        var step = (_farCm - _startCm) / (SampleCount - 1);
        for (var i = 0; i < SampleCount; i++)
            _values[i] = AnalyticAt(_startCm + i * step, _startCm, _density);
    }

    /// <summary>
    /// 采样：<c>d ≤ start</c> 恒 0；<c>d ≥ far</c> 取末采样点；域内线性插值。
    /// <para>LUT 坐标 = <c>(d − start)/(far − start)</c>，该式是 GPU 侧的唯一映射（写入接线需求）。</para>
    /// </summary>
    public float Sample(float distanceCm)
    {
        if (!_active || distanceCm <= _startCm)
            return 0f;

        var position = (distanceCm - _startCm) * (SampleCount - 1) / (_farCm - _startCm);
        var index = (int)position;
        if (index >= SampleCount - 1)
            return _values[SampleCount - 1];

        var fraction = position - index;
        return _values[index] + (_values[index + 1] - _values[index]) * fraction;
    }

    /// <summary>解析值（本 LUT 的连续原型；未就绪时的降级出口也走这里）。</summary>
    public float Analytic(float distanceCm) => AnalyticAt(distanceCm, _startCm, _density);

    /// <summary>解析式本身（唯一实现）：<c>1 − exp(−max(d − start, 0)·density)</c>。</summary>
    public static float AnalyticAt(float distanceCm, float startCm, float density)
        => 1f - MathF.Exp(-MathF.Max(distanceCm - startCm, 0f) * density);
}
