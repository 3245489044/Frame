#nullable enable

using System;
using Card.Surface.Contract;
using Card.Surface.Contract.Scene;
using MathematicalAlgorithms.Lighting;
using Share.SurfacePaint.Carrier;
using Share.SurfacePaint.Hosting.Backdrop;
using UiBackend;

namespace Share.SurfacePaint.Blur;

/// <summary>
/// 一次模糊算路的全部输入（**载体已解析**）：σ 由 <see cref="SurfaceBlurSigma.ResolveDip"/> 定口径，
/// 本服务只做预算钳制、像素换算、配方与缓存，不再读材质/规格。
/// <para><see cref="SurfaceBackdropSample.Pixels"/> 是 <see cref="Region"/> 的取样裁片（背板场按矩形取样），
/// 服务不重拍父级、不跨区域拼接。</para>
/// </summary>
/// <param name="MaterialId">材质身份（进缓存键；不含控件身份，同材质同区域跨控件收敛）。</param>
/// <param name="SigmaDip">已解析的模糊 σ（DIP）。</param>
/// <param name="Read">σ 的读取口径（交付结论 / 声明值）。</param>
/// <param name="Window">窗口作用域键（多窗口/DPI/尺寸/几何修订）。</param>
/// <param name="Region">模糊区域（窗口本地 DIP）。</param>
/// <param name="Backdrop">该区域的背板样本（像素为空 ⇒ 显式不可用）。</param>
/// <param name="Budget">帧预算（σ 上限 / 像素上限 / 重算间隔 / 回读上限）。</param>
public readonly record struct SurfaceBlurRequest(
    string MaterialId,
    float SigmaDip,
    SurfaceBlurSigmaRead Read,
    WindowSurfaceKey Window,
    SurfaceRectDip Region,
    SurfaceBackdropSample Backdrop,
    SurfaceFrameBudget Budget);

/// <summary>
/// 模糊计划（**预算 → 成本**的唯一结论）：σ 已钳制、配方已定、缓存键已规范化。
/// <para>降级只改 <see cref="DownsampleDivisor"/> / <see cref="TapCount"/>（算力），
/// <see cref="EffectiveSigmaDip"/> 只受 <c>budget.MaxBlurSigma</c> 钳制（原因码 <c>blur-clamped</c>）。</para>
/// </summary>
/// <param name="EffectiveSigmaDip">生效 σ（DIP，已按预算钳制）。</param>
/// <param name="EffectiveSigmaPixels">生效 σ（窗口像素；= DIP × DPI/96）。</param>
/// <param name="DownsampleDivisor">降采样倍率（2/4/8）。</param>
/// <param name="TapCount">单趟高斯 tap 数（3/5/9）。</param>
/// <param name="StepTexels">采样步长（降采样后 texel）。</param>
/// <param name="MinIntervalMs">重算最小间隔（毫秒；≤0 = 不节流）。</param>
/// <param name="CacheKey">规范化缓存键（跨控件收敛；同键共享一次模糊）。</param>
/// <param name="Reason">计划原因码（<c>blur-planned</c> / <c>blur-clamped</c> / <c>blur-disabled</c>）。</param>
public readonly record struct SurfaceBlurPlan(
    float EffectiveSigmaDip,
    float EffectiveSigmaPixels,
    int DownsampleDivisor,
    int TapCount,
    float StepTexels,
    int MinIntervalMs,
    string CacheKey,
    string Reason);

/// <summary>
/// 模糊服务（L3）：预算 → 配方 → 跨控件缓存。载体只拿 <see cref="SurfaceRasterFrame"/> 或令牌，不自己重算 σ。
/// </summary>
public interface ISurfaceBlurService
{
    /// <summary>纯计算计划（不查缓存、不产像素）。</summary>
    /// <param name="request">模糊请求。</param>
    SurfaceBlurPlan Plan(in SurfaceBlurRequest request);

    /// <summary>
    /// 取（或算）本请求的模糊结果；同缓存键复用同一次计算。
    /// </summary>
    /// <param name="request">模糊请求。</param>
    /// <param name="plan">先前由 <see cref="Plan"/> 得到的计划（过期 ⇒ 显式失败）。</param>
    /// <param name="result">成功时的模糊光栅帧。</param>
    /// <param name="reason">结果原因码（<c>blur-computed</c> / <c>blur-cached</c> / <c>blur-throttled</c> 或失败码）。</param>
    bool TryBlur(in SurfaceBlurRequest request, in SurfaceBlurPlan plan,
        out SurfaceRasterFrame result, out string reason);
}
