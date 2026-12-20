#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.FramePlan;
using SurfacePaint.Contracts;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 本拍快照的产出性质（区分「有像素」「输入等价跳过」「被阻断」三件不同的事）。
/// <para>以前三者都只能从 <see cref="SurfaceFrameSnapshot.HasContent"/>=false 推出，下游于是把
/// 「没变化」与「失败」当成同一件事；两者后续处置不同（跳过 ⇒ 保持上一帧；阻断 ⇒ 另行归因），必须分开。</para>
/// </summary>
public enum SurfaceFrameDisposition
{
    /// <summary>本拍产出了可消费像素。</summary>
    Pixels = 0,

    /// <summary>输入与上一拍等价，前置闸跳过（没有新像素，也没有失败）。</summary>
    Unchanged = 1,

    /// <summary>后端/模块失败导致的阻断帧（不贴旧帧）。</summary>
    Blocked = 2,
}

/// <summary>
/// 快照完整度（L2 §5.2 三面之一）：内容是否齐全（缺面 ≠ 无图）。
/// </summary>
public enum SurfaceFrameCompleteness
{
    /// <summary>齐全：本拍该产的面全部产出（含页场）。</summary>
    Full = 0,

    /// <summary>缺面但有像素：仍有可贴图内容，差额已进降级清单。</summary>
    Degraded = 1,

    /// <summary>无图：本拍没有任何可消费像素（不是「没变化」，那由 <see cref="SurfaceFrameDisposition"/> 区分）。</summary>
    Absent = 2,
}

/// <summary>
/// 快照当期性（L2 §5.2 三面之一）：与「钉住的代次」的关系。
/// <para>三态各自处置不同：<see cref="Same"/> 可贴；<see cref="Aged"/> 可贴上一张已知正确图
/// （**不计缺失、不复位呈现模型**）；<see cref="Absent"/> 才进缺失通道。
/// 代次落后（<c>stale-generation:a-&gt;b</c>）属于 <see cref="Aged"/>，不得被当成「合成失败」。</para>
/// </summary>
public enum SurfaceFrameCurrency
{
    /// <summary>同代或更新：与钉一致，可直接贴。</summary>
    Same = 0,

    /// <summary>落后于钉：仍可贴上一张已知正确图（不计缺失）。</summary>
    Aged = 1,

    /// <summary>无图：没有任何可贴内容，才计缺失。</summary>
    Absent = 2,
}

/// <summary>
/// 窗口级不可变帧快照（<c>IRefreshRenderer</c> 的唯一产物；UI 只读）。
/// <para>承载「一窗口一帧」：页面场 + 各卡片完整面 + 光 + 渲染事实 + 指针 + 降级清单。</para>
/// <para>R3 三面：<see cref="Generation"/>（代次，单调）、<see cref="Completeness"/>（齐全度）、
/// <see cref="Currency"/>（落笔时与钉的关系）；三者**不得**再压成一个 <see cref="HasContent"/>。</para>
/// <para>生命周期：由帧生产者持有；旧代由 Store 释放（自有位图），消费者不得 Dispose。</para>
/// </summary>
public sealed record SurfaceFrameSnapshot(
    string WindowId,
    long Generation,
    SurfaceViewport Viewport,
    SurfaceLightState? Light,
    SurfaceRenderFacts? Facts,
    Bitmap? PageField,
    IReadOnlyDictionary<string, SurfaceCardFace> Cards,
    SurfaceDegradationSet Degradations,
    string Fingerprint,
    long CreatedAtMs)
{
    /// <summary>
    /// 逐卡内容裁剪（窗口客户区 DIP；键 = 卡片键）。
    /// <para>由合成器按「父卡角色 + 几何包含」派生：子面不得覆盖父卡边界。载体只读，不再按控件树另算一套。</para>
    /// </summary>
    public IReadOnlyDictionary<string, Rectangle> ClipBounds { get; init; } =
        new Dictionary<string, Rectangle>(StringComparer.Ordinal);

    /// <summary>
    /// 卡片叠放顺序（深度 → 面积↓ → 键；由 <see cref="SurfaceFrameComposer"/> 输出）。
    /// <para>合成/呈现的**唯一顺序真源**：下游不得自算排序，也不得改用载体 z-order。</para>
    /// </summary>
    public IReadOnlyList<string> OrderedKeys { get; init; } = Array.Empty<string>();

    /// <summary>指针输入（阶段一进快照；<see cref="SurfacePointerState.Unavailable"/> = 无指针源）。</summary>
    public SurfacePointerState Pointer { get; init; }

    /// <summary>
    /// 本帧页场使用的背板版本（-1 = 无背板/未提供）。
    /// <para>页场位图每帧重建，不能用引用比较判断"页面有没有变"；版本才是稳定身份（脏区判据）。</para>
    /// </summary>
    public long BackdropVersion { get; init; } = -1;

    /// <summary>装饰层是否启用（帧证据：ambient=on/off）。</summary>
    public bool AmbientEnabled { get; init; }

    /// <summary>质量档（帧证据：minimal/balanced/full）。</summary>
    public string QualityProfile { get; init; } = string.Empty;

    /// <summary>引擎后端是否就绪（帧证据：backend=cpu|engine 的判定事实）。</summary>
    public bool EngineReady { get; init; }

    /// <summary>计划级降级（构建一次；**不得**按帧累加，E10 口径单源）。</summary>
    public SurfaceDegradationSet PlanDegradations { get; init; } = SurfaceDegradationSet.Empty;

    /// <summary>本帧新增降级（不含计划级；`degradations` 日志字段只读这个集合）。</summary>
    public SurfaceDegradationSet FrameDegradations { get; init; } = SurfaceDegradationSet.Empty;

    /// <summary>
    /// 本拍卡面的像素来源事实（引擎 / CPU 回退 / 短路 / 无面）。
    /// <para>帧级 <see cref="EngineReady"/> 只说明「引擎可用」，说明不了「这一拍实际是谁产的像素」；
    /// 尺寸槽限流会让同一帧里既有引擎面又有 CPU 回退面，必须逐拍可判（见 <see cref="SurfaceFaceSourceFacts.Source"/>）。</para>
    /// <para>被前置闸跳过的拍沿用上一次完整合成的事实（与 <see cref="Fingerprint"/> 同一口径：本拍没有新像素）。</para>
    /// </summary>
    public SurfaceFaceSourceFacts FaceSources { get; init; } = SurfaceFaceSourceFacts.Empty;

    /// <summary>
    /// 验收落盘的逐卡语义事实（合成器帧出口构造；空 = 未生产/跳过拍）。
    /// <para>只供 <c>SURFACE_ACCEPTANCE_DUMP</c> 写 frame.json：tier/channel/backdrop/optics/fidelity 属于逐槽规格，
    /// 不在卡面上再存一份；落盘侧按卡键与整窗合成分辨率矩形匹配。</para>
    /// </summary>
    public IReadOnlyList<SurfaceAcceptanceSlot> AcceptanceSlots { get; init; } =
        Array.Empty<SurfaceAcceptanceSlot>();

    /// <summary>
    /// 本拍卡面像素的**来源事实**（回执聚合）：产面数、其中像素已赶上本拍请求的卡数、滞后卡数、继承卡数。
    /// <para>这是「像素是不是本拍产物」的唯一一等事实：请求规格无法回答它（异步回读会先交出上一拍像素）。
    /// 帧推进/跳过闸读 <see cref="SurfaceFramePixelFacts.StaleFaces"/> 而不是兑现等级。</para>
    /// </summary>
    public SurfaceFramePixelFacts PixelFacts { get; init; } = SurfaceFramePixelFacts.Empty;

    /// <summary>结构化诊断（与 <see cref="Degradations"/> 同源；供帧证据读取）。</summary>
    public IReadOnlyList<SurfaceDegradation> Diagnostics => Degradations;

    /// <summary>本拍产出性质（跳过 / 阻断 / 有像素；默认 = 有像素）。</summary>
    public SurfaceFrameDisposition Disposition { get; init; } = SurfaceFrameDisposition.Pixels;

    /// <summary>
    /// 本拍内容齐全度（R3 三面之一；默认 = <see cref="SurfaceFrameCompleteness.Absent"/>，不静默冒充齐全）。
    /// <para>由生产者按「本拍该产的面是否全部产出」单点判定（见 <see cref="SurfaceFrameComposer"/>）；
    /// 无图 / 无变化 / 阻断三种「没有新像素」的情形都不据此推断，必须另读 <see cref="Disposition"/>。</para>
    /// </summary>
    public SurfaceFrameCompleteness Completeness { get; init; } = SurfaceFrameCompleteness.Absent;

    /// <summary>
    /// 本快照相对钉住代次的当期性（R3 三面之一）。
    /// <para>生产时刚产出的帧 = <see cref="SurfaceFrameCurrency.Same"/>（代次即当期最新）；
    /// 落笔时须用 <see cref="CurrencyAgainst"/> 重新判定——落后只归 <see cref="SurfaceFrameCurrency.Aged"/>，
    /// **不得**进入缺失通道。</para>
    /// </summary>
    public SurfaceFrameCurrency Currency { get; init; }

    /// <summary>
    /// 发布后的整帧提交回执（null = 尚未经过统一提交协调器）。
    /// <para>它只描述帧进入可读存储及逐面执行的状态；窗口 OnPaint 对旧代缓存的重绘不改变此回执。</para>
    /// </summary>
    public SurfaceFrameCommitResult? Commit { get; set; }

    /// <summary>发布存储绑定的逐面回执记录器；不参与序列化、像素指纹或跨窗口共享。</summary>
    public Func<SurfaceFrameCommitResult, SurfaceFaceTransportResult, SurfaceFrameCommitResult>? CommitRecorder { get; set; }

    /// <summary>从真实卡面构造统一信封；缺少托管材质文档的引擎面仍以 CardKey/Fingerprint 保留身份。</summary>
    public SurfaceFrameEnvelope ToEnvelope()
    {
        var faces = Cards.Values
            .OrderBy(card => card.Key, StringComparer.Ordinal)
            .Select(card => card.FrameDocument ?? SurfaceMaterialFramePlanner.IdentityOnly(
                card.Key, card.MaterialId, card.Role, card.Fingerprint))
            .ToArray();
        return new SurfaceFrameEnvelope(Generation, BackdropVersion, Fingerprint, faces);
    }




    /// <summary>
    /// 当期性判定（**唯一实现**，L2 §5.2）：无图 ⇒ <see cref="SurfaceFrameCurrency.Absent"/>；
    /// 代次不落后 ⇒ <see cref="SurfaceFrameCurrency.Same"/>；代次落后 ⇒ <see cref="SurfaceFrameCurrency.Aged"/>。
    /// </summary>
    /// <param name="generation">快照自身代次。</param>
    /// <param name="pinnedGeneration">当前钉住的代次（落笔侧事实）。</param>
    /// <param name="hasImage">是否真有可贴像素（无图时不论代次都归 Absent）。</param>
    public static SurfaceFrameCurrency ClassifyCurrency(long generation, long pinnedGeneration, bool hasImage)
        => !hasImage
            ? SurfaceFrameCurrency.Absent
            : generation >= pinnedGeneration
                ? SurfaceFrameCurrency.Same
                : SurfaceFrameCurrency.Aged;

    /// <summary>
    /// 本快照相对 <paramref name="pinnedGeneration"/> 的当期性（落笔时重判的唯一实例入口）。
    /// <para><c>stale-generation:a-&gt;b</c> 走此处即得 <see cref="SurfaceFrameCurrency.Aged"/>：可贴旧图、不计缺失。</para>
    /// </summary>
    public SurfaceFrameCurrency CurrencyAgainst(long pinnedGeneration)
        => ClassifyCurrency(
            Generation,
            pinnedGeneration,
            Disposition != SurfaceFrameDisposition.Blocked
            && Completeness != SurfaceFrameCompleteness.Absent
            && HasContent);

    /// <summary>完整度是否被接受为可呈现内容（L2 §5.2：Full / Degraded 接受，Absent 不接受）。</summary>
    public static bool IsAccepted(SurfaceFrameCompleteness completeness)
        => completeness is SurfaceFrameCompleteness.Full or SurfaceFrameCompleteness.Degraded;

    /// <summary>空帧（未生产/未就绪；消费者应保持上一帧或走 CPU 路径）。</summary>
    public static readonly SurfaceFrameSnapshot Empty = new(
        string.Empty,
        0,
        SurfaceViewport.Empty,
        null,
        null,
        null,
        new Dictionary<string, SurfaceCardFace>(StringComparer.Ordinal),
        SurfaceDegradationSet.Empty,
        "empty",
        0)
    {
        Disposition = SurfaceFrameDisposition.Unchanged,
        // 空帧没有图：完整度 / 当期性都必须落在 Absent（不得靠 HasContent=false 反推）。
        Completeness = SurfaceFrameCompleteness.Absent,
        Currency = SurfaceFrameCurrency.Absent,
    };

    /// <summary>
    /// 是否持有可消费像素。
    /// <para>**不得**据此推断「输入等价」：阻断帧同样为 false，二者用 <see cref="Disposition"/> 区分。</para>
    /// </summary>
    public bool HasContent => PageField is not null || Cards.Count > 0;

    /// <summary>阻塞帧（后端失败，不贴旧帧）。</summary>
    /// <param name="windowId">窗口 id。</param>
    /// <param name="reason">原因码。</param>
    public static SurfaceFrameSnapshot Blocked(string windowId, string reason)
    {
        var degradation = SurfaceDegradation.FromLegacy(
            reason, SurfaceDegradationStage.Compose, SurfaceDegradationScope.Window);

        var set = degradation is { } value
            ? SurfaceDegradationSet.From(new[] { value })
            : SurfaceDegradationSet.Empty;

        return Empty with
        {
            WindowId = windowId,
            Degradations = set,
            FrameDegradations = set,
            Fingerprint = "blocked:" + reason,
            Disposition = SurfaceFrameDisposition.Blocked,
        };
    }

    // 锁表外置：record 的合成相等性会包含新增实例字段，不能把同步对象写进快照身份。
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SurfaceFrameSnapshot, FrameGateBox>
        FrameGates = new();

    private sealed class FrameGateBox
    {
        internal int Leases;
        internal bool ReleaseRequested;
        internal bool Released;
    }

    private sealed class FrameLease : IDisposable
    {
        private SurfaceFrameSnapshot? _owner;
        private readonly FrameGateBox _gate;

        internal FrameLease(SurfaceFrameSnapshot owner, FrameGateBox gate)
        {
            _owner = owner;
            _gate = gate;
        }

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            if (owner is null) return;
            lock (_gate)
            {
                _gate.Leases--;
                if (_gate.ReleaseRequested && _gate.Leases == 0 && !_gate.Released)
                    owner.DisposeFramesLocked(_gate);
            }
        }
    }

    /// <summary>
    /// 取得帧租约：持有期间 <see cref="ReleaseFrames"/> 只登记不释放位图，归零后才真正 Dispose。
    /// <para>跨线程消费者（例如合成车道）用租约钉住输入快照，避免交付线程换代时释放仍在读的位图。</para>
    /// </summary>
    public IDisposable AcquireLease()
    {
        var gate = FrameGates.GetValue(this, static _ => new FrameGateBox());
        lock (gate)
        {
            if (gate.Released) return EmptyLease.Instance;
            gate.Leases++;
            return new FrameLease(this, gate);
        }
    }

    private sealed class EmptyLease : IDisposable
    {
        internal static readonly EmptyLease Instance = new();

        public void Dispose()
        {
        }
    }

    /// <summary>
    /// 页场私有副本（跨线程使用前在持有者线程复制；与 <see cref="ReleaseFrames"/> 共用同一把锁，
    /// 避免帧被释放的同时仍有读者在拷贝同一 GDI+ 位图）。
    /// </summary>
    public Bitmap? ClonePageField()
    {
        var gate = FrameGates.GetValue(this, static _ => new FrameGateBox());
        lock (gate)
        {
            if (gate.Released) return null;
            return PageField is { Width: > 0, Height: > 0 } pageField ? new Bitmap(pageField) : null;
        }
    }

    /// <summary>
    /// 释放自有位图（引擎借用帧不在此释放；由帧泵 LRU 管理）。
    /// <para>仍有租约时延迟到最后一个租约归还后释放。</para>
    /// </summary>
    public void ReleaseFrames()
    {
        var gate = FrameGates.GetValue(this, static _ => new FrameGateBox());
        lock (gate)
        {
            gate.ReleaseRequested = true;
            if (gate.Leases == 0 && !gate.Released) DisposeFramesLocked(gate);
        }
    }

    private void DisposeFramesLocked(FrameGateBox gate)
    {
        gate.Released = true;
        PageField?.Dispose();
        foreach (var card in Cards.Values) card.Release();
    }
}

/// <summary>
/// 一帧卡面像素的来源聚合（由逐卡回执汇总；唯一写点 = 合成器帧出口）。
/// <para>分母 = 真正产面的卡（继承卡不产面，单列）。<see cref="StaleFaces"/> 是「本拍交给上屏的像素仍来自
/// 上一拍提交」的卡数：&gt;0 表示屏上滞后，需要继续造拍；它不等于失败（像素可用，只是没赶上本拍请求）。</para>
/// </summary>
/// <param name="ProducedFaces">本拍产出像素的卡数（不含继承卡）。</param>
/// <param name="CurrentFaces">像素令牌与本拍请求同期的卡数。</param>
/// <param name="StaleFaces">像素来自上一拍提交的卡数（异步回读滞后）。</param>
/// <param name="InheritedCards">继承父面、不产面的卡数。</param>
public readonly record struct SurfaceFramePixelFacts(
    int ProducedFaces, int CurrentFaces, int StaleFaces, int InheritedCards)
{
    /// <summary>空帧事实（无产面）。</summary>
    public static readonly SurfaceFramePixelFacts Empty = new(0, 0, 0, 0);

    /// <summary>本拍所有产面像素是否都已赶上请求。</summary>
    public bool IsCurrent => StaleFaces == 0;

    /// <summary>日志/健康面用的一行投影（口径固定，禁各处自拼）。</summary>
    public string Render() => string.Create(
        System.Globalization.CultureInfo.InvariantCulture,
        $"produced={ProducedFaces},current={CurrentFaces},stale={StaleFaces},inherited={InheritedCards}");
}

/// <summary>一次窗口帧生产的输入（不可变；采集后即可离开 UI 线程）。</summary>
/// <param name="WindowId">窗口稳定 id。</param>
/// <param name="Viewport">窗口视口。</param>
/// <param name="Light">窗口级光态（可空 ⇒ 无光）。</param>
/// <param name="Cards">卡片几何（只含几何/宿主键，不含材质）。</param>
/// <param name="Degradations">采集期降级原因。</param>
/// <param name="Backdrop">窗口级背后纹理（可空）。</param>
public sealed record SurfaceFrameInput(
    string WindowId,
    SurfaceViewport Viewport,
    SurfaceLightState? Light,
    IReadOnlyList<SurfaceCardGeometry> Cards,
    IReadOnlyList<string> Degradations,
    SurfaceTextureFrame? Backdrop = null)
{
    /// <summary>指针输入（窗口客户区 DIP）。</summary>
    public SurfacePointerState Pointer { get; init; }
}

/// <summary>
/// 帧消费者契约（载体实现）：只接快照、只贴图；禁自行请求引擎/解析光/采集背景。
/// </summary>
public interface ISurfaceFrameConsumer
{
    /// <summary>消费者稳定键（与 <see cref="SurfaceCardFace.Key"/> 对齐）。</summary>
    string Key { get; }

    /// <summary>接收新帧（UI 线程；实现方只做贴图/失效，不做重计算）。</summary>
    void ApplySnapshot(SurfaceFrameSnapshot snapshot);
}

