#nullable enable

using System;
using System.Collections.Generic;
using Share.Conversation.Rendering.Surface.Contract;
using UiBackend;

namespace Share.Conversation.Rendering.Surface;

/// <summary>声明上限的来源（**日志可判**：同名档位不再有两种含义）。</summary>
public enum SurfaceDeclaredTierSource
{
    /// <summary>载体形态声明表的最高档（<c>appearance</c> 的 <c>glass_*</c> t0..t4）。</summary>
    LookTable = 0,

    /// <summary>用户显式档位（设置面覆盖声明表）。</summary>
    UserTier = 1,
}

/// <summary>
/// 声明上限（**唯一推导入口**）：<see cref="FromLookTable"/> / <see cref="FromUserTier"/> 是两个声明来源分支。
/// <para><b>「未声明」是一个显式状态</b>：<see cref="Tier"/> 为 <c>null</c> 表示没有任何人声明档位。
/// 它既不是 <c>T0</c>，也不是「碰巧等于某档」——调用方必须先读 <see cref="IsDeclared"/>，
/// 未声明时不得把任何推算值当声明传给选层（见 <see cref="SurfaceGlassSpec.Describe"/> 的 <c>declared=null</c> 分支）。</para>
/// <para>预算可达上限不是声明：它是选层的 <c>budget.quality</c> 键，已由 <see cref="SurfaceGlassSpec.Describe"/> 单独取 min，
/// 不得再以「声明档」的名义进入档位 reason 链。</para>
/// </summary>
public readonly record struct SurfaceDeclaredTier
{
    private SurfaceDeclaredTier(GlassTier? tier, SurfaceDeclaredTierSource source)
    {
        Tier = tier;
        Source = source;
    }

    /// <summary>声明上限（未经任何扣减）；<c>null</c> = 未声明（不是 T0）。</summary>
    public GlassTier? Tier { get; }

    /// <summary>声明来源（日志同列输出，可反推用了哪条规则）。</summary>
    public SurfaceDeclaredTierSource Source { get; }

    /// <summary>是否真的有人声明了档位（区分「声明了 T0」与「没人声明」的唯一判据）。</summary>
    public bool IsDeclared => Tier.HasValue;

    /// <summary>分支 A：形态声明表的最高档；表未声明 ⇒ <see cref="Tier"/> 为 <c>null</c>（不伪造 T0）。</summary>
    /// <param name="look">形态声明表。</param>
    public static SurfaceDeclaredTier FromLookTable(SurfaceGlassLookTable? look)
        => new(look?.HighestTier, SurfaceDeclaredTierSource.LookTable);

    /// <summary>分支 B：用户显式档位。</summary>
    /// <param name="tier">用户显式档位。</param>
    public static SurfaceDeclaredTier FromUserTier(GlassTier tier)
        => new(tier, SurfaceDeclaredTierSource.UserTier);

    /// <summary>
    /// 载体装配的**唯一推导入口**：用户显式档位优先，否则取形态声明表（两者皆无 ⇒ 未声明）。
    /// <para>HTML 载体传 <paramref name="userTier"/>=<c>null</c>（无设置面）；WinForms 传生效档覆盖。
    /// 禁在载体侧各自推导「声明档」，否则同一张表会推出两个结论。</para>
    /// </summary>
    /// <param name="userTier">用户显式档位（<c>null</c> = 未设置）。</param>
    /// <param name="look">形态声明表。</param>
    public static SurfaceDeclaredTier ForCarrier(GlassTier? userTier, SurfaceGlassLookTable? look)
        => userTier is { } tier ? FromUserTier(tier) : FromLookTable(look);

    /// <summary>日志词：声明 ⇒ <c>T4/look-table</c>；未声明 ⇒ <c>undeclared/look-table</c>（不写成 <c>-</c> / <c>0</c> / <c>T0</c>）。</summary>
    public string Text => TierText + "/" + SourceToken;

    /// <summary>纯档名（诊断双列用）：声明 ⇒ <c>T4</c>；未声明 ⇒ <c>undeclared</c>。</summary>
    public string TierText => Tier is { } tier ? tier.ToString() : "undeclared";

    private string SourceToken
        => Source == SurfaceDeclaredTierSource.LookTable ? "look-table" : "user-tier";
}

/// <summary>宿主事实的字段身份（逐字段来源记账的键）。</summary>
public enum SurfaceHostFactField
{
    /// <summary>合成能力。</summary>
    Composition = 0,

    /// <summary>背后内容源。</summary>
    Backdrop = 1,

    /// <summary>帧预算。</summary>
    Budget = 2,

    /// <summary>声明上限。</summary>
    Declared = 3,

    /// <summary>玻璃形态声明表。</summary>
    Look = 4,

    /// <summary>载体准入。</summary>
    Admission = 5,
}

/// <summary>
/// 单字段的来源层（**合并语义的唯一词表**）。
/// <para><see cref="Undeclared"/> = 基础层与覆盖层都没声明：该字段没有任何所有者，
/// 消费方必须按「未声明」处理，不得把槽内缺省值当成声明（与 <see cref="SurfaceDeclaredTier.IsDeclared"/> 同一纪律）。</para>
/// </summary>
public enum SurfaceHostFactLayer
{
    /// <summary>两层都没声明（显式回落终点）。</summary>
    Undeclared = 0,

    /// <summary>进程级基础层（装配期声明）。</summary>
    Base = 1,

    /// <summary>窗口覆盖层（运行期采集）。</summary>
    Window = 2,
}

/// <summary>
/// 一份快照的**逐字段来源位图**：合并后每个字段都能回答「这个值是基础层给的还是窗口覆盖给的」。
/// <para>默认值 = 全部 <see cref="SurfaceHostFactLayer.Undeclared"/>（不可判定 ≠ 可用）。</para>
/// </summary>
public readonly struct SurfaceHostFactLayers
{
    private readonly byte _composition;
    private readonly byte _backdrop;
    private readonly byte _budget;
    private readonly byte _declared;
    private readonly byte _look;
    private readonly byte _admission;

    private SurfaceHostFactLayers(
        SurfaceHostFactLayer composition, SurfaceHostFactLayer backdrop, SurfaceHostFactLayer budget,
        SurfaceHostFactLayer declared, SurfaceHostFactLayer look, SurfaceHostFactLayer admission)
    {
        _composition = (byte)composition;
        _backdrop = (byte)backdrop;
        _budget = (byte)budget;
        _declared = (byte)declared;
        _look = (byte)look;
        _admission = (byte)admission;
    }

    /// <summary>全部字段均为未声明（唯一缺省）。</summary>
    public static readonly SurfaceHostFactLayers Undeclared = default;

    /// <summary>按字段构造来源位图。</summary>
    public static SurfaceHostFactLayers Of(
        SurfaceHostFactLayer composition, SurfaceHostFactLayer backdrop, SurfaceHostFactLayer budget,
        SurfaceHostFactLayer declared, SurfaceHostFactLayer look, SurfaceHostFactLayer admission)
        => new(composition, backdrop, budget, declared, look, admission);

    /// <summary>取某字段的来源层。</summary>
    /// <param name="field">字段身份。</param>
    public SurfaceHostFactLayer LayerOf(SurfaceHostFactField field) => field switch
    {
        SurfaceHostFactField.Composition => (SurfaceHostFactLayer)_composition,
        SurfaceHostFactField.Backdrop => (SurfaceHostFactLayer)_backdrop,
        SurfaceHostFactField.Budget => (SurfaceHostFactLayer)_budget,
        SurfaceHostFactField.Declared => (SurfaceHostFactLayer)_declared,
        SurfaceHostFactField.Look => (SurfaceHostFactLayer)_look,
        SurfaceHostFactField.Admission => (SurfaceHostFactLayer)_admission,
        _ => SurfaceHostFactLayer.Undeclared,
    };

    /// <summary>替换某字段的来源层（合并时逐字段叠加）。</summary>
    /// <param name="field">字段身份。</param>
    /// <param name="layer">来源层。</param>
    public SurfaceHostFactLayers With(SurfaceHostFactField field, SurfaceHostFactLayer layer) => field switch
    {
        SurfaceHostFactField.Composition => new(
            layer, LayerOf(SurfaceHostFactField.Backdrop), LayerOf(SurfaceHostFactField.Budget),
            LayerOf(SurfaceHostFactField.Declared), LayerOf(SurfaceHostFactField.Look), LayerOf(SurfaceHostFactField.Admission)),
        SurfaceHostFactField.Backdrop => new(
            LayerOf(SurfaceHostFactField.Composition), layer, LayerOf(SurfaceHostFactField.Budget),
            LayerOf(SurfaceHostFactField.Declared), LayerOf(SurfaceHostFactField.Look), LayerOf(SurfaceHostFactField.Admission)),
        SurfaceHostFactField.Budget => new(
            LayerOf(SurfaceHostFactField.Composition), LayerOf(SurfaceHostFactField.Backdrop), layer,
            LayerOf(SurfaceHostFactField.Declared), LayerOf(SurfaceHostFactField.Look), LayerOf(SurfaceHostFactField.Admission)),
        SurfaceHostFactField.Declared => new(
            LayerOf(SurfaceHostFactField.Composition), LayerOf(SurfaceHostFactField.Backdrop), LayerOf(SurfaceHostFactField.Budget),
            layer, LayerOf(SurfaceHostFactField.Look), LayerOf(SurfaceHostFactField.Admission)),
        SurfaceHostFactField.Look => new(
            LayerOf(SurfaceHostFactField.Composition), LayerOf(SurfaceHostFactField.Backdrop), LayerOf(SurfaceHostFactField.Budget),
            LayerOf(SurfaceHostFactField.Declared), layer, LayerOf(SurfaceHostFactField.Admission)),
        SurfaceHostFactField.Admission => new(
            LayerOf(SurfaceHostFactField.Composition), LayerOf(SurfaceHostFactField.Backdrop), LayerOf(SurfaceHostFactField.Budget),
            LayerOf(SurfaceHostFactField.Declared), LayerOf(SurfaceHostFactField.Look), layer),
        _ => this,
    };
}

/// <summary>宿主合成事实快照（唯一读取面；由宿主装配期登记）。</summary>
/// <param name="Composition">合成能力。</param>
/// <param name="Backdrop">背后内容源。</param>
/// <param name="Budget">帧预算。</param>
/// <param name="Declared">声明上限 + 来源（null = 未声明）。</param>
public sealed record SurfaceHostFactsSnapshot(
    SurfaceCompositionCapability Composition,
    SurfaceTextureFrame Backdrop,
    SurfaceFrameBudget Budget,
    SurfaceDeclaredTier? Declared,
    SurfaceGlassLookTable Look)
{
    /// <summary>
    /// 本载体对本通道 <c>backdrop</c> 的准入等级（契约 <c>SurfaceCapabilityContract.BackdropAdmission</c> 的原样投影）。
    /// <para>WinForms 侧从此显式携带「supported / emulated / unsupported」，选层不再各自默认 <c>Unknown</c>。</para>
    /// </summary>
    public SurfaceBackdropAdmission Admission { get; init; }

    /// <summary>
    /// <see cref="Budget"/> 是否由宿主**真的声明**。
    /// <para><c>false</c> = 槽内预算只是推算缺省（未声明），选层不得据此生成 <c>budget.quality</c> 判据键；
    /// 需要预算的像素/引擎消费方仍可读 <see cref="Budget"/>，但日志里不得把它渲染成声明。</para>
    /// </summary>
    public bool BudgetDeclared { get; init; }

    /// <summary>
    /// 逐字段来源层（合并产物；基础层直出 = 各已声明字段记为 <see cref="SurfaceHostFactLayer.Base"/>）。
    /// <para>消费方不得自行推断「这个值是谁给的」：一律读本属性。</para>
    /// </summary>
    public SurfaceHostFactLayers Layers { get; init; } = SurfaceHostFactLayers.Undeclared;

    /// <summary>取某字段的来源层（= <see cref="Layers"/> 的按字段读取）。</summary>
    /// <param name="field">字段身份。</param>
    public SurfaceHostFactLayer LayerOf(SurfaceHostFactField field) => Layers.LayerOf(field);
}

/// <summary>
/// 窗口覆盖层（**只存覆盖字段，不存完整槽**）：每个字段只有「设置过 / 没设置过」两态，
/// 未设置的字段在读取时整份回落基础层。
/// <para>为什么不是完整槽：完整槽必然带缺省值，一旦「只写一个字段」就会把其余字段的缺省值
/// 冒充成声明（历史 glass-undeclared 的根因）。覆盖层结构上不存在半初始化槽。</para>
/// <para>写入口只允许窗口宿主调用；读取一律经 <see cref="SurfaceHostFactResolver"/>。</para>
/// </summary>
public sealed class SurfaceHostFactOverlay
{
    private SurfaceCompositionCapability? _composition;
    private SurfaceTextureFrame? _backdrop;
    private SurfaceFrameBudget? _budget;
    private bool _budgetSet;
    private bool _budgetDeclared;
    private SurfaceDeclaredTier? _declared;
    private bool _declaredSet;
    private SurfaceGlassLookTable? _look;
    private SurfaceBackdropAdmission? _admission;

    /// <summary>无任何覆盖字段（读取等价于基础层）。</summary>
    public bool IsEmpty => _composition is null && _backdrop is null && !_budgetSet && !_declaredSet
                           && _look is null && _admission is null;

    internal bool CompositionSet => _composition is not null;
    internal SurfaceCompositionCapability CompositionValue => _composition ?? SurfaceCompositionCapability.Unavailable;
    internal bool BackdropSet => _backdrop is not null;
    internal SurfaceTextureFrame BackdropValue => _backdrop ?? SurfaceTextureFrame.Unavailable;
    internal bool BudgetSet => _budgetSet;
    internal SurfaceFrameBudget BudgetValue => _budget ?? SurfaceFrameBudget.Default;
    internal bool BudgetDeclaredValue => _budgetDeclared;
    internal bool DeclaredSet => _declaredSet;
    internal SurfaceDeclaredTier? DeclaredValue => _declared;
    internal bool LookSet => _look is not null;
    internal SurfaceGlassLookTable LookValue => _look ?? SurfaceGlassLookTable.Empty;
    internal bool AdmissionSet => _admission is not null;
    internal SurfaceBackdropAdmission AdmissionValue => _admission ?? SurfaceBackdropAdmission.Unknown;

    /// <summary>覆盖合成能力（<c>null</c> ⇒ 显式不可用）。</summary>
    public void SetComposition(SurfaceCompositionCapability? composition)
        => _composition = composition ?? SurfaceCompositionCapability.Unavailable;

    /// <summary>覆盖背景源（<c>null</c> ⇒ 显式不可用）。</summary>
    public void SetBackdrop(SurfaceTextureFrame? backdrop)
        => _backdrop = backdrop ?? SurfaceTextureFrame.Unavailable;

    /// <summary>覆盖帧预算（<c>null</c> ⇒ 覆盖为「未声明」，槽内缺省值不再参与选层判据）。</summary>
    public void SetBudget(SurfaceFrameBudget? budget)
    {
        _budget = budget ?? SurfaceFrameBudget.Default;
        _budgetDeclared = budget is not null;
        _budgetSet = true;
    }

    /// <summary>覆盖声明上限（<c>null</c> ⇒ 覆盖为「未声明」，不是回落到基础层）。</summary>
    public void SetDeclared(SurfaceDeclaredTier? declared)
    {
        _declared = declared;
        _declaredSet = true;
    }

    /// <summary>覆盖玻璃形态声明表（<c>null</c> ⇒ 空表）。</summary>
    public void SetLook(SurfaceGlassLookTable? look)
        => _look = look ?? SurfaceGlassLookTable.Empty;

    /// <summary>覆盖载体准入（<c>null</c> ⇒ 覆盖为「未判定」）。</summary>
    public void SetAdmission(SurfaceBackdropAdmission? admission)
        => _admission = admission ?? SurfaceBackdropAdmission.Unknown;
}

/// <summary>
/// 宿主事实的**唯一合并点**：基础层（进程级声明）⊕ 窗口覆盖层 ⇒ 逐字段有效快照 + 来源位图。
/// <para>纪律：每个字段要么取基础层、要么取覆盖层，**不存在第三种来源**；两层都没声明 ⇒
/// <see cref="SurfaceHostFactLayer.Undeclared"/>（显式回落终点，不得用缺省值冒充）。</para>
/// <para>禁用别的实现：任何「槽存在就整槽返回」的读取都是本类出现前的旧语义（会让部分写遮蔽整槽）。</para>
/// </summary>
public static class SurfaceHostFactResolver
{
    /// <summary>合并基础层与覆盖层。</summary>
    /// <param name="baseFacts">基础层快照（进程级声明）。</param>
    /// <param name="overlay">窗口覆盖层（<c>null</c>/空 ⇒ 原样返回基础层）。</param>
    public static SurfaceHostFactsSnapshot Resolve(
        SurfaceHostFactsSnapshot baseFacts, SurfaceHostFactOverlay? overlay)
    {
        ArgumentNullException.ThrowIfNull(baseFacts);
        if (overlay is null || overlay.IsEmpty) return baseFacts;

        var layers = baseFacts.Layers;
        var composition = baseFacts.Composition;
        if (overlay.CompositionSet)
        {
            composition = overlay.CompositionValue;
            layers = layers.With(SurfaceHostFactField.Composition, SurfaceHostFactLayer.Window);
        }

        var backdrop = baseFacts.Backdrop;
        if (overlay.BackdropSet)
        {
            backdrop = overlay.BackdropValue;
            layers = layers.With(SurfaceHostFactField.Backdrop, SurfaceHostFactLayer.Window);
        }

        var budget = baseFacts.Budget;
        var budgetDeclared = baseFacts.BudgetDeclared;
        if (overlay.BudgetSet)
        {
            budget = overlay.BudgetValue;
            budgetDeclared = overlay.BudgetDeclaredValue;
            layers = layers.With(SurfaceHostFactField.Budget, SurfaceHostFactLayer.Window);
        }

        var declared = baseFacts.Declared;
        if (overlay.DeclaredSet)
        {
            declared = overlay.DeclaredValue;
            layers = layers.With(SurfaceHostFactField.Declared, SurfaceHostFactLayer.Window);
        }

        var look = baseFacts.Look;
        if (overlay.LookSet)
        {
            look = overlay.LookValue;
            layers = layers.With(SurfaceHostFactField.Look, SurfaceHostFactLayer.Window);
        }

        var admission = baseFacts.Admission;
        if (overlay.AdmissionSet)
        {
            admission = overlay.AdmissionValue;
            layers = layers.With(SurfaceHostFactField.Admission, SurfaceHostFactLayer.Window);
        }

        return baseFacts with
        {
            Composition = composition,
            Backdrop = backdrop,
            Budget = budget,
            Declared = declared,
            Look = look,
            Admission = admission,
            BudgetDeclared = budgetDeclared,
            Layers = layers,
        };
    }
}

/// <summary>
/// 宿主合成事实的**基础层**（进程级声明）：按「载体 × 视图」注册，装配入口写入，载体/Gather 只读。
/// <para>所有权：本类只拥有**声明**（装配期一次）。运行期窗口采集值属于窗口覆盖层
/// （<see cref="SurfaceHostFactOverlay"/>），两者只经 <see cref="SurfaceHostFactResolver"/> 合并；
/// 读取方不得同时直读两处再自行取舍。</para>
/// <para>跨载体不再共用一个格子：HTML 投影与 WinForms 装配各写自己的键，互不覆盖（01 文档 §4.3 的归属变更）。</para>
/// <para>兼容入口：无键重载读写 <see cref="DefaultCarrier"/> / <see cref="DefaultView"/> 槽，语义等同旧进程单槽；
/// 该兼容入口只服务既有调用点，新增写入点必须带载体与视图键。</para>
/// </summary>
public static class SurfaceHostFacts
{
    /// <summary>兼容槽的载体键（空 = 未区分载体）。</summary>
    public const string DefaultCarrier = "";

    /// <summary>兼容槽的视图键（空 = 未区分视图）。</summary>
    public const string DefaultView = "";

    private static readonly object Gate = new();

    /// <summary>载体 × 视图 → 事实槽（键 = carrier + 分隔符 + view）。</summary>
    private static readonly Dictionary<string, Slot> Slots = new(StringComparer.Ordinal);

    /// <summary>当前默认槽事实快照。</summary>
    public static SurfaceHostFactsSnapshot Current => CurrentFor(DefaultCarrier, DefaultView);

    /// <summary>指定载体/视图的事实快照（未登记 ⇒ 全显式不可用）。</summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="view">视图/窗口键。</param>
    public static SurfaceHostFactsSnapshot CurrentFor(string? carrier, string? view)
    {
        lock (Gate)
        {
            return SlotOf(carrier, view).Snapshot();
        }
    }

    /// <summary>登记指定载体/视图的合成能力（装配期一次）。</summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="view">视图/窗口键。</param>
    /// <param name="composition">合成能力（null ⇒ 显式不可用）。</param>
    public static void DeclareComposition(string? carrier, string? view, SurfaceCompositionCapability? composition)
    {
        lock (Gate)
        {
            var slot = WritableSlotOf(carrier, view);
            slot.Composition = composition ?? SurfaceCompositionCapability.Unavailable;
            slot.CompositionDeclared = true;
        }
    }

    /// <summary>登记指定载体/视图的背景源（可为空 ⇒ 显式不可用）。</summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="view">视图/窗口键。</param>
    /// <param name="backdrop">背景源。</param>
    public static void DeclareBackdrop(string? carrier, string? view, SurfaceTextureFrame? backdrop)
    {
        lock (Gate)
        {
            var slot = WritableSlotOf(carrier, view);
            slot.Backdrop = backdrop ?? SurfaceTextureFrame.Unavailable;
            slot.BackdropDeclared = true;
        }
    }

    /// <summary>登记背景源（旧类型过渡重载；指定载体/视图）。</summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="view">视图/窗口键。</param>
    /// <param name="backdrop">背景源。</param>
    public static void DeclareBackdrop(string? carrier, string? view, SurfaceBackdropFrame? backdrop)
        => DeclareBackdrop(carrier, view, backdrop is null ? null : (SurfaceTextureFrame?)backdrop.ToTextureFrame());

    /// <summary>登记指定载体/视图的帧预算（**唯一声明口**）。</summary>
    /// <para><paramref name="budget"/> 为 <c>null</c> ⇒ 本槽**没有预算声明**：槽仍保留一个进程内缺省值供
    /// 非选层消费方读取，但该值被标记为「推算」，<see cref="Glass(string?, string?)"/> 不会把它当判据键传给
    /// <see cref="SurfaceGlassSpec.Describe"/>（否则日志 reason 链会把缺省值渲染成「有人声明了 Balanced/T2」）。</para>
    /// </summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="view">视图/窗口键。</param>
    /// <param name="budget">帧预算（null ⇒ 未声明）。</param>
    public static void DeclareBudget(string? carrier, string? view, SurfaceFrameBudget? budget)
    {
        lock (Gate)
        {
            var slot = WritableSlotOf(carrier, view);
            slot.Budget = budget ?? SurfaceFrameBudget.Default;
            slot.BudgetDeclared = budget is not null;
        }
    }

    /// <summary>
    /// 登记指定载体/视图的声明上限（装配期一次）。
    /// <para>**唯一写面**：值必须由 <see cref="SurfaceDeclaredTier"/> 的声明分支产生，本方法不推档、不兜底。
    /// 读面 = <see cref="Glass(string?, string?)"/>（无覆盖参数：槽内值即选层上界；未声明则不传）。</para>
    /// </summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="view">视图/窗口键。</param>
    /// <param name="declared">声明上限 + 来源（null = 未声明）。</param>
    public static void DeclareTier(string? carrier, string? view, SurfaceDeclaredTier? declared)
    {
        lock (Gate)
        {
            var slot = WritableSlotOf(carrier, view);
            slot.Declared = declared;
            slot.DeclaredSet = true;
        }
    }

    /// <summary>登记指定载体/视图的玻璃形态声明表。</summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="view">视图/窗口键。</param>
    /// <param name="look">形态声明表（null ⇒ 空表，不再回退硬编码内置形态）。</param>
    public static void DeclareGlassLook(string? carrier, string? view, SurfaceGlassLookTable? look)
    {
        lock (Gate)
        {
            var slot = WritableSlotOf(carrier, view);
            slot.Look = look ?? SurfaceGlassLookTable.Empty;
            slot.LookDeclared = true;
        }
    }

    /// <summary>
    /// 登记指定载体/视图的契约准入结论（装配期一次）。
    /// <para>**唯一写入面**：只把契约已算好的 <see cref="SurfaceCapabilityContract.BackdropAdmission"/> 原样落进槽，
    /// 本方法不重算、不改写；选层（<see cref="Glass(string?, string?, GlassTier?)"/>）只读该结论，禁各自再解释 <c>emulated</c>。
    /// 逐槽裁决（<see cref="SurfaceCapabilityContract.SlotVerdicts"/>）仍由合成侧直接读同一份契约产物，不在此存第二份副本。</para>
    /// </summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="view">视图/窗口键。</param>
    /// <param name="contract">契约求值结果（null ⇒ 回到「未判定」= Unknown，不据此否决）。</param>
    public static void DeclareContract(string? carrier, string? view, SurfaceCapabilityContract? contract)
    {
        lock (Gate)
        {
            var slot = WritableSlotOf(carrier, view);
            slot.Admission =
                contract?.BackdropAdmission ?? SurfaceBackdropAdmission.Unknown;
            slot.AdmissionDeclared = true;
        }
    }

    /// <summary>默认槽的玻璃选层（兼容入口；内部转发到显式键）。</summary>
    public static SurfaceGlassSpec Glass() => Glass(DefaultCarrier, DefaultView);

    /// <summary>
    /// 指定载体/视图的玻璃选层（唯一计算入口；声明上限只从槽内读）。
    /// <para><b>未声明不冒充</b>：槽内声明档只在 <see cref="SurfaceDeclaredTier.IsDeclared"/> 为真时传给
    /// <see cref="SurfaceGlassSpec.Describe"/>（否则传 <c>null</c> ⇒ <c>glass-undeclared</c>，而不是「碰巧 T0」）；
    /// 预算同理，未声明的缺省值不得作为 <c>budget.quality</c> 判据键进入 reason 链。</para>
    /// </summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="view">视图/窗口键。</param>
    public static SurfaceGlassSpec Glass(string? carrier, string? view)
    {
        var facts = CurrentFor(carrier, view);
        return SurfaceContractResolver.ResolveSpec(
            facts.Composition,
            facts.Backdrop.FromTextureFrame(),
            facts.Declared is { IsDeclared: true } declared ? declared.Tier : null,
            facts.BudgetDeclared ? facts.Budget : null,
            facts.Look,
            // 契约准入是选层的第 5 个可达键（Unsupported ⇒ 扣到未达层；Emulated ⇒ 计入并记降级）。
            facts.Admission);
    }

    /// <summary>清空全部载体事实（测试/重装配；E-21）。</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            Slots.Clear();
        }
    }

    /// <summary>
    /// 清空指定载体的全部视图事实（测试/重装配；E-21）。
    /// <para>为什么按载体清：进程内可同驻多个产品（Agent 内嵌 WinForms），整表清空会让一个产品的重置
    /// 抹掉另一个产品的声明（E5）。</para>
    /// </summary>
    /// <param name="carrier">载体 id（空 ⇒ 默认载体）。</param>
    public static void ResetFor(string? carrier)
    {
        lock (Gate)
        {
            var prefix = (carrier ?? DefaultCarrier) + '\u001F';
            var keys = new List<string>();
            foreach (var key in Slots.Keys)
            {
                if (key.StartsWith(prefix, StringComparison.Ordinal)) keys.Add(key);
            }

            foreach (var key in keys) Slots.Remove(key);
        }
    }

    private static Slot SlotOf(string? carrier, string? view)
        => Slots.TryGetValue(KeyOf(carrier, view), out var slot) ? slot : new Slot();

    private static Slot WritableSlotOf(string? carrier, string? view)
    {
        var key = KeyOf(carrier, view);
        if (Slots.TryGetValue(key, out var slot)) return slot;

        slot = new Slot();
        Slots[key] = slot;
        return slot;
    }

    private static string KeyOf(string? carrier, string? view)
        => (carrier ?? DefaultCarrier) + '\u001F' + (view ?? DefaultView);

    /// <summary>单槽（缺省 = 全显式不可用；未声明不得冒充可用）。</summary>
    /// <remarks>
    /// 本槽是**基础层**：只由装配期声明写入。每字段另带「是否真的声明过」标记，
    /// 供 <see cref="Snapshot"/> 产出逐字段来源位图（未声明 ⇒ Undeclared，不是 Base）。
    /// </remarks>
    private sealed class Slot
    {
        internal SurfaceCompositionCapability Composition = SurfaceCompositionCapability.Unavailable;
        internal bool CompositionDeclared;
        internal SurfaceTextureFrame Backdrop = SurfaceTextureFrame.Unavailable;
        internal bool BackdropDeclared;
        internal SurfaceFrameBudget Budget = SurfaceFrameBudget.Default;
        /// <summary>预算是否由宿主声明（false = 槽内 Default 只是推算，不参与选层判据）。</summary>
        internal bool BudgetDeclared;
        internal SurfaceDeclaredTier? Declared;
        internal bool DeclaredSet;
        internal SurfaceGlassLookTable Look = SurfaceGlassLookTable.Empty;
        internal bool LookDeclared;
        internal SurfaceBackdropAdmission Admission = SurfaceBackdropAdmission.Unknown;
        internal bool AdmissionDeclared;

        /// <summary>逐字段来源层：声明过的字段记 <see cref="SurfaceHostFactLayer.Base"/>，其余 Undeclared。</summary>
        internal SurfaceHostFactLayers Layers => SurfaceHostFactLayers.Of(
            CompositionDeclared ? SurfaceHostFactLayer.Base : SurfaceHostFactLayer.Undeclared,
            BackdropDeclared ? SurfaceHostFactLayer.Base : SurfaceHostFactLayer.Undeclared,
            BudgetDeclared ? SurfaceHostFactLayer.Base : SurfaceHostFactLayer.Undeclared,
            DeclaredSet ? SurfaceHostFactLayer.Base : SurfaceHostFactLayer.Undeclared,
            LookDeclared ? SurfaceHostFactLayer.Base : SurfaceHostFactLayer.Undeclared,
            AdmissionDeclared ? SurfaceHostFactLayer.Base : SurfaceHostFactLayer.Undeclared);

        internal SurfaceHostFactsSnapshot Snapshot()
            => new(Composition, Backdrop, Budget, Declared, Look)
            {
                Admission = Admission,
                BudgetDeclared = BudgetDeclared,
                Layers = Layers,
            };
    }
}
