#nullable enable

using System.Collections.Generic;
using Plate.HtmlViewer;
using Share.Conversation.Rendering.Surface;

namespace FrontEndDriven.HtmlViewerBridge.Surface;

/// <summary>
/// 声明主题机制的宿主端口（唯一注入点 = <see cref="SurfaceThemeRuntime.Configure"/>）。
/// <para>机制侧只知道「声明 / 计划 / 控件 / 刷新」四类能力，不知道任何宿主类型；每个成员都由宿主实现，
/// 机制侧不复制其内部实现。</para>
/// </summary>
public interface ISurfaceThemeHost
{
    /// <summary>声明指纹（绑定键的声明段；null ⇒ 未聚拢）。</summary>
    string? DeclarationFingerprint { get; }

    /// <summary>HTML 载体 id（计划解析与诊断载荷共用；机制侧不写死载体名）。</summary>
    string CarrierId { get; }

    /// <summary>取当前已解析声明；只在无参 <c>Ensure</c> 路径调用，实现方不得在 Lazy 值工厂内回读。</summary>
    (UiDeclaration? Ui, SurfaceProgramDeclaration? Surface) ReadDeclarations();

    /// <summary>载体计划解析（唯一实现留在宿主，机制侧不重建计划）。</summary>
    SurfacePlanBundle ResolvePlan(string carrier, SurfaceProgramDeclaration? surface);

    /// <summary>视口探针/失败重试挂靠的主控件名。</summary>
    string PrimaryViewerName { get; }

    /// <summary>DPI 兜底的候选控件名。</summary>
    IReadOnlyList<string> ViewerNames { get; }

    /// <summary>按名解析存活载体；未知 ⇒ null（实现方自行兜异常）。
    /// <para>声明面只认载体类型 <see cref="HtmlViewer"/>（B1）：平台控件类型不得出现在 Rendering。</para></summary>
    HtmlViewer? ResolveViewer(string name);

    /// <summary>声明帧端口注入 + 视图预热（宿主专属动作整体外置）。</summary>
    void EnsureFrameSources();

    /// <summary>WinForms 载体材质发布。</summary>
    void EnsureWinFormsSkin(SurfaceProgramDeclaration? surface);

    /// <summary>换档后失效宿主侧渲染缓存。</summary>
    void InvalidateHostCaches();

    /// <summary>提交刷新（脏标记）。</summary>
    void RequestRepaint();
}

/// <summary>声明主题机制的观测端口：每发生一个语义事件调用一次，由宿主映射到自己的诊断词表。</summary>
public interface ISurfaceThemeObserver
{
    /// <summary>按事件类型判别取值；机制侧不携带任何具体消息 id 或日志字段名。</summary>
    void OnEvent(SurfaceThemeEvent e);
}

/// <summary>语义事件基类（子类型即判别式）。</summary>
public abstract record SurfaceThemeEvent;

/// <summary>绑定完成。</summary>
/// <param name="PayloadBytes">载荷字节数（体积事实，不作内容判据）。</param>
/// <param name="UiCssBytes">UI CSS 字节数（体积事实，不作内容判据）。</param>
/// <param name="SurfaceViews">视图数。</param>
/// <param name="Skin">生效皮肤。</param>
/// <param name="MaterialSelectors">材质规则数。</param>
/// <param name="PageBackground">页底色。</param>
/// <param name="PayloadDigest">载荷内容摘要（同内容 = 同摘要；空 = 未提供）。</param>
/// <param name="UiCssDigest">UI CSS 内容摘要（同内容 = 同摘要；空 = 未提供）。</param>
public sealed record SurfaceThemeBoundEvent(
    int PayloadBytes,
    int UiCssBytes,
    int SurfaceViews,
    string Skin,
    int MaterialSelectors,
    string PageBackground,
    string PayloadDigest = "",
    string UiCssDigest = "") : SurfaceThemeEvent;

/// <summary>绑定/推送/重采样失败（阶段 + 失败事实）。</summary>
public sealed record SurfaceThemeFailedEvent(
    SurfaceThemeFailureStage Stage,
    string? Viewer,
    string Reason) : SurfaceThemeEvent;

/// <summary>失败阶段（受控词，宿主据此选自己的词表项）。</summary>
public enum SurfaceThemeFailureStage
{
    Bind = 0,
    Push = 1,
    Resample = 2,
}

/// <summary>玻璃注入判定结果（Injected=false 时 <see cref="Skip"/> 非空）。</summary>
/// <param name="Profile">生效档名（解析器对未知档静默回落 default 后，这里必须是回落后的名字）。</param>
/// <param name="RequestedProfile">请求档名（与生效档并列，回落不可见即为假绿）。</param>
public sealed record SurfaceThemeGlassEvent(
    bool Injected,
    string? Profile,
    int DeclaredMaterials,
    int BackdropLayers,
    int DeclaredBackdrop,
    SurfaceThemeGlassSkip? Skip,
    SurfaceThemeGlassCapability? Capability = null,
    IReadOnlyList<string>? SkippedLayers = null,
    string? RequestedProfile = null) : SurfaceThemeEvent;

/// <summary>玻璃诊断结论（只携带诊断词，不携带宿主类型；档位与逐项事实均取自选层与兑现表，不另算一份）。</summary>
/// <param name="DeclaredTier">
/// 声明层级 + 来源（词形，如 <c>T4/look-table</c>；来源分支见 <c>SurfaceDeclaredTier.Text</c>）。
/// <para>**未声明 ⇒ <c>undeclared/&lt;来源&gt;</c>**：没有人声明档位时不得写成 <c>T0/look-table</c>、<c>-</c> 或 <c>0</c>。</para>
/// </param>
/// <param name="EffectiveTier">生效层级（词形）。</param>
/// <param name="UnsupportedParams">CSS 路径上被载体**声明为 unsupported** 的光学项（取自兑现表的 <c>Declared</c> ∧ <c>Unsupported</c> 格）。</param>
/// <param name="ScopeKind">采样契约判别（<c>Enumerable</c> / <c>Unenumerable</c> / <c>Unavailable</c>）。</param>
/// <param name="ScopeReason">采样契约降级原因码（空 = 正常）。</param>
/// <param name="BlurApplied">本帧是否真的产出了模糊（产物派生：选层可模糊且产物里确有 backdrop-filter 规则）。</param>
/// <param name="BlurSigmaPx">选层结论的模糊半径（必须与产物里的 <c>blur(Npx)</c> 逐字相等，否则即「第二真值」）。</param>
/// <param name="BackdropRules">产物 CSS 里 <c>backdrop-filter</c> 的**规则条数**（0 = 像素上不可能有模糊，不读任何协商结论）。<para>它不是材质数：类规则 + 语义槽规则会重复计入，覆盖率请读 <see cref="SurfaceThemeGlassCapability.BackdropMaterials"/>。</para></param>
/// <param name="CapabilitySource">能力来源（<c>carrier</c> / <c>assumed:&lt;源码位置&gt;</c>；取自兑现表的 <c>DeliveryCell.Source/Evidence</c>）。</param>
/// <param name="EffectiveDeclaredTier">
/// 声明层级（纯档名，如 <c>T4</c>；未声明 ⇒ <c>undeclared</c>）。协商门删除后与 <paramref name="DeclaredTier"/> 同源，
/// 但**不带来源后缀**：字段集不变，来源由 <paramref name="DeclaredTier"/> 承载。
/// <para>选择事实，非像素事实：不得单独作为「已生效」的完成判据（<c>SEP.JudgmentCarrierStructural</c>）。</para>
/// </param>
/// <param name="Reason">
/// 选层 <c>SurfaceGlassSpec.Clamp</c> 的原因（空 = 未降级）。档位钳制时形如
/// <c>tier-clamped:composition.mode=None/T0+backdrop.kind=PageContent/T0+budget.quality=Balanced/T2-&gt;T0</c>：
/// 参与 min 的每个键 + 各自上限 + 最终选中者同列给出；预算剪模糊时追加 <c>|blur-clamped:&lt;声明σ&gt;-&gt;&lt;下发σ&gt;</c>。
/// <para>**只列真的参与判定的键**：载体未声明预算时本列不出现 <c>budget.quality</c>（缺省值不得冒充声明）。
/// 未声明档位时整列为 <c>glass-undeclared</c>，无钳制链。</para>
/// <para>逐项不可用事实在 <c>SurfaceGlassSpec.FeatureGaps</c>；本列已含完整钳位链，不再另设派生列。</para>
/// </param>
public sealed record SurfaceThemeGlassCapability(
    string DeclaredTier,
    string EffectiveTier,
    IReadOnlyList<string> UnsupportedParams,
    string ScopeKind,
    string? ScopeReason,
    bool BlurApplied = false,
    float BlurSigmaPx = 0f,
    int BackdropRules = 0,
    string CapabilitySource = "",
    string EffectiveDeclaredTier = "",
    string Reason = "")
{
    /// <summary>
    /// 真正产出 <c>backdrop-filter</c> 的**材质数**（与 <see cref="BackdropRules"/> 的规则条数分账：
    /// 同一材质会同时输出类规则与语义槽规则，故规则条数通常等于材质数的两倍）。
    /// </summary>
    public int BackdropMaterials { get; init; }
}

/// <summary>跳过原因（受控词；不携带日志文案）。</summary>
public readonly record struct SurfaceThemeGlassSkip(
    SurfaceThemeGlassSkipKind Kind,
    string? Carrier,
    string? ContractViolations);

/// <summary>玻璃跳过原因判别。</summary>
public enum SurfaceThemeGlassSkipKind
{
    SurfaceUndeclared = 0,
    NoBackdropLayer = 1,
    DeclaredWithoutBackdropLayer = 2,
}

/// <summary>推送回读判据（适用性 + 规则/命中/样本；不适用时 <see cref="MaterialRules"/>=null）。</summary>
/// <param name="Applicable">页面是否经容器壳：true/false；<c>null</c> = 回读缺键（未知，不得当成命中）。</param>
/// <param name="MaterialRules">载荷落地的材质规则数（未知 ⇒ null）。</param>
/// <param name="MaterialRuleHits">命中 DOM 的材质规则数（未知 ⇒ null）。</param>
/// <param name="MaterialSample">首条命中选择器（不可用 ⇒ 空串）。</param>
public readonly record struct SurfaceThemeReadback(
    bool? Applicable,
    int? MaterialRules,
    int? MaterialRuleHits,
    string MaterialSample);

/// <summary>主题已推送到单个存活页。</summary>
public sealed record SurfaceThemePushedEvent(
    string Viewer,
    string Signature,
    int Bytes,
    SurfaceThemeReadback Readback) : SurfaceThemeEvent;

/// <summary>装后重采样回读。</summary>
public sealed record SurfaceThemeResampledEvent(SurfaceThemeReadback Readback) : SurfaceThemeEvent;

/// <summary>补推收敛/预算耗尽。</summary>
public sealed record SurfaceThemeRetryEvent(
    SurfaceThemeRetryOutcome Outcome,
    int Attempts,
    int IntervalMs) : SurfaceThemeEvent;

/// <summary>补推终态判别。</summary>
public enum SurfaceThemeRetryOutcome
{
    Settled = 0,
    Exhausted = 1,
}

/// <summary>换档事件档与选择源不一致（观测点，不得静默）。</summary>
public sealed record SurfaceThemeProfileMismatchEvent(
    string ObservedProfile,
    string SelectedProfile) : SurfaceThemeEvent;
