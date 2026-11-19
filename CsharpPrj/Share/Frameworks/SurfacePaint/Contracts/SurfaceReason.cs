#nullable enable

using System;
using System.Collections.Generic;

namespace SurfacePaint.Contracts;

/// <summary>
/// 表面渲染失败/降级原因码单源（受控词）。
/// <para>纪律：实现层只返回 <see cref="SurfaceReason"/>，日志/门禁按 <see cref="SurfaceReasonCode"/> 自动校验；禁再手写同义字面量。</para>
/// <para>本枚举同时是降级清单的词表：新降级码只能加在这里，并由 <see cref="SurfaceReasonCode.Of"/> 给出唯一拼写。</para>
/// </summary>
public enum SurfaceReason
{
    /// <summary>无原因（成功/不适用）。</summary>
    None,

    /// <summary>端口未装配。</summary>
    PortMissing,

    /// <summary>端口已装配但依赖未就绪。</summary>
    PortNotReady,

    /// <summary>端口调用抛出异常（跨 ALC 类型/序列化等）。</summary>
    PortCallException,

    /// <summary>端口返回空响应（回显/未实现）。</summary>
    PortEmpty,

    /// <summary>响应不是合法协议 JSON。</summary>
    ResponseParseError,

    /// <summary>绘制项数量超过协议上限。</summary>
    ItemOverflow,

    /// <summary>响应无像素共享内存。</summary>
    NoPixels,

    /// <summary>像素共享内存不可读/长度非法。</summary>
    PixelsUnreadable,

    /// <summary>引擎帧缺失（降级到载体 CPU 路径）。</summary>
    EngineFrameMissing,

    /// <summary>背后快照不可用。</summary>
    BackdropUnavailable,

    /// <summary>
    /// 背板只有占位帧（采集进行中/重入）：既不是可用背板，也不是来源不可用，是**第三态**。
    /// <para>与 <see cref="BackdropUnavailable"/> 分开：把它并进「不可用」会让根因被记为缺能力。</para>
    /// </summary>
    BackdropPending,

    /// <summary>宿主/合成侧从未请求背板（可等待态，不扣档，但也不得产出背板像素）。</summary>
    BackdropNotRequested,

    /// <summary>窗口帧视图声明不可用。</summary>
    FrameViewUnavailable,

    /// <summary>帧刷新失败。</summary>
    FrameRefreshFailed,

    /// <summary>装饰声明缺失。</summary>
    DecorUndeclared,

    /// <summary>CPU/Engine 后端都不可用（该卡不产面，不贴旧帧）。</summary>
    BackendMissing,

    /// <summary>阴影无法按 blur 绘制（不画，禁回退成硬边）。</summary>
    ShadowDegraded,

    // ---- 组合器自产（降级清单） ----

    /// <summary>页场未产出（装饰关闭/后端不可用；卡面照常）。</summary>
    PageFieldUnavailable,

    /// <summary>输入未变，整帧合成被前置闸跳过。</summary>
    ComposeSkipped,

    /// <summary>单卡从引擎后端回退到 CPU 后端（**请求过引擎且失败**）。</summary>
    CardFaceFallback,

    /// <summary>
    /// 单卡**未请求引擎**（帧内短路）而直接由 CPU 出图。
    /// <para>与 <see cref="CardFaceFallback"/> 分开：前者是「问了且失败」，后者是「根本没问」；
    /// 合并会让「引擎失败卡数」不可从降级账反推（原因码复用即事实合并）。</para>
    /// </summary>
    CardFaceShortCircuit,

    /// <summary>单卡两套后端都没产出可贴面（留空面）。</summary>
    CardFaceMissing,

    /// <summary>无背景可用 ⇒ 不建分层累加器。</summary>
    LayeredBackdropAbsent,

    /// <summary>分层累加器缺该卡的层（本卡未叠入）。</summary>
    LayeredBackdropHole,

    /// <summary>分层裁片/建累加器降级（退回窗口级背景）。</summary>
    LayeredBackdropDegraded,

    /// <summary>分层裁片/建累加器抛异常（退回窗口级背景）。</summary>
    LayeredBackdropException,

    // ---- 体积链（产/发布/求值接线） ----

    /// <summary>
    /// 组合根要求产体积（<c>ProduceVolumes</c>），但没有能接收体积表的帧源（缺失或实现类型不符）。
    /// <para>这是配置自相矛盾：产了没人读。不许静默跳过发布（否则代次恒 0、像素永远停在已烘面且无任何记录）。</para>
    /// </summary>
    VolumeFrameSourceMissing,

    /// <summary>
    /// 继承卡矩形与穿透体积矩形相交：该区域一旦按 D≥2 求值，继承卡的已烘面会被整块覆写抹掉。
    /// <para>求值端必须拒绝与其相交的 D≥2 tile（保留已烘像素），不得静默覆写。</para>
    /// </summary>
    InheritedFaceUnderVolume,

    /// <summary>
    /// UI 板写帧失败（端口未装配 / 材质未声明板节点 / 写入抛异常）：本帧板值不能当作本帧事实。
    /// <para>不阻断合成（像素仍由既有路径产出），但必须落降级账。</para>
    /// </summary>
    FieldWriteFailed,

    /// <summary>
    /// 光学场交接点提交失败（整批校验不通过 / 材质光学缺失 / 分辨率越界）。
    /// <para>不阻断合成：本帧回退到声明侧并集，但「快照不是本帧事实」必须可见。</para>
    /// </summary>
    OpticalCommitFailed,
    // ---- 事实层（玻璃/光/背景/阶段所有权） ----

    /// <summary>组合能力不支持任何玻璃层。</summary>
    GlassUnsupported,

    /// <summary>材质未声明玻璃层级（不用 T0 兜底）。</summary>
    GlassUndeclared,

    /// <summary>该层级的玻璃形态未声明。</summary>
    GlassLookUndeclared,

    /// <summary>声明层级不可达（能力/背景/预算三者取小后低于 T0）。</summary>
    TierUnavailable,

    /// <summary>声明层级高于可达层级，已钳制。</summary>
    TierClamped,

    /// <summary>层级可达但模糊直径超过帧预算上限（<c>MaxBlurSigma</c>），已钳到预算值。</summary>
    BlurClamped,

    /// <summary>合成能力缺失。</summary>
    CompositionMissing,

    /// <summary>光帧过期。</summary>
    LightStale,

    /// <summary>光读取抛异常。</summary>
    LightSourceFailed,

    /// <summary>无光场可用（保持声明值，禁按无光重画）。</summary>
    LightUnavailable,

    /// <summary>阶段无归属（无人负责该阶段）。</summary>
    StageOrphan,

    // ---- 计划/解析层 ----

    /// <summary>层名未声明。</summary>
    PlanLayerUnknown,

    /// <summary>载体不支持该图元（已剔除）。</summary>
    PlanUnsupported,

    /// <summary>载体以模拟方式支持该图元（保留并记账）。</summary>
    PlanEmulated,

    /// <summary>材质已回退到 fallback。</summary>
    PlanMaterialDegraded,

    /// <summary>载体未声明能力（按不支持处理，可见）。</summary>
    PlanCarrierUndeclared,

    /// <summary>层值域超出该通道能力（已剔除并降级）。</summary>
    PlanValueOutOfDomain,

    /// <summary>surface 程序未装配。</summary>
    PlanProgramUnavailable,

    // ---- 载体能力 / 背景采样契约（参数级） ----

    /// <summary>背景采样契约缺失（无采样集合/裁剪/版本/冻结时刻）。</summary>
    BackdropScopeUndeclared,

    /// <summary>背景采样集含自身（自反馈）。</summary>
    BackdropScopeSelfFeedback,

    /// <summary>载体无法枚举采样集合（CSS 层叠上下文），显式降级。</summary>
    BackdropScopeUnenumerable,

    /// <summary>同一计划在两个载体上的不变量结论不一致。</summary>
    CarrierVisualDivergence,

    // ---- 判定码（前缀 + 参数化后缀；唯一文本化点 = <see cref="SurfaceReasonCode"/>） ----

    /// <summary><c>contract-slot-not-glass:&lt;slot&gt;</c>：契约判该槽在该载体上非玻璃（**聚合码**：不含 NonGlass / CarrierUnmet / 未兑现的细分）。</summary>
    SlotNotGlass,

    /// <summary><c>glass-emulated:&lt;channel&gt;</c>：该槽按声明是玻璃面，但本通道只能染色近似（如 <c>property-face</c>）。</summary>
    GlassEmulated,

    /// <summary><c>carrier-unmet:&lt;capability&gt;</c>：载体**不兑现**某个已声明的图元（如 <c>backdrop</c>）。语义 = Unmet。</summary>
    CarrierUnmet,

    /// <summary><c>carrier-degraded:&lt;capability&gt;</c>：载体**以 emulated 方式兑现**已声明图元。语义 = Degraded，不是违例。</summary>
    /// <remarks>与 <see cref="CarrierUnmet"/> 分码是硬约束：二者曾被合并为同一码，
    /// 导致「已准入」被计入未兑现清单（18 条假 carrier-unmet）。码是身份，不承载状态。</remarks>
    CarrierDegraded,

    /// <summary><c>glass-optics-degraded:&lt;key&gt;=&lt;actual&gt;</c>：档位不变，只摘掉依赖背板像素/载体算力的光学项。</summary>
    OpticsDegraded,

    /// <summary><c>contract-backdrop-structural-exception:&lt;slot&gt;:&lt;profile&gt;:&lt;material&gt;:&lt;reason&gt;</c>：例外槽声明了 backdrop（越界判红）。</summary>
    BackdropStructuralException,

    /// <summary><c>contract-declared-not-delivered</c>：档级要求了、本档声明/层栈没兑现（槽裁决 NotDelivered）。</summary>
    DeclaredNotDelivered,

    /// <summary><c>contract-consumed-not-declared</c>：层栈有 backdrop 但意图没声明（槽裁决 Undeclared）。</summary>
    ConsumedNotDeclared,

    /// <summary><c>property-contract-missing</c>：属性通道契约缺失（不回落到 draw 契约）。</summary>
    PropertyContractMissing,

    /// <summary><c>declaration:&lt;verdict&gt;</c>：槽裁决是「声明未兑现 / 被消费未声明」。</summary>
    Declaration,

    /// <summary><c>family-unregistered</c>：控件族未登记（无材质槽）。</summary>
    FamilyUnregistered,

    /// <summary><c>slot-unclaimed:&lt;slot&gt;</c>：族声明的槽不在裁决表内。</summary>
    SlotUnclaimed,

    /// <summary><c>face-unsupported</c>：属性面没有可用的不透明落笔。</summary>
    FaceUnsupported,

    /// <summary><c>base-not-bitmap</c>：底图内容的运行时类型不是 <c>Bitmap</c>（不猜内容）。</summary>
    BaseNotBitmap,

    /// <summary><c>material-missing:&lt;code&gt;:&lt;slot&gt;</c>：槽材质解析不出（不外推全局材质兜底）。</summary>
    MaterialMissing,

    /// <summary><c>frame-edge:&lt;reason&gt;</c>：边绘制侧给出的原因（不替代材质审计）。</summary>
    FrameEdge,

    /// <summary><c>cpu-render-failed:&lt;exception&gt;</c>：CPU 后端落笔抛异常。</summary>
    CpuRenderFailed,

    // ---- 兜底 ----

    /// <summary>旧文本里的码不在受控词内（原文进降级的 Detail，码落到本值）。</summary>
    Unspecified,
}

/// <summary>
/// <see cref="SurfaceReason"/> → 稳定字符串码（**唯一映射点**）。
/// <para>写方向只有 <see cref="Of"/>；读方向只有 <see cref="TryParse"/>（含旧拼写别名）。</para>
/// <para>码内禁含 <see cref="Separator"/>：加载期自检，违反即抛，避免「字段内混入分隔符」再次发生。</para>
/// </summary>
public static class SurfaceReasonCode
{
    /// <summary>降级文本的字段分隔符（码 / 主体 / 细节三段；码与主体由本类保证不含它）。</summary>
    public const char Separator = ':';

    /// <summary>载体能力图元词：<c>backdrop</c>（<c>carrier-unmet</c> 的后缀）。</summary>
    public const string CapabilityBackdrop = "backdrop";

    /// <summary>写面通道词：<c>property-face</c>（<c>glass-emulated</c> 的后缀）。</summary>
    public const string ChannelPropertyFace = "property-face";

    private static readonly IReadOnlyDictionary<string, SurfaceReason> ByCode = BuildIndex();

    /// <summary>参数化码（完整文本 = <see cref="Of"/> 的前缀 + <see cref="Separator"/> + 受控后缀）。</summary>
    private static readonly SurfaceReason[] Parameterized =
    {
        SurfaceReason.SlotNotGlass,
        SurfaceReason.GlassEmulated,
        SurfaceReason.CarrierUnmet,
        // carrier-degraded 是产码方（SurfaceCapabilityContract）实际写出的参数化码；
        // 漏登记会让 TryParse("carrier-degraded:<cap>") 失败并被降级为 Unspecified。
        SurfaceReason.CarrierDegraded,
        SurfaceReason.OpticsDegraded,
        SurfaceReason.TierClamped,
        SurfaceReason.TierUnavailable,
        SurfaceReason.GlassLookUndeclared,
        SurfaceReason.BackdropStructuralException,
        SurfaceReason.Declaration,
        SurfaceReason.SlotUnclaimed,
        SurfaceReason.MaterialMissing,
        SurfaceReason.FrameEdge,
        SurfaceReason.CpuRenderFailed,
    };

    private static readonly HashSet<SurfaceReason> ParameterizedSet = new(Parameterized);

    private static readonly string[] ParameterizedPrefixText = BuildPrefixes();

    /// <summary>全部受控文本码（裸码 + 参数化前缀；<see cref="SurfaceReason.None"/> 不计）。门禁/脚本对拍用。</summary>
    public static readonly IReadOnlyList<string> All = BuildAll();

    /// <summary>参数化码前缀（其完整文本只允许由本类格式化，禁调用方自拼）。</summary>
    public static readonly IReadOnlyList<string> ParameterizedPrefixes = ParameterizedPrefixText;

    /// <summary>取稳定码（<see cref="SurfaceReason.None"/> ⇒ 空串，便于日志省略）。</summary>
    public static string Of(SurfaceReason reason) => reason switch
    {
        SurfaceReason.None => string.Empty,
        SurfaceReason.PortMissing => "port-missing",
        SurfaceReason.PortNotReady => "port-not-ready",
        SurfaceReason.PortCallException => "port-call-exception",
        SurfaceReason.PortEmpty => "port-empty",
        SurfaceReason.ResponseParseError => "response-parse-error",
        SurfaceReason.ItemOverflow => "item-overflow",
        SurfaceReason.NoPixels => "no-pixels",
        SurfaceReason.PixelsUnreadable => "pixels-unreadable",
        SurfaceReason.EngineFrameMissing => "engine-frame-missing",
        SurfaceReason.BackdropUnavailable => "backdrop-unavailable",
        SurfaceReason.BackdropPending => "backdrop-pending",
        SurfaceReason.BackdropNotRequested => "backdrop-not-requested",
        SurfaceReason.FrameViewUnavailable => "surface-frame-view-unavailable",
        SurfaceReason.FrameRefreshFailed => "surface-refresh-failed",
        SurfaceReason.DecorUndeclared => "decor-undeclared",
        SurfaceReason.BackendMissing => "backend-missing",
        SurfaceReason.ShadowDegraded => "shadow-degraded",
        SurfaceReason.PageFieldUnavailable => "page-field-unavailable",
        SurfaceReason.ComposeSkipped => "compose-skipped",
        SurfaceReason.CardFaceFallback => "card-face-fallback",
        SurfaceReason.CardFaceShortCircuit => "card-face-short-circuit",
        SurfaceReason.CardFaceMissing => "card-face-missing",
        SurfaceReason.LayeredBackdropAbsent => "layered-backdrop-absent",
        SurfaceReason.LayeredBackdropHole => "layered-backdrop-hole",
        SurfaceReason.LayeredBackdropDegraded => "layered-backdrop-degraded",
        SurfaceReason.LayeredBackdropException => "layered-backdrop-exception",
        SurfaceReason.VolumeFrameSourceMissing => "volume-frame-source-missing",
        SurfaceReason.InheritedFaceUnderVolume => "inherited-face-under-volume",
        SurfaceReason.FieldWriteFailed => "field-write-failed",
        SurfaceReason.OpticalCommitFailed => "optical-commit-failed",
        SurfaceReason.GlassUnsupported => "glass-unsupported",
        SurfaceReason.GlassUndeclared => "glass-undeclared",
        SurfaceReason.GlassLookUndeclared => "glass-look-undeclared",
        SurfaceReason.TierUnavailable => "tier-unavailable",
        SurfaceReason.TierClamped => "tier-clamped",
        SurfaceReason.BlurClamped => "blur-clamped",
        SurfaceReason.CompositionMissing => "composition-missing",
        SurfaceReason.LightStale => "light-stale",
        SurfaceReason.LightSourceFailed => "light-source-failed",
        SurfaceReason.LightUnavailable => "light-unavailable",
        SurfaceReason.StageOrphan => "stage-orphan",
        SurfaceReason.PlanLayerUnknown => "layer-unknown",
        SurfaceReason.PlanUnsupported => "unsupported",
        SurfaceReason.PlanEmulated => "emulated",
        SurfaceReason.PlanMaterialDegraded => "material-degraded",
        SurfaceReason.PlanCarrierUndeclared => "carrier-undeclared",
        SurfaceReason.PlanValueOutOfDomain => "value-out-of-domain",
        SurfaceReason.PlanProgramUnavailable => "program-unavailable",
        SurfaceReason.BackdropScopeUndeclared => "backdrop-scope-undeclared",
        SurfaceReason.BackdropScopeSelfFeedback => "backdrop-scope-self-feedback",
        SurfaceReason.BackdropScopeUnenumerable => "backdrop-scope-unenumerable",
        SurfaceReason.CarrierVisualDivergence => "carrier-visual-divergence",
        SurfaceReason.SlotNotGlass => "contract-slot-not-glass",
        SurfaceReason.GlassEmulated => "glass-emulated",
        SurfaceReason.CarrierUnmet => "carrier-unmet",
        SurfaceReason.CarrierDegraded => "carrier-degraded",
        SurfaceReason.OpticsDegraded => "glass-optics-degraded",
        SurfaceReason.BackdropStructuralException => "contract-backdrop-structural-exception",
        SurfaceReason.DeclaredNotDelivered => "contract-declared-not-delivered",
        SurfaceReason.ConsumedNotDeclared => "contract-consumed-not-declared",
        SurfaceReason.PropertyContractMissing => "property-contract-missing",
        SurfaceReason.Declaration => "declaration",
        SurfaceReason.FamilyUnregistered => "family-unregistered",
        SurfaceReason.SlotUnclaimed => "slot-unclaimed",
        SurfaceReason.FaceUnsupported => "face-unsupported",
        SurfaceReason.BaseNotBitmap => "base-not-bitmap",
        SurfaceReason.MaterialMissing => "material-missing",
        SurfaceReason.FrameEdge => "frame-edge",
        SurfaceReason.CpuRenderFailed => "cpu-render-failed",
        SurfaceReason.Unspecified => "unspecified",
        _ => reason.ToString(),
    };

    /// <summary>稳定码 → 受控词（含旧拼写别名；未入词表 ⇒ false）。</summary>
    /// <param name="code">码文本（不含分隔符之后的细节）。</param>
    /// <param name="reason">受控词。</param>
    public static bool TryParse(string? code, out SurfaceReason reason)
    {
        reason = SurfaceReason.None;
        if (string.IsNullOrWhiteSpace(code)) return false;
        var trimmed = code.Trim();

        // 引擎探针族按前缀归并（表里只有 engine.probe.*）。
        if (trimmed.StartsWith("engine.probe.", StringComparison.Ordinal))
        {
            reason = SurfaceReason.FrameRefreshFailed;
            return true;
        }

        // 参数化码：只允许「已登记的参数化前缀 + 分隔符 + 受控后缀」。
        var cut = trimmed.IndexOf(Separator);
        if (cut > 0
            && ByCode.TryGetValue(trimmed[..cut], out reason)
            && ParameterizedSet.Contains(reason))
        {
            return true;
        }

        return ByCode.TryGetValue(trimmed, out reason);
    }

    // ---- 参数化码的唯一格式化面（禁调用方自拼前缀） ----

    /// <summary><c>contract-slot-not-glass:&lt;slot&gt;</c>（聚合码：契约判该槽非玻璃）。</summary>
    public static string SlotNotGlass(string slot) => ParameterizedCode(SurfaceReason.SlotNotGlass, slot);

    /// <summary><c>glass-emulated:&lt;channel&gt;</c>（声明要玻璃，本通道只能染色近似）。</summary>
    public static string GlassEmulated(string channel) => ParameterizedCode(SurfaceReason.GlassEmulated, channel);

    /// <summary><c>carrier-unmet:&lt;capability&gt;</c>（载体不兑现某图元；语义 = Unmet）。</summary>
    public static string CarrierUnmet(string capability) => ParameterizedCode(SurfaceReason.CarrierUnmet, capability);

    /// <summary><c>carrier-degraded:&lt;capability&gt;</c>（载体以 emulated 兑现；语义 = Degraded，不是违例）。</summary>
    public static string CarrierDegraded(string capability) => ParameterizedCode(SurfaceReason.CarrierDegraded, capability);

    /// <summary><c>tier-clamped:&lt;key&gt;=&lt;actual&gt;</c>（档位被某键扣减）。</summary>
    public static string TierClamped(string key, string actual) => ParameterizedCode(SurfaceReason.TierClamped, key + "=" + actual);

    /// <summary><c>tier-clamped:&lt;key&gt;</c>（无扣减键时落到声明键本身）。</summary>
    public static string TierClamped(string key) => ParameterizedCode(SurfaceReason.TierClamped, key);

    /// <summary><c>tier-unavailable:&lt;composition&gt;/&lt;backdrop&gt;</c>（合成/背景源无可达档）。</summary>
    public static string TierUnavailable(string composition, string backdrop)
        => ParameterizedCode(SurfaceReason.TierUnavailable, composition + "/" + backdrop);

    /// <summary><c>glass-look-undeclared:&lt;tier&gt;</c>（该档形态未声明）。</summary>
    public static string GlassLookUndeclared(string tier) => ParameterizedCode(SurfaceReason.GlassLookUndeclared, tier);

    /// <summary><c>declaration:&lt;verdict&gt;</c>（声明未兑现 / 被消费未声明）。</summary>
    public static string Declaration(string verdict) => ParameterizedCode(SurfaceReason.Declaration, verdict);

    /// <summary><c>slot-unclaimed:&lt;slot&gt;</c>（族声明的槽不在裁决表内）。</summary>
    public static string SlotUnclaimed(string slot) => ParameterizedCode(SurfaceReason.SlotUnclaimed, slot);

    /// <summary><c>contract-backdrop-structural-exception:&lt;slot&gt;:&lt;profile&gt;:&lt;material&gt;:&lt;reason&gt;</c>（例外槽越界）。</summary>
    public static string BackdropStructuralException(string slot, string profile, string material, string reason)
        => ParametricCode(SurfaceReason.BackdropStructuralException, slot, profile, material, reason);

    /// <summary><c>material-missing:&lt;code&gt;:&lt;slot&gt;</c>（槽内无空槽时第二段记 <c>-</c>）。</summary>
    public static string MaterialMissing(string code, string slot)
        => ParametricCode(SurfaceReason.MaterialMissing, code, slot.Length == 0 ? "-" : slot);

    /// <summary><c>frame-edge:&lt;reason&gt;</c>（边绘制侧原因）。</summary>
    public static string FrameEdge(string reason) => ParameterizedCode(SurfaceReason.FrameEdge, reason);

    /// <summary><c>cpu-render-failed:&lt;exception&gt;</c>（CPU 后端落笔异常类型名）。</summary>
    public static string CpuRenderFailed(string exceptionName)
        => ParameterizedCode(SurfaceReason.CpuRenderFailed, exceptionName);

    /// <summary><c>glass-optics-degraded:&lt;key&gt;=&lt;actual&gt;</c>（档位不变，只摘光学项；值域封闭）。</summary>
    public static string OpticsDegraded(SurfaceOpticsDegradeKey key, string actual)
    {
        var keyText = OpticsDegradeKeyText(key);
        if (!OpticsDegradeValues.TryGetValue(key, out var allowed) || Array.IndexOf(allowed, actual) < 0)
        {
            throw new ArgumentException(
                $"光学降级值不在受控词内：'{actual}'（{keyText} 允许 {string.Join("|", allowed ?? Array.Empty<string>())}）",
                nameof(actual));
        }

        return ParameterizedCode(SurfaceReason.OpticsDegraded, keyText + "=" + actual);
    }

    /// <summary><c>glass-optics-degraded</c> 判定键的文本（唯一映射点）。</summary>
    public static string OpticsDegradeKeyText(SurfaceOpticsDegradeKey key) => key switch
    {
        SurfaceOpticsDegradeKey.BackdropContent => "backdrop.content",
        SurfaceOpticsDegradeKey.CarrierCompute => "carrier.compute",
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "未登记的光学降级键"),
    };

    /// <summary>背板逐层事实键（k=v；值域由 <see cref="PageFieldText"/> 封闭）。</summary>
    public const string PageFieldKey = "pagefield";

    /// <summary><c>pagefield</c> 的值域（受控四态；禁新增自由文本）。</summary>
    public static string PageFieldText(SurfacePageFieldState state) => state switch
    {
        SurfacePageFieldState.Applied => "applied",
        SurfacePageFieldState.Absent => "absent",
        SurfacePageFieldState.NoHost => "no-host",
        SurfacePageFieldState.SizeMismatch => "size-mismatch",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "未登记的页场状态"),
    };

    /// <summary><c>carrier-visual-divergence</c> 的 Detail 词（两条路径同名档位不同像素的逐项事实）。</summary>
    public static string CarrierDivergenceText(SurfaceCarrierDivergence reason) => reason switch
    {
        SurfaceCarrierDivergence.CpuNoRefract => "cpu-no-refract",
        SurfaceCarrierDivergence.CpuNoDispersion => "cpu-no-dispersion",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "未登记的载体视觉分歧项"),
    };

    private static readonly IReadOnlyDictionary<SurfaceOpticsDegradeKey, string[]> OpticsDegradeValues =
        new Dictionary<SurfaceOpticsDegradeKey, string[]>
        {
            [SurfaceOpticsDegradeKey.BackdropContent] = new[] { "Empty", "Flat" },
            // 值域与 Plate 的 SurfaceGlassCompute 同词：每个兑现视图都可能有一项被摘。
            [SurfaceOpticsDegradeKey.CarrierCompute] = new[] { "cpu", "engine", "css" },
        };

    private static string ParameterizedCode(SurfaceReason reason, string subject)
        => Of(reason) + Separator + Require(subject, nameof(subject));

    private static string ParametricCode(SurfaceReason reason, params string[] parts)
    {
        var builder = new System.Text.StringBuilder(Of(reason));
        for (var index = 0; index < parts.Length; index++)
        {
            builder.Append(Separator).Append(Require(parts[index], "parts[" + index + "]"));
        }

        return builder.ToString();
    }

    private static string Require(string subject, string paramName)
    {
        if (string.IsNullOrWhiteSpace(subject))
        {
            throw new ArgumentException("参数化原因码的后缀不得为空", paramName);
        }

        if (subject.IndexOf(Separator) >= 0)
        {
            throw new ArgumentException(
                $"参数化原因码的后缀不得含分隔符 '{Separator}'：'{subject}'", paramName);
        }

        return subject;
    }

    private static string[] BuildPrefixes()
    {
        var list = new List<string>(Parameterized.Length);
        foreach (var reason in Parameterized)
        {
            list.Add(Of(reason));
        }

        return list.ToArray();
    }

    private static string[] BuildAll()
    {
        var values = Enum.GetValues<SurfaceReason>();
        var list = new List<string>(values.Length);
        foreach (var value in values)
        {
            var code = Of(value);
            if (code.Length > 0) list.Add(code);
        }

        return list.ToArray();
    }

    private static IReadOnlyDictionary<string, SurfaceReason> BuildIndex()
    {
        var map = new Dictionary<string, SurfaceReason>(StringComparer.Ordinal);
        foreach (var reason in Enum.GetValues<SurfaceReason>())
        {
            var code = Of(reason);
            if (code.Length == 0) continue;
            Add(map, code, reason);
        }

        // 旧拼写别名：只用于读（同一概念曾有两套拼写）。
        Add(map, "surface.decor.undeclared", SurfaceReason.DecorUndeclared);
        // "engine-frame-unavailable" 的唯一生产方是**光读取**（SurfaceLightReader / WinFormsLightSource），
        // 它表达「没有光帧」，不是「引擎帧缺失」：旧映射到 EngineFrameMissing 会让 composed 行出现
        // 「backend=engine, engineReady=true, EngineFrameMissing=1」的自相矛盾。光帧缺失归 LightUnavailable。
        Add(map, "engine-frame-unavailable", SurfaceReason.LightUnavailable);
        // 细分码（同一「光帧缺失」概念，按引擎会话态拆因）：仍归 LightUnavailable，
        // 避免 composed 行把「引擎没起来」误记成 EngineFrameMissing（自相矛盾：backend=engine, engineReady=true）。
        // 新拼写带 light- 前缀：本通道的「engine」是光采样引擎，与帧合成 engineReady 不是同一事实；
        // 旧拼写保留为读侧别名，历史日志仍可判读。
        Add(map, "light-engine-not-started", SurfaceReason.LightUnavailable);
        Add(map, "light-engine-frame-not-published", SurfaceReason.LightUnavailable);
        Add(map, "engine-not-started", SurfaceReason.LightUnavailable);
        Add(map, "engine-frame-not-published", SurfaceReason.LightUnavailable);

        // 引擎故障码（状态机线 WireCodes → 框架受控词；拼写按该线的表，不改）。
        Add(map, "engine.contract.drift", SurfaceReason.ResponseParseError);
        Add(map, "engine.request.parse-error", SurfaceReason.ResponseParseError);
        Add(map, "engine.shader.compile", SurfaceReason.FrameRefreshFailed);
        Add(map, "engine.shader.layout", SurfaceReason.FrameRefreshFailed);
        Add(map, "engine.shader.constant-buffer", SurfaceReason.FrameRefreshFailed);
        Add(map, "engine.device.removed", SurfaceReason.FrameRefreshFailed);
        Add(map, "engine.device.reset", SurfaceReason.FrameRefreshFailed);
        Add(map, "engine.device.hung", SurfaceReason.FrameRefreshFailed);
        Add(map, "engine.device.driver-internal", SurfaceReason.FrameRefreshFailed);
        Add(map, "engine.device.unsupported", SurfaceReason.FrameRefreshFailed);
        Add(map, "engine.argument.invalid", SurfaceReason.FrameRefreshFailed);
        Add(map, "engine.target.invalid", SurfaceReason.FrameRefreshFailed);
        Add(map, "engine.resource.create", SurfaceReason.FrameRefreshFailed);
        Add(map, "engine.backdrop.unavailable", SurfaceReason.BackdropUnavailable);
        Add(map, "engine.backdrop.size-invalid", SurfaceReason.LayeredBackdropDegraded);
        Add(map, "engine.ipc.unavailable", SurfaceReason.FrameRefreshFailed);
        Add(map, "engine.input.header-mismatch", SurfaceReason.FrameRefreshFailed);
        Add(map, "engine.readback.invalid", SurfaceReason.NoPixels);
        Add(map, "engine.readback.backlog", SurfaceReason.NoPixels);
        Add(map, "engine.publish.failed", SurfaceReason.PixelsUnreadable);
        Add(map, "engine.port.missing", SurfaceReason.PortMissing);

        // 同一事实的旧拼写（契约违例侧的 contract- 前缀）：只用于读，新发射一律走 CarrierUnmet。
        Add(map, "contract-carrier-unmet", SurfaceReason.CarrierUnmet);
        return map;
    }

    private static void Add(IDictionary<string, SurfaceReason> map, string code, SurfaceReason reason)
    {
        if (code.IndexOf(Separator) >= 0)
        {
            throw new InvalidOperationException(
                $"{nameof(SurfaceReasonCode)} 受控码不得含分隔符 '{Separator}'：'{code}'（{reason}）");
        }

        if (!map.TryAdd(code, reason))
        {
            throw new InvalidOperationException(
                $"{nameof(SurfaceReasonCode)} 受控码重复：'{code}'（{reason} 与 {map[code]} 同义）");
        }
    }
}

/// <summary>
/// <c>glass-optics-degraded</c> 的判定键（封闭两值；键与值域都由 <see cref="SurfaceReasonCode.OpticsDegraded"/> 校验）。
/// </summary>
public enum SurfaceOpticsDegradeKey
{
    /// <summary><c>backdrop.content</c>：背板内容为空/平坦，依赖像素的光学项被摘（值域 <c>Empty|Flat</c>）。</summary>
    BackdropContent = 0,

    /// <summary><c>carrier.compute</c>：载体算力兑现不了该项（值域 <c>cpu|engine|css</c>，与兑现视图的计算路径同词）。</summary>
    CarrierCompute = 1,
}

/// <summary>背板 <c>pagefield</c> 层来源（封闭四态；<see cref="SurfaceReasonCode.PageFieldText"/> 是唯一文本化点）。</summary>
public enum SurfacePageFieldState
{
    /// <summary>页场已贴入 L1。</summary>
    Applied = 0,

    /// <summary>有宿主/快照但无页场。</summary>
    Absent = 1,

    /// <summary>无快照宿主（未 Ensure/已释放）。</summary>
    NoHost = 2,

    /// <summary>页场像素尺寸与客户区不一致。</summary>
    SizeMismatch = 3,
}

/// <summary><c>carrier-visual-divergence</c> 的逐项事实（封闭两值；两条路径同名档位不同像素）。</summary>
public enum SurfaceCarrierDivergence
{
    /// <summary>CPU 路径无折射。</summary>
    CpuNoRefract = 0,

    /// <summary>CPU 路径无色散。</summary>
    CpuNoDispersion = 1,
}
