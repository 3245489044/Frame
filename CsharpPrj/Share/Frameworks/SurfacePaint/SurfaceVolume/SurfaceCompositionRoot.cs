#nullable enable

using System;
using System.Threading;
using Card.Surface.Contract.SurfaceField;
using Share.SurfaceVolume.Assembly;
using Share.SurfaceVolume.Eval;
using Share.SurfaceVolume.Model;
using Share.SurfaceVolume.Optical;

namespace Share.SurfaceVolume;

/// <summary>
/// 四道闸的**唯一组合根模式**（不可变）。
/// <para>
/// 一个对象同时决定：①体积生产 ②旁带写 ③composed 呈现 ④整屏求值档位。
/// 默认值 <see cref="Legacy"/> = 四道闸全关 + D=0：与当前逐控件 Paint **逐像素等价**，
/// 开关没打开时不允许出现任何行为变化。
/// </para>
/// <para>
/// <b>禁止第二处 flag</b>：不得在任一条线自加 bool / 环境变量 / 注册表键。所有判定只从
/// <see cref="SurfaceCompositionRoot.Mode"/> 读。读取点清单：
/// <list type="bullet">
/// <item><description><see cref="ProduceVolumes"/> → 体积生产方（合成侧装配入口；不属本块）。</description></item>
/// <item><description><see cref="WriteSideband"/> → 旁带写入方（<c>SurfaceEngineFramePump.WithVolumes</c> 的调用方；不属本块）。</description></item>
/// <item><description><see cref="ComposedPresent"/> → <c>UiRenderPlan.PresentModel</c> → <c>SurfaceRefreshHost</c> / <c>SurfacePaintSession</c> → 整窗上屏挂载。</description></item>
/// <item><description><see cref="ScreenEvalTier"/> → <c>SurfacePresentHost.Present</c> 的求值分支。</description></item>
/// </list>
/// </para>
/// </summary>
public sealed record SurfacePipelineMode
{
    /// <summary>全关（默认）：逐控件自绘、不产体积、不写旁带、D=0。与现状逐像素等价。</summary>
    public static readonly SurfacePipelineMode Legacy = new();

    // 非 Legacy 档位**没有预设常量**（RED-2）：唯一构造入口 = Share.SurfacePaint 的 UiPipelineModeFactory.ToSurfaceMode
    // （声明 × 宿主事实 ⇒ 四道闸）。此处若再加预设，就与工厂的翻译编码同一语义两遍。

    /// <summary>
    /// ①体积生产是否启用（False = 体积查询恒空，等价于声明层恒等元）。
    /// <para>True 时必须至少有一个消费者（<see cref="WriteSideband"/> 或求值档 &gt; D=0），否则装配期抛。</para>
    /// </summary>
    public bool ProduceVolumes { get; init; }

    /// <summary>②体积是否写入旁带共享段（True 蕴含 <see cref="ProduceVolumes"/>）。</summary>
    public bool WriteSideband { get; init; }

    /// <summary>③呈现是否走 composed 整窗上屏 + 单帧单代（True = 关掉逐控件贴图）。</summary>
    public bool ComposedPresent { get; init; }

    /// <summary>
    /// ④整屏求值的**上限档**：<see cref="SurfaceEvalDepthTier.PageField"/> = 不求值（页场即结果）；
    /// <see cref="SurfaceEvalDepthTier.BakedFaces"/> = 只允许 D≤1（出现 D≥2 tile 即 fail-fast）；
    /// <see cref="SurfaceEvalDepthTier.Composite"/> = 允许调用求值端口。
    /// </summary>
    public SurfaceEvalDepthTier ScreenEvalTier { get; init; }

    /// <summary>一致性校验：非法组合在装配期直接失败，不留给运行期「看情况」。</summary>
    /// <exception cref="InvalidOperationException">四件事之间的蕴含关系被破坏。</exception>
    public void Validate()
    {
        if (WriteSideband && !ProduceVolumes)
        {
            throw new InvalidOperationException(
                "surface-pipeline:sideband-without-volumes（写旁带必然要有体积）");
        }

        // 真正的蕴含是「至少有一个消费者」，不是「必须有帧源」：体积只进引擎旁带也是合法消费者。
        if (ProduceVolumes && !WriteSideband && ScreenEvalTier == SurfaceEvalDepthTier.PageField)
        {
            throw new InvalidOperationException(
                "surface-pipeline:volumes-without-consumer（产了体积却既不写旁带也不求值 = 写了没人读）");
        }

        if (ScreenEvalTier != SurfaceEvalDepthTier.PageField && !ComposedPresent)
        {
            throw new InvalidOperationException(
                "surface-pipeline:eval-without-composed-present（整屏求值只在 composed 呈现下有意义）");
        }

        if (ScreenEvalTier != SurfaceEvalDepthTier.PageField && !ProduceVolumes)
        {
            throw new InvalidOperationException(
                "surface-pipeline:eval-without-volumes（求值清单只能由体积表产出）");
        }
    }
}

/// <summary>
/// 组合根需要的端口（全部可空 = 未接入；非空即该线的唯一注入实现）。
/// <para>端口不放开关：是否用、什么时候用只看 <see cref="SurfacePipelineMode"/>。</para>
/// </summary>
public sealed record SurfacePipelinePorts
{
    /// <summary>空端口集合（None = 四道闸全部不可用，只能走 <see cref="SurfacePipelineMode.Legacy"/>）。</summary>
    public static readonly SurfacePipelinePorts None = new();

    /// <summary>体积合成端口（引擎侧实现 <see cref="ISurfaceVolumeCompositor"/>，由组合根注入）。</summary>
    public ISurfaceVolumeCompositor? Compositor { get; init; }

    /// <summary>
    /// 求值输入源（体积表 + 光参数）：由持有屏幕空间体积表的装配方实现。
    /// <para>载体只读它、不产表；缺它时 <see cref="SurfaceEvalDepthTier.Composite"/> 档不可装配。</para>
    /// </summary>
    public ISurfaceEvalFrameSource? FrameSource { get; init; }

    /// <summary>
    /// UI 板字段写入口（可空 = 未装配板写入；装配后每帧恰一次批量写）。
    /// <para>与体积表同源：卡片来自同一帧的同一批卡；板承载介质身份与版本追溯。</para>
    /// </summary>
    public ISurfaceFieldPort? Field { get; init; }

    /// <summary>
    /// UI 光学场的唯一交接点（可空 = 未装配；装配后每帧恰一次 <see cref="ISurfaceOpticalFieldPort.CommitFrame"/>）。
    /// <para>装配后体积表改由 <see cref="ISurfaceOpticalFieldPort.Snapshot"/> 派生；未装配 ⇒ 沿用声明侧并集。</para>
    /// </summary>
    public ISurfaceOpticalFieldPort? Optical { get; init; }

    /// <summary>
    /// 三投影器的唯一读面（可空 = 未装配；装配后位图/色值/CSS 都从同一帧取）。
    /// <para>为什么放在组合根：载体工程只能引用契约，不能引用 <c>Card.Surface</c>；
    /// 由引擎侧组合根注入实现，载体只读同一份数据面。</para>
    /// </summary>
    public ISurfaceFieldProjectionPort? Projection { get; init; }

    /// <summary>
    /// 帧通道（可空 = 未装配；装配后生产者写、投影器读的是**同一个实例**）。
    /// <para>为什么必须注入而不是进程静态：生产者与读取方分别落在 Frame / Card 两侧，
    /// 静态字典在「同一 Contract 被加载两份」时会静默失配，而实例由组合根持有即可保证同源。</para>
    /// </summary>
    public ISurfaceFieldFrameChannel? FrameChannel { get; init; }
}

/// <summary>
/// 组合根（**唯一写入点**）：一个不可变模式 + 一组端口，进程内只写一次。
/// <para>
/// 默认全关：未调用 <see cref="Configure"/> 时 <see cref="Mode"/> 恒为 <see cref="SurfacePipelineMode.Legacy"/>，
/// 因此所有读取点都自然落在当前路径上，不会产生任何行为变化。
/// </para>
/// <para>
/// 写入者只有两类：①进程默认（<c>SurfaceRefreshHost.EnsurePipelineConfigured</c>，首个宿主装配前写 Legacy）；
/// ②能看到引擎程序集的组合根（<c>GameEditor.Host</c> 一侧，可在更早处写带端口的模式）。
/// 两者都走本类同一个 <see cref="Configure"/>，不存在第二个开关源。
/// </para>
/// </summary>
public static class SurfaceCompositionRoot
{
    private static SurfacePipelineMode _mode = SurfacePipelineMode.Legacy;
    private static SurfacePipelinePorts _ports = SurfacePipelinePorts.None;
    private static int _configured;

    /// <summary>当前模式（不可变；读取方只读，不缓存到第二处）。</summary>
    public static SurfacePipelineMode Mode => Volatile.Read(ref _mode);

    /// <summary>当前端口集合（与 <see cref="Mode"/> 同一次写入，不会看到半套）。</summary>
    public static SurfacePipelinePorts Ports => Volatile.Read(ref _ports);

    /// <summary>是否已被显式配置过（进程默认写入也算）。</summary>
    public static bool IsConfigured => Volatile.Read(ref _configured) != 0;

    /// <summary>
    /// 装配组合根（**唯一写入 API**）。模式与端口一次性写入；非法组合立即失败。
    /// </summary>
    /// <param name="mode">四道闸模式。</param>
    /// <param name="ports">端口集合（null ⇒ <see cref="SurfacePipelinePorts.None"/>）。</param>
    /// <exception cref="InvalidOperationException">
    /// 模式内部不一致，或 <see cref="SurfaceEvalDepthTier.Composite"/> 档缺求值端口/输入源。
    /// </exception>
    public static void Configure(SurfacePipelineMode mode, SurfacePipelinePorts? ports = null)
    {
        ArgumentNullException.ThrowIfNull(mode);
        mode.Validate();

        var effective = ports ?? SurfacePipelinePorts.None;
        if (mode.ScreenEvalTier == SurfaceEvalDepthTier.Composite)
        {
            if (effective.Compositor is null)
            {
                throw new InvalidOperationException(
                    "surface-pipeline:composite-eval-without-compositor（D≥2 必须注入求值端口，禁静默降级）");
            }

            if (effective.FrameSource is null)
            {
                throw new InvalidOperationException(
                    "surface-pipeline:composite-eval-without-frame-source（D≥2 需要体积表/光参数来源）");
            }
        }
        else if (mode.ScreenEvalTier == SurfaceEvalDepthTier.BakedFaces && effective.FrameSource is null)
        {
            throw new InvalidOperationException(
                "surface-pipeline:baked-faces-without-frame-source（D≤1 校验需要体积表）");
        }

        Volatile.Write(ref _ports, effective);
        Volatile.Write(ref _mode, mode);
        Volatile.Write(ref _configured, 1);
    }

    /// <summary>
    /// 装配组合根，并**由本类唯一构造**求值帧源（<see cref="SurfaceVolumeEvalFrameSource"/>）。
    /// <para>唯一构造点的理由：帧源要一个厚度场端口，而该端口的唯一实现在内核；各线自建会各自注入一套
    /// （第二份公式 / 第二份代次）。这里只接受调用方传入的端口实例，Frame 侧不自建厚度场。</para>
    /// </summary>
    /// <param name="mode">四道闸模式。</param>
    /// <param name="field">厚度场/内距端口（内核实现，由能引用内核的装配方注入）。</param>
    /// <param name="depthQuantumDip">深度量化档 q（DIP；与模型层全序同源）。</param>
    /// <param name="compositor">体积合成端口（D≥2 时必须）。</param>
    /// <returns>已注入的帧源实例（发布点经 <see cref="Ports"/> 取同一个实例，不自建）。</returns>
    public static SurfaceVolumeEvalFrameSource Configure(
        SurfacePipelineMode mode,
        ISurfaceVolumeFieldPort field,
        float depthQuantumDip,
        ISurfaceVolumeCompositor? compositor = null,
        ISurfaceFieldPort? fieldWriter = null,
        ISurfaceOpticalFieldPort? optical = null,
        ISurfaceFieldProjectionPort? projection = null,
        ISurfaceFieldFrameChannel? frameChannel = null)
    {
        ArgumentNullException.ThrowIfNull(field);

        var source = new SurfaceVolumeEvalFrameSource(field, depthQuantumDip);
        Configure(mode, new SurfacePipelinePorts
        {
            Compositor = compositor,
            FrameSource = source,
            Field = fieldWriter,
            Optical = optical,
            Projection = projection,
            FrameChannel = frameChannel,
        });
        return source;
    }

    /// <summary>
    /// 若尚未配置则写入默认全关模式（进程默认写入点；不覆盖更早的显式配置）。
    /// </summary>
    /// <returns>本次是否真的写入。</returns>
    public static bool ConfigureIfUnset()
        => ConfigureIfUnset(SurfacePipelineMode.Legacy);

    /// <summary>
    /// 若尚未配置则写入指定模式（声明驱动的模式由调用方解析后经本方法落账；仍保持「只写一次」）。
    /// </summary>
    /// <param name="mode">声明 × 宿主事实裁决出的模式（null ⇒ 视为 Legacy）。</param>
    /// <returns>本次是否真的写入。</returns>
    public static bool ConfigureIfUnset(SurfacePipelineMode? mode)
    {
        if (IsConfigured) return false;

        Configure(mode ?? SurfacePipelineMode.Legacy);
        return true;
    }
}
