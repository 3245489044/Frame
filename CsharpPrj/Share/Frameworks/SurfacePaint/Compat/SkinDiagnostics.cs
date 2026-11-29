#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ContractFramework.Codes;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint;
using Share.SurfacePaint.Materials;
using UiBackend;

namespace Share.SurfacePaint.Compat;

/// <summary>外观运行态快照（纯数据；断言与日志共用的唯一读取面）。</summary>
/// <param name="Enabled">owner-draw 是否启用。</param>
/// <param name="Profile">生效外观档（声明 <c>active_profile</c> 或显式覆盖）。</param>
/// <param name="Carrier">载体 id（WinForms = <c>winforms</c>）。</param>
/// <param name="Fingerprint">表面声明指纹（缓存/写槽失效依据）。</param>
/// <param name="CatalogCount">材质目录条目数（容器键 → 槽 → 材质）。</param>
/// <param name="GlobalMaterial">全局回退材质 id（未命中容器键时使用）。</param>
/// <param name="GlobalLayerCount">全局材质的层数（0 ⇒ 无可绘层）。</param>
/// <param name="UnresolvedTokenCount">无法解析为颜色的层值数（token 未换值的可见指标）。</param>
/// <param name="UnresolvedValues">未解析值明细（材质/层=原值）。</param>
/// <param name="AttachedControls">当前已挂 owner-draw 的控件数。</param>
/// <param name="PaintCount">绘制次数（累计）。</param>
/// <param name="LastSkipped">最近一次绘制的跳过项（图元:角色）。</param>
/// <param name="Revision">装配/挂载版本号（低频事件；供 wait-until 同步）。</param>
public sealed record SkinDiagnosticsSnapshot(
    bool Enabled,
    string Profile,
    string Carrier,
    string Fingerprint,
    int CatalogCount,
    string GlobalMaterial,
    int GlobalLayerCount,
    int UnresolvedTokenCount,
    IReadOnlyList<string> UnresolvedValues,
    int AttachedControls,
    long PaintCount,
    IReadOnlyList<string> LastSkipped,
    long PaintedLayers,
    long Revision);

/// <summary>
/// 外观诊断（进程级·单一写入面）：装配 / 挂载 / 绘制三处的结构事实集中于此。
/// <para>写者唯一：<see cref="SkinAppearanceInstaller"/>（装配）、<see cref="SkinDecorator"/>（挂载/绘制）。</para>
/// <para>只读消费：命令层断言（<c>assert skin-binding</c>）与日志；禁在此做绘制或 IO。</para>
/// </summary>
public static class SkinDiagnostics
{
    private static readonly object Gate = new();
    private static SkinDiagnosticsSnapshot _current = Empty();
    private static int _attached;
    private static long _paintCount;
    private static long _revision;
    private static SkinAnchorState _anchorState = SkinAnchorState.None;

    /// <summary>锚点终态（一次换算/推送的结论；Observed=false ⇒ 本进程尚未观测到锚点）。</summary>
    public readonly record struct SkinAnchorState(
        bool Observed,
        bool Inside,
        bool Landed,
        string Fallback,
        string Coords)
    {
        public static readonly SkinAnchorState None = new(false, false, false, "-", "-");
    }

    /// <summary>锚点终态读面（帧事实账唯一来源；最新一次换算/推送即终态）。</summary>
    public static SkinAnchorState CurrentAnchorState
    {
        get
        {
            lock (Gate) return _anchorState;
        }
    }

    private static void RecordAnchorState(bool inside, bool landed, string fallback, string coords)
    {
        lock (Gate)
        {
            _anchorState = new SkinAnchorState(
                true, inside, landed,
                string.IsNullOrEmpty(fallback) ? "-" : fallback,
                string.IsNullOrEmpty(coords) ? "-" : coords);
        }
    }

    /// <summary>锚点回退（无光帧 ⇒ 页面中心兜底）的终态：原因码并入帧事实账，不再单独落一行。</summary>
    public static void RecordAnchorUnbound(string reason)
        => RecordAnchorState(inside: false, landed: false, fallback: reason, coords: "-");

    /// <summary>材质缺口普查（受控码 → 控件实例数；每次装配清零；码由 <see cref="SurfaceMaterialGap.Code"/> 单点校验）。</summary>
    private static readonly CodeCounter _gaps = new();

    /// <summary>材质缺口普查快照（只读；断言/日志共读）。</summary>
    public static IReadOnlyDictionary<string, int> Gaps => _gaps.Snapshot();

    /// <summary>
    /// 记一条材质缺口（按控件实例计一次；**非真缺口一律不入账**）。
    /// <para>闸门内置：<see cref="SurfaceMaterialGap.IsGap"/> 为 false 时直接返回，调用方即使忘记判断也记不进去。
    /// 于是 <c>Gaps</c> 里不可能出现 <c>not-applicable-property</c> / <c>catalog-not-ready</c>，
    /// 「多少条未解析」的统计才可复算。</para>
    /// </summary>
    /// <param name="kind">缺口种类（受控词表见 <see cref="SurfaceGapKind"/>）。</param>
    public static void RecordGap(SurfaceGapKind kind)
    {
        if (!SurfaceMaterialGap.IsGap(kind)) return;
        _gaps.Add(SurfaceMaterialGap.Code(kind));
    }

    /// <summary>当前快照（不可变；读不阻塞）。</summary>
    public static SkinDiagnosticsSnapshot Current => Volatile.Read(ref _current);

    private static SurfaceCapabilityContract _contract = SurfaceCapabilityContract.Empty;

    /// <summary>
    /// 最近一次装配的能力契约（<see cref="SkinAppearanceInstaller.Install"/> 唯一写入）。
    /// <para><see cref="SurfaceCapabilityContract.Violations"/> 非空即红；断言与日志共读本结果，禁各自重算。</para>
    /// </summary>
    public static SurfaceCapabilityContract Contract => Volatile.Read(ref _contract);

    /// <summary>记录装配期能力契约（唯一写入面）。</summary>
    /// <param name="contract">契约求值结果。</param>
    public static void RecordContract(SurfaceCapabilityContract contract)
    {
        ArgumentNullException.ThrowIfNull(contract);
        Volatile.Write(ref _contract, contract);
    }

    private static SurfaceCapabilityContract _propertyContract = SurfaceCapabilityContract.Empty;

    /// <summary>
    /// 同一装配期的**属性通道**能力契约（<see cref="SurfaceCapabilityContract.Evaluate"/> 只换写面通道的求值结果）。
    /// <para>与 <see cref="Contract"/> 同表同判据，不共存一份结论：draw 契约归合成/选层，本份归属性面分类
    /// （逐槽裁决 + 准入等级）。<see cref="SurfaceCapabilityContract.Violations"/> 在此**不是发布阻断**
    /// ——属性通道本就兑现不了 chrome/ring（`property_shadow/property_specular = unsupported`），
    /// 该清单正是「按属性类型可枚举的不支持理由」，不得据此把属性面判红。</para>
    /// </summary>
    public static SurfaceCapabilityContract PropertyContract => Volatile.Read(ref _propertyContract);

    /// <summary>记录属性通道契约（唯一写入面；与 <see cref="RecordContract"/> 分槽，互不覆盖）。</summary>
    /// <param name="contract">属性通道契约求值结果。</param>
    public static void RecordPropertyContract(SurfaceCapabilityContract contract)
    {
        ArgumentNullException.ThrowIfNull(contract);
        Volatile.Write(ref _propertyContract, contract);
    }

    /// <summary>空快照（未装配；禁伪造默认档）。</summary>
    public static SkinDiagnosticsSnapshot Empty() => new(
        false, string.Empty, string.Empty, string.Empty, 0, string.Empty, 0, 0,
        Array.Empty<string>(), 0, 0, Array.Empty<string>(), 0, 0);

    /// <summary>装配记录（<see cref="SkinAppearanceInstaller.Install"/> 唯一调用点）。</summary>
    public static void RecordInstall(
        bool enabled,
        string? profile,
        string? carrier,
        string? fingerprint,
        int catalogCount,
        ResolvedMaterial? global,
        ResolvedMaterial? globalProperty = null)
    {
        // 计量面 = 已发布的全部通道（draw + property 容器目录、两个全局回退）；
        // 只扫 draw 会让「真正在着色的那条通道」对 unresolvedTokens 失明。
        var unresolved = CountUnresolved(
            SkinMaterialCatalog.Snapshot, SkinMaterialCatalog.SnapshotProperty, global, globalProperty);
        lock (Gate)
        {
            // 一次装配 = 新一轮普查：缺口计数从零开始（旧值不得跨档残留）。
            _gaps.Reset();
            _revision++;
            _current = new SkinDiagnosticsSnapshot(
                enabled,
                profile ?? string.Empty,
                carrier ?? string.Empty,
                fingerprint ?? string.Empty,
                catalogCount,
                global?.MaterialId ?? string.Empty,
                global?.Layers.Count ?? 0,
                unresolved.Count,
                unresolved,
                _attached,
                Interlocked.Read(ref _paintCount),
                Array.Empty<string>(),
                _current.PaintedLayers,
                _revision);
        }
    }

    /// <summary>装配卸载记录（<see cref="SkinAppearanceInstaller.Uninstall"/> 唯一调用点）。</summary>
    public static void RecordUninstall()
    {
        lock (Gate)
        {
            _revision++;
            _attached = 0;
            _gaps.Reset();
            _current = Empty() with { Revision = _revision };
        }
    }

    /// <summary>挂载计数（新增一条 owner-draw 接线 +1；卸除 -1）。</summary>
    public static void RecordAttach(bool attached)
    {
        lock (Gate)
        {
            _attached = Math.Max(0, _attached + (attached ? 1 : -1));
            _revision++;
            _current = _current with { AttachedControls = _attached, Revision = _revision };
        }
    }

    /// <summary>
    /// 一帧绘制记录（K6 唯一写入口）：PaintCount 每帧只 +1；PaintedLayers/LastSkipped 取自合并报告。
    /// <para>静态底图重建不再单独计数（此前一帧会 +2，命中帧的 PaintedLayers 被动态层覆盖成 1）。</para>
    /// </summary>
    /// <param name="report">本帧静态 + 动态合并报告。</param>
    public static void RecordFrame(SurfacePaintReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        Interlocked.Increment(ref _paintCount);
        lock (Gate)
        {
            _current = _current with
            {
                PaintCount = Interlocked.Read(ref _paintCount),
                PaintedLayers = report.PaintedLayers,
                LastSkipped = SkipLinesOf(report),
            };
        }
    }

    /// <summary>按「载体 + 材质」记录本帧落笔面（首次/明细变化时才落日志，禁逐帧刷屏）。</summary>
    /// <param name="materialId">材质 id。</param>
    /// <param name="report">本帧静态 + 动态合并报告。</param>
    /// <param name="host">载体 id（与会话层 <c>surface.paint.snapshot-missing</c> 的 host 同源，跨层可 join）。</param>
    public static void RecordPaintCount(string materialId, SurfacePaintReport report, string? host = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (string.IsNullOrWhiteSpace(materialId)) return;

        var hostText = string.IsNullOrEmpty(host) ? "-" : host;
        var summary = report.PaintedLayers.ToString()
            + "|" + report.Ok + "|" + report.Degraded + "|" + report.Failed
            + "|" + string.Join(",", SkipLinesOf(report));
        // 去重域 = 载体 + 材质：同一材质在不同载体上各自成条，不互相覆盖。
        var key = hostText + "@" + materialId;
        // 与 RecordFrame 同一并发契约：本类共享状态一律经 Gate（静态 Dictionary 无锁读改写会丢条目/损坏结构）。
        lock (Gate)
        {
            if (_lastPaintSummary.TryGetValue(key, out var previous)
                && string.Equals(previous, summary, StringComparison.Ordinal))
            {
                return;
            }

            _lastPaintSummary[key] = summary;
        }

        SurfaceCompatLog.Log("SkinDecorator_paint_count", new
        {
            host = hostText,
            material = materialId,
            paintedLayers = report.PaintedLayers,
            ok = report.Ok,
            degraded = report.Degraded,
            failed = report.Failed,
            skipped = string.Join(";", SkipLinesOf(report)),
        });
    }

    /// <summary>
    /// 报告里的**跳过层身份**（图元:角色；由 <see cref="SurfacePaintReport.SkippedLayers"/> 单源产出）。
    /// <para>不再用 <c>Details</c> 全量投影顶替：那份明细同时含 failed / degraded / unresolved-value，
    /// 按字段名当日志读的人会把失败项当跳过项。</para>
    /// </summary>
    private static string[] SkipLinesOf(SurfacePaintReport report)
        => report.SkippedLayers.Count == 0
            ? Array.Empty<string>()
            : report.SkippedLayers.ToArray();

    private static readonly Dictionary<string, string> _lastPaintSummary = new(StringComparer.Ordinal);

    /// <summary>
    /// 一次性锚点坐标系诊断（P0-3）：虚拟屏、控件屏幕矩形、HTML 实际播出的锚点 px 各打印一次。
    /// <para>只在坐标系换算成功时调用；进程内只写一次（不产生长期日志噪声）。</para>
    /// </summary>
    /// <param name="virtualScreen">虚拟屏矩形（设备 px）。</param>
    /// <param name="controlRect">WebView 控件客户区屏幕矩形 + DPI。</param>
    /// <param name="anchor">换算后的锚点（视口 px）与覆盖区（屏幕 DIP）。</param>
    public static void RecordAnchorProbe(string virtualScreen, string controlRect, string anchor)
    {
        // 一次性坐标取证：锚点终态并入帧事实账（不再单独落一行）。
        RecordAnchorState(inside: false, landed: false, fallback: "probe", coords: anchor);
    }

    private static readonly Dictionary<string, LightDegradedEntry> _lightDegradedCounts = new(StringComparer.Ordinal);

    /// <summary>
    /// 光样降级阶段（**去重键的一半**）：同一原因在不同阶段是不同的事实，
    /// 不能互相吞并；同阶段同原因的多次命中只累计计数、保留 last-wins 的 detail。
    /// </summary>
    public static class LightDegradedStages
    {
        /// <summary>主题投影采样（<c>LightSample</c>）：投影时读不到光帧。</summary>
        public const string Sample = "sample";

        /// <summary>窗口帧合成 / 绘制：本拍无光帧。</summary>
        public const string Paint = "paint";

        /// <summary>光泵取数（端口异常 / 解析失败）。</summary>
        public const string Pump = "pump";

        /// <summary>Agent 场景光照投影。</summary>
        public const string Scene = "scene";

        /// <summary>主题绑定（表面未解析）。</summary>
        public const string Binding = "binding";

        /// <summary>HTML 视口未就绪（帧在但锚点无法换算）。</summary>
        public const string Viewport = "viewport";
    }

    /// <summary>光样降级计数条目（L-4：同因同上下文只落一条，之后只递增计数）。</summary>
    /// <param name="Count">命中次数。</param>
    /// <param name="FirstUtc">首次命中的 UTC 时间。</param>
    /// <param name="LastUtc">最近一次命中的 UTC 时间。</param>
    /// <param name="DetailTail">最近一次的结构事实（last-wins；只保留尾部）。</param>
    /// <param name="Stage">降级阶段（见 <see cref="LightDegradedStages"/>）。</param>
    /// <param name="Reason">稳定原因码。</param>
    /// <param name="Scope">上下文标识（viewer 等；无 ⇒ <c>-</c>）。</param>
    public readonly record struct LightDegradedEntry(
        int Count, DateTime FirstUtc, DateTime LastUtc, string DetailTail,
        string Stage, string Reason, string Scope);

    private static string LightDegradedKey(string stage, string reason, string scope)
        => stage + "|" + reason + "|" + (string.IsNullOrEmpty(scope) ? "-" : scope);

    /// <summary>
    /// 光样降级诊断（**单一真源**）：键 = 阶段 + 原因码 + 上下文（viewer 等）。
    /// <para>同一键只落一条日志（其余命中只累计计数并更新尾因），不同阶段/上下文各自可见。
    /// 锚点推送阶段的原因码由帧事实账（anchorFallback）承载，此处不重复；
    /// 原 <c>surface.light.unavailable</c> 的逐秒聚合已并入 <see cref="LightDegradedStages.Paint"/>。</para>
    /// <para>原因码：<c>engine-frame-unavailable</c>（基础码）/ <c>light-engine-not-started</c>（光引擎会话未进入运行）/
    /// <c>light-engine-frame-not-published</c>（会话在跑但本窗口未发布帧）/ <c>light-stale</c> / <c>port-parse-null</c> /
    /// <c>port-exception</c> / <c>viewport-*</c> / <c>pointer-unavailable</c> / <c>surface-light-unavailable</c>。</para>
    /// </summary>
    /// <param name="stage">降级阶段（<see cref="LightDegradedStages"/>）。</param>
    /// <param name="reason">稳定原因码。</param>
    /// <param name="detail">该原因的结构事实（只保留尾部）。</param>
    /// <param name="scope">上下文标识（如 viewer 名；在同一阶段内区分不同载体）。</param>
    public static void RecordLightDegraded(string stage, string reason, string detail, string? scope = null)
    {
        var now = DateTime.UtcNow;
        var scopeText = string.IsNullOrEmpty(scope) ? "-" : scope;
        var key = LightDegradedKey(stage, reason, scopeText);
        LightDegradedEntry entry;
        lock (Gate)
        {
            if (_lightDegradedCounts.TryGetValue(key, out var existing))
            {
                entry = existing with
                {
                    Count = existing.Count + 1,
                    LastUtc = now,
                    DetailTail = Tail(detail, 160),
                };
            }
            else
            {
                entry = new LightDegradedEntry(
                    1, now, now, Tail(detail, 160), stage, reason, scopeText);
            }

            _lightDegradedCounts[key] = entry;
        }

        // 事实出口：光样降级原因码并入帧事实账（degradedByReason），不再单独落一行；
        // 计数与 last-wins 明细仍由 LightDegradedCounts 承载（诊断/断言读面不丢）。
    }

    /// <summary>光样降级计数快照（诊断/验收读取面）。</summary>
    public static IReadOnlyDictionary<string, LightDegradedEntry> LightDegradedCounts
    {
        get
        {
            lock (Gate)
            {
                return new Dictionary<string, LightDegradedEntry>(_lightDegradedCounts, StringComparer.Ordinal);
            }
        }
    }

    private static string Tail(string? value, int limit)
        => string.IsNullOrEmpty(value) ? string.Empty
            : value.Length <= limit ? value : value[^limit..];

    private static readonly HashSet<Guid> _pushFailureReported = new();

    /// <summary>
    /// 锚点推送可观测记录：成功每次值变化记一条；**失败每 viewer 实例只记一次**（禁止静默丢）。
    /// <para><c>ok</c> 只回答「推送是否真的落地」= <c>landed</c>（脚本执行并返回可解析结果）。
    /// <c>inside</c> 是独立的空间事实（锚点是否落在该载体矩形内），**不再参与 ok**：
    /// 世界光源落在某个 viewer 之外是常态，越界值同样可以照射页面；把它并入 ok 会把正常推送记成失败。</para>
    /// <para>失败落 WARN 专用事件（<c>SkinDiagnostics_light_push_failed</c>），成功落 INFO；两者都带 ok/inside/landed。</para>
    /// </summary>
    /// <param name="viewer">控件名（多视图时区分载体）。</param>
    /// <param name="instance">控件实例 id（同一名字的重建实例不串号）。</param>
    /// <param name="oldValue">推送前的页面 inline 值。</param>
    /// <param name="newValue">本次推送的载体坐标值。</param>
    /// <param name="pageValue">推送后从页面读回的值（证明 DOM 已生效）。</param>
    /// <param name="inside">锚点是否落在该 viewer 的载体矩形内（由 <c>SurfaceLightCarrierProjection</c> 单点判定）。</param>
    /// <param name="landed">页面脚本是否执行成功并返回可解析结果。</param>
    public static void RecordLightPush(
        string viewer,
        Guid instance,
        string oldValue,
        string newValue,
        string pageValue,
        bool inside,
        bool landed)
    {
        // ok = 推送是否落地；inside 只作空间事实记录（越界不构成推送失败）。
        var ok = landed;
        var reportFailure = true;
        if (!ok)
        {
            lock (Gate)
            {
                reportFailure = _pushFailureReported.Add(instance);
            }
        }
        else
        {
            // 成功即解除「失败每实例一次」的锁：同一实例后续再失败必须重新可见，
            // 否则一次早期失败会永久吞掉该实例的全部后续失败（判据变成一次性）。
            lock (Gate)
            {
                _pushFailureReported.Remove(instance);
            }
        }

        // 成功与失败都写锚点终态（帧事实账唯一出口）；失败另有专用 WARN 行承载正文。
        RecordAnchorState(inside, landed, ok ? "-" : "light-push-failed", newValue);
        if (ok || !reportFailure) return;

        SurfaceCompatLog.Log("SkinDiagnostics_light_push_failed", new
        {
            viewer,
            instance = instance.ToString(),
            oldValue,
            newValue,
            pageValue,
            ok,
            inside,
            landed,
        });
    }

    /// <summary>指针光源成员事实（**生产与显示分离**：未生产 / 已生产未落到任何卡面 / 已落到卡面）。</summary>

    /// <summary>指针光源成员事实（**生产与显示分离**：未生产 / 已生产未落到任何卡面 / 已落到卡面）。</summary>
    /// <param name="Scope">载体/宿主标识。</param>
    /// <param name="State">成员状态（<c>absent</c>/<c>produced</c>/<c>unpainted</c>/<c>painted</c>）。</param>
    /// <param name="Detail">结构化原因（开关/指针位置/权重/命中卡数）。</param>
    public readonly record struct PointerMemberFact(string Scope, string State, string Detail);

    private static readonly Dictionary<string, PointerMemberFact> _pointerMemberLast = new(StringComparer.Ordinal);

    /// <summary>
    /// 记录指针光源成员的**当前状态**（按 scope 变化才落一条，不随 16ms 指针节拍刷屏）。
    /// <para>为什么需要：开关关闭时"没有光"是正确行为，但"未生产"与"生产了却没显示"在旧日志里
    /// 都是"没有光"，无法区分。本方法把二者写成不同 <c>state</c>，只增加可观测性，不改变生产行为。</para>
    /// </summary>
    /// <param name="scope">载体/宿主标识（如 <c>winforms</c>）。</param>
    /// <param name="state">成员状态。</param>
    /// <param name="detail">结构化原因（键值串，调用方给出真实取值）。</param>
    public static void RecordPointerMember(string scope, string state, string detail)
    {
        var scopeText = string.IsNullOrEmpty(scope) ? "-" : scope;
        lock (Gate)
        {
            // 只按 state 去重：指针移动时几何（权重/命中卡数）逐 16ms 变化，
            // 若按 detail 去重会把「painted」刷成每帧一条。状态切换才落行，detail 取切换时的真实值。
            if (_pointerMemberLast.TryGetValue(scopeText, out var last)
                && string.Equals(last.State, state, StringComparison.Ordinal))
            {
                return;
            }

            _pointerMemberLast[scopeText] = new PointerMemberFact(scopeText, state, detail);
        }

        SurfaceCompatLog.Log("SkinDiagnostics_pointer_member", new { scope = scopeText, state, detail });
    }

    /// <summary>光探针样本来源（**只是环境光锚点，还是同时含指针成员**）。</summary>
    /// <param name="Scope">载体标识。</param>
    /// <param name="Source">来源（<c>ambient-anchor</c>/<c>ambient+pointer</c>/<c>pointer-only</c>）。</param>
    /// <param name="PointerEmitters">样本内 pointer 发射体数。</param>
    /// <param name="PointerWeight">指针权重。</param>
    /// <param name="Anchor">世界锚点（屏幕 DIP）。</param>
    public readonly record struct LightProbeFact(
        string Scope, string Source, int PointerEmitters, float PointerWeight, string Anchor);

    private static readonly Dictionary<string, LightProbeFact> _lightProbeLast = new(StringComparer.Ordinal);

    /// <summary>
    /// 记录一次光探针样本的来源（按 scope 变化才落一条）。
    /// <para>为什么需要：WinForms/页场探针走 <c>SurfaceLightPointer.Apply(..., Unavailable, ...)</c>，
    /// 样本里只有**环境光锚点**、没有指针成员。若日志不分来源，会把「探针没看到光标光」
    /// 读成「光源没亮」。本方法只写事实，不改变采样口径。</para>
    /// </summary>
    public static void RecordLightProbe(
        string scope, string source, int pointerEmitters, float pointerWeight, string anchor)
    {
        var scopeText = string.IsNullOrEmpty(scope) ? "-" : scope;
        var fact = new LightProbeFact(scopeText, source, pointerEmitters, pointerWeight, anchor ?? "-");
        lock (Gate)
        {
            if (_lightProbeLast.TryGetValue(scopeText, out var last) && last.Equals(fact)) return;
            _lightProbeLast[scopeText] = fact;
        }

        SurfaceCompatLog.Log("SkinDiagnostics_light_probe", new
        {
            scope = scopeText,
            source,
            pointerEmitters,
            pointerWeight,
            anchor = fact.Anchor,
        });
    }

    /// <summary>最近一次光探针来源（诊断读取面；无样本 ⇒ null）。</summary>
    public static LightProbeFact? LastLightProbe
    {
        get
        {
            lock (Gate)
            {
                return _lightProbeLast.Count == 0 ? null : _lightProbeLast.Values.Last();
            }
        }
    }

    /// <summary>光探针来源单行描述（并进像素判据证据；无样本 ⇒ 显式 unknown，不伪造）。</summary>
    public static string DescribeLightProbe()
    {
        if (LastLightProbe is not { } probe) return " light-probe=unknown（尚无光探针样本）";
        return FormattableString.Invariant(
            $" light-probe={probe.Source} scope={probe.Scope} pointerEmitters={probe.PointerEmitters} pointerWeight={probe.PointerWeight:F3} anchor={probe.Anchor}");
    }

    /// <summary>
    /// 载体锚点越界记账（**不夹取**）：每载体只记一次，保留 world/origin/local/rect 原始事实。
    /// </summary>
    public static void RecordCarrierOutOfBounds(string carrier, string? detail)
    {
        if (string.IsNullOrEmpty(detail)) return;
        // 越界只记账不夹取：终态并入帧事实账（inside=false + 换算明细同一行可解释）。
        RecordAnchorState(inside: false, landed: false, fallback: "carrier-out-of-bounds", coords: detail);
    }

    private static readonly Dictionary<string, string> _carrierProjectionLast = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, int> _carrierProjectionCount = new(StringComparer.Ordinal);

    /// <summary>
    /// 跨载体一致性证据：同一世界锚点在 HTML 与 WinForms 各自换算后的 world/origin/local/reconstructed。
    /// <para>按 origin/local 变化记录，每载体上限 5 条（窗口移动前后各留一条，不随 1Hz 泵刷屏）。</para>
    /// </summary>
    public static void RecordCarrierProjection(
        string carrier,
        SurfaceLightAnchor world,
        SurfaceCarrierFrame frame,
        SurfaceLightCarrierPoint local)
    {
        var key = FormattableString.Invariant(
            $"{frame.ScreenXDip:F1},{frame.ScreenYDip:F1},{local.X:F1},{local.Y:F1}");
        lock (Gate)
        {
            if (_carrierProjectionLast.TryGetValue(carrier, out var last) && last == key) return;
            if (_carrierProjectionCount.TryGetValue(carrier, out var count) && count >= 5) return;
            _carrierProjectionLast[carrier] = key;
            _carrierProjectionCount[carrier] = count + 1;
        }

        var reconstructedX = local.X + frame.ScreenXDip;
        var reconstructedY = local.Y + frame.ScreenYDip;
        SurfaceCompatLog.Log("SkinDiagnostics_carrier_projection", new
        {
            carrier,
            world = FormattableString.Invariant($"{world.X:F1},{world.Y:F1}"),
            origin = FormattableString.Invariant($"{frame.ScreenXDip:F1},{frame.ScreenYDip:F1}"),
            local = FormattableString.Invariant($"{local.X:F1},{local.Y:F1}"),
            reconstructed = FormattableString.Invariant($"{reconstructedX:F1},{reconstructedY:F1}"),
            rect = FormattableString.Invariant($"{frame.WidthDip:F1}x{frame.HeightDip:F1}"),
            inside = local.Inside,
        });
    }

    /// <summary>
    /// 统计非法/未换值的声明项（token 未换值的结构指标）。
    /// <para>判据载体 = K1 强类型解析输出的 issues（**与运行期同源**）：扫描全部声明参数（色值与 width/radius 等数值），
    /// 不只 <c>value</c>；不另写「像不像颜色」的第三套判定。</para>
    /// </summary>
    /// <param name="catalog">材质目录（按材质 id 去重）。</param>
    /// <param name="global">全局回退材质（可为空）。</param>
    public static IReadOnlyList<string> CountUnresolved(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, ResolvedMaterial>>? catalog,
        ResolvedMaterial? global)
        => CountUnresolved(catalog, null, global);

    /// <summary>统计非法/未换值的声明项（多通道；判据载体 = 强类型解析输出的 issues）。</summary>
    public static IReadOnlyList<string> CountUnresolved(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, ResolvedMaterial>>? catalog,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, ResolvedMaterial>>? propertyCatalog,
        ResolvedMaterial? global,
        ResolvedMaterial? globalProperty = null)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var unresolved = new List<string>();

        CollectCatalog(catalog);
        CollectCatalog(propertyCatalog);
        Collect(global);
        Collect(globalProperty);
        return unresolved;

        void CollectCatalog(IReadOnlyDictionary<string, IReadOnlyDictionary<string, ResolvedMaterial>>? source)
        {
            if (source is null) return;
            foreach (var materials in source.Values)
            {
                foreach (var material in materials.Values) Collect(material);
            }
        }

        void Collect(ResolvedMaterial? material)
        {
            if (material is null || !seen.Add(material.MaterialId)) return;

            // 解析结果按层栈缓存（K1）：诊断与绘制读同一份 issues，禁二次解析。
            var specSet = ResolvedLayerSpecProjection.ParseCached(material.Layers);
            foreach (var spec in specSet.Specs)
            {
                foreach (var issue in spec.Issues)
                {
                    if (!IsUnresolvedIssue(issue.Code)) continue;
                    unresolved.Add(issue.Detail.StartsWith(spec.Role + ":", StringComparison.Ordinal)
                        ? material.MaterialId + "/" + issue.Detail
                        : material.MaterialId + "/" + spec.Role + "=" + issue.Detail);
                }
            }
        }
    }

    /// <summary>计入「未换值/非法声明」的问题码（缺失参数不算 token 未换值，单独由层落地判定处理）。</summary>
    private static bool IsUnresolvedIssue(string code) => code switch
    {
        "unresolved-value" => true,
        "color-invalid" => true,
        "param-invalid" => true,
        "border-color-invalid" => true,
        "border-width-invalid" => true,
        _ => false,
    };

    /// <summary>单行稳定描述（断言失败证据 / 日志；键序固定）。</summary>
    public static string Describe()
    {
        var snapshot = Current;
        return string.Format(
            "enabled={0} profile={1} carrier={2} catalog={3} global={4} layers={5} unresolvedTokens={6} attached={7} painted={8} revision={9}",
            snapshot.Enabled ? "true" : "false",
            Value(snapshot.Profile),
            Value(snapshot.Carrier),
            snapshot.CatalogCount,
            Value(snapshot.GlobalMaterial),
            snapshot.GlobalLayerCount,
            snapshot.UnresolvedTokenCount,
            snapshot.AttachedControls,
            snapshot.PaintCount,
            snapshot.Revision);
    }

    /// <summary>未解析值明细（单行；断言失败时追加）。</summary>
    public static string DescribeUnresolved()
    {
        var values = Current.UnresolvedValues;
        return values.Count == 0 ? string.Empty : "unresolved=[" + string.Join(",", values.Take(6)) + "]";
    }

    private static string Value(string text) => string.IsNullOrWhiteSpace(text) ? "-" : text;

    /// <summary>
    /// 是否字面色值（**兼容别名，非第二套判定**）：直接委托 <see cref="SurfaceColorParser.TryParseArgb"/>，
    /// 与运行期/诊断同一实现。禁 <c>Color.FromName</c>（会放行 token 且系统色表与 CSS 不一致）。
    /// </summary>
    /// <param name="text">层值文本。</param>
    public static bool IsLiteralColor(string? text)
        => SurfaceColorParser.TryParseArgb(text, out _);
}
