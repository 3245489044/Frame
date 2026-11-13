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

    /// <summary>窗口快照采集失败。</summary>
    WindowCaptureUnavailable,

    /// <summary>窗口帧视图声明不可用。</summary>
    FrameViewUnavailable,

    /// <summary>帧刷新失败。</summary>
    FrameRefreshFailed,

    /// <summary>装饰声明缺失。</summary>
    DecorUndeclared,

    /// <summary>surface-plan 为空或缺少载体条目。</summary>
    PlanMissing,

    /// <summary>结构角色无法确定（parent 链断裂）。</summary>
    RoleUndetermined,

    /// <summary>指针端口未就绪（光退化为「只有太阳项」，不伪造坐标）。</summary>
    PointerMissing,

    /// <summary>CPU/Engine 后端都不可用（该卡不产面，不贴旧帧）。</summary>
    BackendMissing,

    /// <summary>同帧同卡面被生产两次（双路径复发）。</summary>
    FrameDoubleProduced,

    /// <summary>阴影无法按 blur 绘制（不画，禁回退成硬边）。</summary>
    ShadowDegraded,

    // ---- 组合器自产（降级清单） ----

    /// <summary>页场未产出（装饰关闭/后端不可用；卡面照常）。</summary>
    PageFieldUnavailable,

    /// <summary>输入未变，整帧合成被前置闸跳过。</summary>
    ComposeSkipped,

    /// <summary>单卡从引擎后端回退到 CPU 后端。</summary>
    CardFaceFallback,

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

    /// <summary>窗口快照采集失败（带异常类型）。</summary>
    WindowCaptureFailed,

    /// <summary>窗口背景采集失败（带异常类型）。</summary>
    WindowBackgroundFailed,

    /// <summary>窗口快照采集重入被拒。</summary>
    CaptureReentrant,

    /// <summary>窗口背景采集重入被拒。</summary>
    WindowBackgroundReentrant,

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

    /// <summary>载体不支持声明的参数（逐项记账；声明层级已按能力矩阵重新协商）。</summary>
    ParamUnsupported,

    /// <summary>背景采样契约缺失（无采样集合/裁剪/版本/冻结时刻）。</summary>
    BackdropScopeUndeclared,

    /// <summary>背景采样集含自身（自反馈）。</summary>
    BackdropScopeSelfFeedback,

    /// <summary>采样契约版本与背景内容版本不一致。</summary>
    BackdropScopeVersionMismatch,

    /// <summary>载体无法枚举采样集合（CSS 层叠上下文），显式降级。</summary>
    BackdropScopeUnenumerable,

    /// <summary>同一计划在两个载体上的不变量结论不一致。</summary>
    CarrierVisualDivergence,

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

    private static readonly IReadOnlyDictionary<string, SurfaceReason> ByCode = BuildIndex();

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
        SurfaceReason.WindowCaptureUnavailable => "window-capture-unavailable",
        SurfaceReason.FrameViewUnavailable => "surface-frame-view-unavailable",
        SurfaceReason.FrameRefreshFailed => "surface-refresh-failed",
        SurfaceReason.DecorUndeclared => "decor-undeclared",
        SurfaceReason.PlanMissing => "plan-missing",
        SurfaceReason.RoleUndetermined => "role-undetermined",
        SurfaceReason.PointerMissing => "pointer-missing",
        SurfaceReason.BackendMissing => "backend-missing",
        SurfaceReason.FrameDoubleProduced => "frame-double-produced",
        SurfaceReason.ShadowDegraded => "shadow-degraded",
        SurfaceReason.PageFieldUnavailable => "page-field-unavailable",
        SurfaceReason.ComposeSkipped => "compose-skipped",
        SurfaceReason.CardFaceFallback => "card-face-fallback",
        SurfaceReason.CardFaceMissing => "card-face-missing",
        SurfaceReason.LayeredBackdropAbsent => "layered-backdrop-absent",
        SurfaceReason.LayeredBackdropHole => "layered-backdrop-hole",
        SurfaceReason.LayeredBackdropDegraded => "layered-backdrop-degraded",
        SurfaceReason.LayeredBackdropException => "layered-backdrop-exception",
        SurfaceReason.VolumeFrameSourceMissing => "volume-frame-source-missing",
        SurfaceReason.InheritedFaceUnderVolume => "inherited-face-under-volume",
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
        SurfaceReason.WindowCaptureFailed => "window-capture-failed",
        SurfaceReason.WindowBackgroundFailed => "window-background-failed",
        SurfaceReason.CaptureReentrant => "capture-reentrant",
        SurfaceReason.WindowBackgroundReentrant => "window-background-reentrant",
        SurfaceReason.PlanLayerUnknown => "layer-unknown",
        SurfaceReason.PlanUnsupported => "unsupported",
        SurfaceReason.PlanEmulated => "emulated",
        SurfaceReason.PlanMaterialDegraded => "material-degraded",
        SurfaceReason.PlanCarrierUndeclared => "carrier-undeclared",
        SurfaceReason.PlanValueOutOfDomain => "value-out-of-domain",
        SurfaceReason.PlanProgramUnavailable => "program-unavailable",
        SurfaceReason.ParamUnsupported => "param-unsupported",
        SurfaceReason.BackdropScopeUndeclared => "backdrop-scope-undeclared",
        SurfaceReason.BackdropScopeSelfFeedback => "backdrop-scope-self-feedback",
        SurfaceReason.BackdropScopeVersionMismatch => "scope-version-mismatch",
        SurfaceReason.BackdropScopeUnenumerable => "backdrop-scope-unenumerable",
        SurfaceReason.CarrierVisualDivergence => "carrier-visual-divergence",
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

        return ByCode.TryGetValue(trimmed, out reason);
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
