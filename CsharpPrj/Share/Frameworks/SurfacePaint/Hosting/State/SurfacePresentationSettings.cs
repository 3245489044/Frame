#nullable enable

using Share.SurfacePaint.Engine;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 窗口级呈现设置（**不可变快照**）：引擎开关与质量档。
/// <para>此前这两项是 <see cref="SurfaceEngineFramePump"/> 上的进程级静态可写属性，多窗口只能共享一份；
/// 现在由宿主（Operation）按窗口持有并通过 <see cref="ISurfacePresentationSource"/> 注入。</para>
/// <para><see cref="FromLegacy"/> 只服务迁移期的默认值：未注入端口时行为与旧静态读逐位一致。</para>
/// </summary>
/// <param name="EngineEnabled">本窗口是否允许走引擎合成（false ⇒ 只用 CPU 后端）。</param>
/// <param name="EngineQuality">本窗口质量档（<c>full</c>/<c>balanced</c>/<c>minimal</c>；空 ⇒ balanced）。</param>
public sealed record SurfacePresentationSettings(
    bool EngineEnabled = true,
    string EngineQuality = "balanced")
{
    /// <summary>缺省设置（引擎开、balanced）。</summary>
    public static readonly SurfacePresentationSettings Default = new();

    /// <summary>归一化质量串（空/空白 ⇒ <c>balanced</c>）。</summary>
    public string NormalizedQuality
        => string.IsNullOrWhiteSpace(EngineQuality) ? "balanced" : EngineQuality.Trim();

    /// <summary>从旧静态开关读取一次（迁移期默认；新代码应显式构造）。</summary>
    public static SurfacePresentationSettings FromLegacy()
        => new(SurfaceEngineFramePump.Enabled, SurfaceEngineFramePump.Quality);
}

/// <summary>
/// 窗口级呈现设置源（**只读端口**）：宿主实现（每窗口一个实例），绘制侧只读当前快照。
/// <para>未注入 ⇒ 调用方回落到 <see cref="SurfacePresentationSettings.FromLegacy"/>，
/// 因此迁移期未接线的窗口行为不变。</para>
/// </summary>
public interface ISurfacePresentationSource
{
    /// <summary>当前窗口的呈现设置（应为不可变快照；换值即换实例）。</summary>
    SurfacePresentationSettings Current { get; }
}
