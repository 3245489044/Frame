#nullable enable

using System;
using System.Collections.Generic;
using UiBackend;

namespace Share.Conversation.Rendering.Surface;

/// <summary>声明上限的来源（**日志可判**：同名档位不再有两种含义）。</summary>
public enum SurfaceDeclaredTierSource
{
    /// <summary>载体形态声明表的最高档（HTML 载体）。</summary>
    LookTable = 0,

    /// <summary>用户显式档位优先，未设置取预算可达上限（引擎载体）。</summary>
    BudgetCeiling = 1,
}

/// <summary>
/// 声明上限（**唯一推导入口**）：<see cref="FromLookTable"/> / <see cref="FromBudgetCeiling"/> 是两个显式来源分支。
/// <para>下游只读本记录并原样落入宿主事实槽；禁在载体侧再推一次「声明档」。</para>
/// </summary>
/// <param name="Tier">声明上限（未经任何扣减）。</param>
/// <param name="Source">来源分支（日志同列输出，可反推用了哪条规则）。</param>
public readonly record struct SurfaceDeclaredTier(GlassTier Tier, SurfaceDeclaredTierSource Source)
{
    /// <summary>分支 A：声明形态表的最高档（未装配 ⇒ T0，不伪造更高档）。</summary>
    /// <param name="look">形态声明表。</param>
    public static SurfaceDeclaredTier FromLookTable(SurfaceGlassLookTable? look)
        => new(look?.HighestTier ?? GlassTier.T0, SurfaceDeclaredTierSource.LookTable);

    /// <summary>分支 B：用户显式档位优先；未设置 ⇒ 预算可达上限。</summary>
    /// <param name="userTier">用户显式档位（null = 未设置）。</param>
    /// <param name="budget">已生效的帧预算。</param>
    public static SurfaceDeclaredTier FromBudgetCeiling(GlassTier? userTier, SurfaceFrameBudget budget)
        => new(userTier ?? budget.MaxTier, SurfaceDeclaredTierSource.BudgetCeiling);

    /// <summary>日志词（如 <c>T4/look-table</c>）：档位与来源同列，不新增日志字段。</summary>
    public string Text => Tier + "/" + SourceToken;

    private string SourceToken
        => Source == SurfaceDeclaredTierSource.LookTable ? "look-table" : "budget-ceiling";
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
}

/// <summary>
/// 宿主合成事实（**唯一存储**）：按「载体 × 视图」注册，装配入口写入，载体/Gather 只读。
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

    /// <summary>登记合成能力（兼容槽；装配期一次）。</summary>
    public static void DeclareComposition(SurfaceCompositionCapability? composition)
        => DeclareComposition(DefaultCarrier, DefaultView, composition);

    /// <summary>登记指定载体/视图的合成能力（装配期一次）。</summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="view">视图/窗口键。</param>
    /// <param name="composition">合成能力（null ⇒ 显式不可用）。</param>
    public static void DeclareComposition(string? carrier, string? view, SurfaceCompositionCapability? composition)
    {
        lock (Gate)
        {
            WritableSlotOf(carrier, view).Composition = composition ?? SurfaceCompositionCapability.Unavailable;
        }
    }

    /// <summary>登记背景源（兼容槽；可为空 ⇒ 显式不可用）。</summary>
    public static void DeclareBackdrop(SurfaceTextureFrame? backdrop)
        => DeclareBackdrop(DefaultCarrier, DefaultView, backdrop);

    /// <summary>登记指定载体/视图的背景源（可为空 ⇒ 显式不可用）。</summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="view">视图/窗口键。</param>
    /// <param name="backdrop">背景源。</param>
    public static void DeclareBackdrop(string? carrier, string? view, SurfaceTextureFrame? backdrop)
    {
        lock (Gate)
        {
            WritableSlotOf(carrier, view).Backdrop = backdrop ?? SurfaceTextureFrame.Unavailable;
        }
    }

    /// <summary>登记背景源（旧类型过渡重载；兼容槽）。</summary>
    public static void DeclareBackdrop(SurfaceBackdropFrame? backdrop)
        => DeclareBackdrop(backdrop is null ? null : (SurfaceTextureFrame?)backdrop.ToTextureFrame());

    /// <summary>登记背景源（旧类型过渡重载；指定载体/视图）。</summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="view">视图/窗口键。</param>
    /// <param name="backdrop">背景源。</param>
    public static void DeclareBackdrop(string? carrier, string? view, SurfaceBackdropFrame? backdrop)
        => DeclareBackdrop(carrier, view, backdrop is null ? null : (SurfaceTextureFrame?)backdrop.ToTextureFrame());

    /// <summary>登记帧预算（兼容槽）。</summary>
    public static void DeclareBudget(SurfaceFrameBudget? budget)
        => DeclareBudget(DefaultCarrier, DefaultView, budget);

    /// <summary>登记指定载体/视图的帧预算。</summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="view">视图/窗口键。</param>
    /// <param name="budget">帧预算（null ⇒ 缺省预算）。</param>
    public static void DeclareBudget(string? carrier, string? view, SurfaceFrameBudget? budget)
    {
        lock (Gate)
        {
            WritableSlotOf(carrier, view).Budget = budget ?? SurfaceFrameBudget.Default;
        }
    }

    /// <summary>登记声明上限（兼容槽；null = 未声明）。</summary>
    /// <param name="declared">声明上限 + 来源。</param>
    public static void DeclareTier(SurfaceDeclaredTier? declared)
        => DeclareTier(DefaultCarrier, DefaultView, declared);

    /// <summary>
    /// 登记指定载体/视图的声明上限（装配期一次）。
    /// <para>**唯一写面**：值必须由 <see cref="SurfaceDeclaredTier"/> 的显式来源分支产生，本方法不推档。
    /// 读面 = <see cref="Glass(string?, string?)"/>（无覆盖参数：槽内值即选层上界）。</para>
    /// </summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="view">视图/窗口键。</param>
    /// <param name="declared">声明上限 + 来源（null = 未声明）。</param>
    public static void DeclareTier(string? carrier, string? view, SurfaceDeclaredTier? declared)
    {
        lock (Gate)
        {
            WritableSlotOf(carrier, view).Declared = declared;
        }
    }

    /// <summary>登记玻璃形态声明表（兼容槽；null ⇒ 空表，选层显式判「未声明」）。</summary>
    public static void DeclareGlassLook(SurfaceGlassLookTable? look)
        => DeclareGlassLook(DefaultCarrier, DefaultView, look);

    /// <summary>登记指定载体/视图的玻璃形态声明表。</summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="view">视图/窗口键。</param>
    /// <param name="look">形态声明表（null ⇒ 空表，不再回退硬编码内置形态）。</param>
    public static void DeclareGlassLook(string? carrier, string? view, SurfaceGlassLookTable? look)
    {
        lock (Gate)
        {
            WritableSlotOf(carrier, view).Look = look ?? SurfaceGlassLookTable.Empty;
        }
    }

    /// <summary>登记能力契约结论（兼容槽；装配期一次）。</summary>
    public static void DeclareContract(SurfaceCapabilityContract? contract)
        => DeclareContract(DefaultCarrier, DefaultView, contract);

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
            WritableSlotOf(carrier, view).Admission =
                contract?.BackdropAdmission ?? SurfaceBackdropAdmission.Unknown;
        }
    }

    /// <summary>默认槽的玻璃选层（兼容入口；内部转发到显式键）。</summary>
    public static SurfaceGlassSpec Glass() => Glass(DefaultCarrier, DefaultView);

    /// <summary>指定载体/视图的玻璃选层（唯一计算入口；声明上限只从槽内读）。</summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="view">视图/窗口键。</param>
    public static SurfaceGlassSpec Glass(string? carrier, string? view)
    {
        var facts = CurrentFor(carrier, view);
        return SurfaceGlassSpec.Clamp(
            facts.Composition,
            facts.Backdrop.FromTextureFrame(),
            facts.Declared?.Tier,
            facts.Budget,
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
    private sealed class Slot
    {
        internal SurfaceCompositionCapability Composition = SurfaceCompositionCapability.Unavailable;
        internal SurfaceTextureFrame Backdrop = SurfaceTextureFrame.Unavailable;
        internal SurfaceFrameBudget Budget = SurfaceFrameBudget.Default;
        internal SurfaceDeclaredTier? Declared;
        internal SurfaceGlassLookTable Look = SurfaceGlassLookTable.Empty;
        internal SurfaceBackdropAdmission Admission = SurfaceBackdropAdmission.Unknown;

        internal SurfaceHostFactsSnapshot Snapshot()
            => new(Composition, Backdrop, Budget, Declared, Look) { Admission = Admission };
    }
}
