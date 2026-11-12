#nullable enable

namespace UiBackend;

/// <summary>帧质量档（决定像素上限 / 模糊半径 / 回读节流）。</summary>
public enum SurfaceFrameQuality
{
    /// <summary>最小档（只保底）。</summary>
    Minimal = 0,

    /// <summary>平衡档（默认）。</summary>
    Balanced = 1,

    /// <summary>全量档。</summary>
    Full = 2,
}

/// <summary>
/// 帧预算（**质量档 → 能力上限**的唯一映射）：四个上限各自有唯一消费点与降级行为。
/// <para>缺省 = <see cref="Default"/>（balanced）；预算不足时选层降级由 <see cref="SurfaceGlassSpec.Clamp"/> 单一裁决。</para>
/// <para>消费点（缺一即「声明了没人读」）：</para>
/// <list type="bullet">
/// <item><see cref="MaxBlurSigma"/> → 选层钳制（<see cref="SurfaceGlassSpec.Clamp"/>）与引擎模糊配方（<c>SurfaceBlurRecipe.From</c>）。</item>
/// <item><see cref="MaxPixels"/> → 引擎模糊配方（超限抬高降采样倍率、减少 tap）。</item>
/// <item><see cref="IntervalMs"/> → 模糊重算最小间隔（版本未变/间隔未到的重算被跳过）。</item>
/// <item><see cref="MaxReadbackLatencyMs"/> → 回读超限降档（配方降一档，GPU/CPU 同时下降）。</item>
/// </list>
/// </summary>
/// <param name="Quality">质量档（决定 <see cref="MaxTier"/> 上限与引擎模糊配方的基准档）。</param>
/// <param name="MaxPixels">单帧像素上限（宽×高）；超限 ⇒ 引擎按比例提高降采样倍率。≤0 视为不限。</param>
/// <param name="MaxBlurSigma">模糊直径上限（DIP）；超限 ⇒ 选层把 <see cref="SurfaceGlassSpec.BlurSigma"/> 钳到本值。</param>
/// <param name="IntervalMs">模糊重算最小间隔（毫秒）；引擎在这个窗口内复用上一代模糊结果。≤0 视为不节流。</param>
/// <param name="MaxReadbackLatencyMs">回读延迟上限（毫秒）；连续超限 ⇒ 模糊配方降档（先降视觉再降算力）。≤0 视为不限。</param>
public sealed record SurfaceFrameBudget(
    SurfaceFrameQuality Quality,
    int MaxPixels,
    float MaxBlurSigma,
    int IntervalMs,
    int MaxReadbackLatencyMs)
{
    /// <summary>平衡档缺省预算。</summary>
    public static readonly SurfaceFrameBudget Default = new(
        SurfaceFrameQuality.Balanced, 3840 * 2160, 18f, 1000, 40);

    /// <summary>
    /// 质量档声明串 → 帧质量档（<c>minimal/balanced/full</c>；未声明/非法 ⇒ balanced）。
    /// <para>装配入口与帧泵共用这一份解析：禁各写一套默认值。</para>
    /// </summary>
    /// <param name="text">声明或用户设置里的质量串。</param>
    public static SurfaceFrameQuality ParseQuality(string? text)
        => text?.Trim().ToLowerInvariant() switch
        {
            "minimal" => SurfaceFrameQuality.Minimal,
            "full" => SurfaceFrameQuality.Full,
            _ => SurfaceFrameQuality.Balanced,
        };

    /// <summary>质量档 → 帧预算（**唯一映射**：质量档不是代码分支，而是预算表）。</summary>
    /// <param name="quality">质量档。</param>
    public static SurfaceFrameBudget FromQuality(SurfaceFrameQuality quality)
        => quality switch
        {
            SurfaceFrameQuality.Minimal => new(SurfaceFrameQuality.Minimal, 1280 * 720, 8f, 2000, 60),
            SurfaceFrameQuality.Full => new(SurfaceFrameQuality.Full, 5120 * 2880, 32f, 250, 20),
            _ => Default,
        };

    /// <summary>该预算可达的玻璃上限。</summary>
    public GlassTier MaxTier => Quality switch
    {
        SurfaceFrameQuality.Minimal => GlassTier.T0,
        SurfaceFrameQuality.Balanced => GlassTier.T2,
        SurfaceFrameQuality.Full => GlassTier.T4,
        _ => GlassTier.T0,
    };
}
