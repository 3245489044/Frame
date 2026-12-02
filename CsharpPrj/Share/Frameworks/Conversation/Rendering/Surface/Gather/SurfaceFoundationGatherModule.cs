#nullable enable

using System;
using System.Threading.Tasks;
using Modules.Gather;
using Share.Conversation.Rendering.Surface.Contract;
using UiBackend;

namespace Share.Conversation.Rendering.Surface.Gather;

/// <summary>
/// 一次宿主事实快照的三个切片（**同一轮只读一次**）。
/// <para>三域（composition / backdrop / frame-budget）原本各自读一次全局快照：三次加锁、三次分配，
/// 且可能拿到「换肤前 Composition + 换肤后 Budget」这种现实中不存在的组合。</para>
/// </summary>
/// <param name="Composition">宿主合成能力。</param>
/// <param name="Backdrop">背后内容源。</param>
/// <param name="Budget">帧预算。</param>
public sealed record SurfaceFoundationFacts(
    SurfaceCompositionCapability Composition,
    SurfaceBackdropFrame Backdrop,
    SurfaceFrameBudget Budget);

/// <summary>
/// 基础通用框架的取数源（宿主注入；缺省 = 显式不可用，不伪造能力）。
/// <para>宿主只声明「事实从哪来」，模块只做 location → 实现的闭合。</para>
/// <para><see cref="Facts"/> 非空时三域共用一次快照读取；为空时退回三个独立取数源（既有调用方语义不变）。</para>
/// </summary>
/// <param name="Composition">宿主合成能力。</param>
/// <param name="Backdrop">背后内容源。</param>
/// <param name="Budget">帧预算。</param>
/// <param name="Light">光帧（null = 引擎不可用）。</param>
/// <param name="LightUnavailableReason">光不可用原因码。</param>
/// <param name="LightRead">光读取（三态：帧 / 显式不可用 / 失败）。</param>
/// <param name="Facts">三域的同一份快照读取（null ⇒ 使用上面三个独立取数源）。</param>
public sealed record SurfaceFoundationSources(
    Func<SurfaceCompositionCapability> Composition,
    Func<SurfaceBackdropFrame> Backdrop,
    Func<SurfaceFrameBudget> Budget,
    Func<SurfaceLightFrame?> Light,
    string LightUnavailableReason = "engine-frame-unavailable",
    Func<SurfaceLightRead>? LightRead = null,
    Func<SurfaceFoundationFacts>? Facts = null)
{
    /// <summary>缺省源：能力/背景显式不可用，光=None（引擎未接）。</summary>
    public static readonly SurfaceFoundationSources Unavailable = new(
        static () => SurfaceCompositionCapability.Unavailable,
        static () => SurfaceBackdropFrame.Unavailable,
        static () => SurfaceFrameBudget.Default,
        static () => null);
}

/// <summary>
/// 表面基础框架聚拢模块（**唯一 producer 点**）：surface-composition / surface-backdrop /
/// surface-light / surface-frame-budget。
/// <para><c>surface-glass</c> 已删除：它原本以 <c>declared:null, look:null</c> 调选层，任何配置下都恒为
/// <c>glass-undeclared</c>（结构性死路），且全仓无消费点。玻璃结论的唯一来源 = 帧事实
/// <see cref="SurfaceRenderFacts.Glass"/>。</para>
/// <para>纪律：永不返回 null（null 会被聚拢视为失败）；不可用一律返回显式载荷 + 原因码。</para>
/// <para>本模块只产不用：消费由载体阶段（所有权表）决定。</para>
/// </summary>
public sealed class SurfaceFoundationGatherModule : IGatherModule, IGatherRoundAware
{
    private const string FactsRoundKey = "surface-foundation:facts";

    private readonly GatherViewSpec _view;
    private readonly SurfaceFoundationSources _sources;
    private GatherRound? _round;

    /// <summary>构造模块。</summary>
    /// <param name="view">聚拢视图声明。</param>
    /// <param name="sources">宿主取数源（空 ⇒ 全部显式不可用）。</param>
    public SurfaceFoundationGatherModule(GatherViewSpec view, SurfaceFoundationSources? sources = null)
    {
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _sources = sources ?? SurfaceFoundationSources.Unavailable;
    }

    /// <inheritdoc />
    public string Name => "surface-foundation-gather";

    /// <inheritdoc />
    /// <remarks>轮槽生命周期 = 一个 gather 阶段；同阶段内三个切片共享一次快照读取。</remarks>
    public void BeginRound(GatherRound round)
    {
        ArgumentNullException.ThrowIfNull(round);
        _round = round;
    }

    /// <inheritdoc />
    public void Declare(GatherModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.FromView(_view);

        builder.ProvideFor(_view, "surface-composition",
            (_, _) => Task.FromResult<object?>(CurrentFacts().Composition));
        builder.ProvideFor(_view, "surface-backdrop",
            (_, _) => Task.FromResult<object?>(CurrentFacts().Backdrop));
        builder.ProvideFor(_view, "surface-light",
            (_, _) => Task.FromResult<object?>(Light()));
        builder.ProvideFor(_view, "surface-frame-budget",
            (_, _) => Task.FromResult<object?>(CurrentFacts().Budget));
    }

    /// <summary>
    /// 本阶段唯一快照：有 <see cref="SurfaceFoundationSources.Facts"/> 时按轮共享，否则退回三源。
    /// </summary>
    private SurfaceFoundationFacts CurrentFacts()
    {
        if (_sources.Facts is not { } read)
        {
            return new SurfaceFoundationFacts(
                _sources.Composition(),
                _sources.Backdrop(),
                _sources.Budget());
        }

        return _round is null ? read() : _round.GetOrBuild(FactsRoundKey, read);
    }

    private object? Light()
    {
        if (_sources.LightRead is { } readSource)
        {
            var read = readSource();
            if (read.Frame is { } frame) return frame;

            // E-22：取不到（失败）≠ 显式不可用；失败返回 null 让聚拢记逐域失败。
            if (read.Reason.StartsWith("light-source-failed", StringComparison.Ordinal)) return null;

            return new SurfaceLightUnavailable(
                string.IsNullOrWhiteSpace(read.Reason) ? "engine-frame-unavailable" : read.Reason);
        }

        return _sources.Light() is { } legacy
            ? legacy
            : new SurfaceLightUnavailable(
                string.IsNullOrWhiteSpace(_sources.LightUnavailableReason)
                    ? "engine-frame-unavailable"
                    : _sources.LightUnavailableReason);
    }
}
