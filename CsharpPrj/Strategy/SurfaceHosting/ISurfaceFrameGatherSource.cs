#nullable enable

using Modules.Gather;

namespace Strategy.SurfaceHosting;

/// <summary>
/// 窗口帧视图声明端口（声明单源 = 聚拢声明面 <c>gather-views.ushar</c>）：渲染器只消费声明，不在自身内联视图。
/// <para>不可用 ⇒ <see cref="View"/> 为 null；消费方须显式回退并可见化（禁静默内联）。</para>
/// <para>2026-11-09 重构：从 <c>Strategy.Refresh.Surface</c> 迁入独立的 SurfaceHosting 工程，
/// 使通用刷新框架零 Surface 依赖；载体仍只实现本端口，不写任何策略。</para>
/// </summary>
public interface ISurfaceFrameGatherSource
{
    /// <summary>窗口帧视图声明（未注入/装载失败 ⇒ null）。</summary>
    GatherViewSpec? View { get; }
}

/// <summary>
/// 端口接线状态（可选实现，诊断用）：把「组合根尚未注入端口」与「端口已注入但声明缺失」分开。
/// <para>缺声明属于必须修复的装配缺陷，不得与启动时序未就绪混为一谈（否则 0 帧合成的归因永远只有一个模糊原因码）。</para>
/// </summary>
public interface ISurfaceFrameSourceState
{
    /// <summary>组合根是否已完成端口注入（false ⇒ 声明面尚未接线，不是声明缺失）。</summary>
    bool SourcesInjected { get; }
}

/// <summary>
/// 帧视图声明的诊断事实（可选实现）：由宿主在装配期一次提供，Frame 侧据此发射
/// <c>surface-frame-view-warmed/unavailable</c>，不再让宿主各自拼日志。
/// <para>缺失该实现 ≠ 不可观测：Frame 仍按 <see cref="ISurfaceFrameGatherSource.View"/> 判可用性，
/// 只是路径/指纹渲染为 absent（禁伪造）。</para>
/// </summary>
public interface ISurfaceFrameViewFacts
{
    /// <summary>视图键（与声明面一致）。</summary>
    string ViewKey { get; }

    /// <summary>声明文件解析路径（不可用 ⇒ null）。</summary>
    string? SourcePath { get; }

    /// <summary>声明内容指纹（SHA256 小写 hex；不可用 ⇒ null）。</summary>
    string? Fingerprint { get; }

    /// <summary>装载诊断（成功或不可用时由宿主给出；未知 ⇒ null）。</summary>
    string? Diagnostic { get; }
}
