#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Modules.CapabilityResolution;
using SurfacePaint.Contracts;
using UiBackend;

namespace Share.Conversation.Rendering.Surface;

/// <summary>某语义槽在「玻璃」这件事上的判定结论（由声明事实 + 载体能力三态推导，非人工登记）。</summary>
public enum SurfaceGlassVerdict
{
    /// <summary>声明承接 + 层栈交付 + 载体可兑现：本槽可以是玻璃面。</summary>
    Glass = 0,

    /// <summary>非玻璃面：<c>decor</c> 显式不含 <c>backdrop</c> 且层栈无 <c>backdrop</c> 层（显式标注，不是漏写）。</summary>
    NonGlass = 1,

    /// <summary>声明了 <c>backdrop</c> 但层栈没有：声明未兑现（红）。</summary>
    NotDelivered = 2,

    /// <summary>层栈有 <c>backdrop</c> 但 <c>decor</c> 没写：被消费的能力未声明（红）。</summary>
    Undeclared = 3,

    /// <summary>声明与实现齐备，但该载体/该结构槽做不到真 backdrop（不兑现，或槽不承接）⇒ 本槽在该载体上不是玻璃。</summary>
    CarrierUnmet = 4,
}

/// <summary>单槽玻璃判定（判定表的一行；所有字段都是可复算的声明/能力事实）。</summary>
/// <param name="Slot">语义槽。</param>
/// <param name="MaterialId">解析后的材质 id。</param>
/// <param name="StructuralCapacity">该槽是否在结构槽表中且承接 <c>backdrop</c>（叶子槽恒 false）。</param>
/// <param name="DeclaresBackdrop">该槽是否被玻璃意图（<c>glass_intent</c> ⊕ 档级 <c>values.glass</c> ⊕ 例外表）判为玻璃。</param>
/// <param name="DeliversBackdrop">层栈是否真有 <c>backdrop</c> 层。</param>
/// <param name="Verdict">判定结论。</param>
public sealed record SurfaceSlotVerdict(
    string Slot,
    string MaterialId,
    bool StructuralCapacity,
    bool DeclaresBackdrop,
    bool DeliversBackdrop,
    SurfaceGlassVerdict Verdict);

/// <summary>结构槽：区域主容器的语义槽 + 该槽**可承接**的能力位（实际下界 = 本值 ∧ 档级 <c>requires</c>）。</summary>
/// <param name="Slot">语义槽（<c>host_surface</c> / <c>panel_surface</c> …）。</param>
/// <param name="Capacity">
/// 结构容量（不是「必须满」，而是「允许承接」）。契约实例上的取值 = **声明投影**（见
/// <see cref="SurfaceCapabilityContract.ProjectCapacities"/>）；<see cref="SurfaceCapabilityContract.StructuralSlots"/>
/// 里的静态值只是「结构上限」，不再逐槽手写能力位。
/// </param>
public sealed record SurfaceStructuralSlot(string Slot, SurfaceDecoration Capacity);

/// <summary>
/// 能力契约（**唯一求值点**）：<c>档级 requires</c> ⊕ <c>结构槽</c> ⊕ <c>实际材质 decor/层栈</c> ⊕ <c>载体 caps</c>。
/// <para>
/// 三个方向都断言：
/// ① 声明的能力必须真的被消费——<c>requires</c> 的每一位，必须落在某个结构槽的可承接范围内，
///    且该槽材质显式声明了该位；<c>ring</c> 还要求层栈里真有 <c>specular(mode=spectral)</c> 层。
/// ② 被消费的能力必须真的被声明——材质层栈含 spectral 层却没写 <c>ring</c>，即违例。
/// ③ **载体必须真能兑现**——<c>requires</c> 的每一位要按「载体 × 通道 × 图元」查 caps；
///    判据只有一条（<see cref="SurfaceGlassAdmissionRules.AdmitsGlass"/>）：<c>supported</c>/<c>emulated</c> 兑现（后者记降级），
///    其余 ⇒ <c>carrier-unmet:&lt;capability&gt;</c> 并进入 <see cref="Unmet"/>（<see cref="EffectiveRequires"/> 降档）。
/// </para>
/// <para>
/// 另：结构槽材质必须显式写 <c>decor</c>（<c>decor=""</c> 合法 = 本面不承接装饰；根本不写 ⇒ 红）。
/// 本类不读环境/质量/温控开关，也不读 ambient：声明不满足就是红，不许静默降级。
/// 「本槽是不是玻璃面」只看 <see cref="SlotVerdicts"/>（玻璃意图 + 层栈 + 载体三事实的推导结果）。
/// 玻璃意图的单源 = 设置 <c>glass_intent</c>（档级 <c>values.glass</c> 覆盖 + 例外表）；本类不读材质
/// <c>decor</c> 里的 <c>backdrop</c>（槽不再自己投票）。缺失/非法 ⇒ <c>contract-glass-intent-*</c> 且意图恒 false。
/// </para>
/// </summary>
public sealed class SurfaceCapabilityContract
{
    /// <summary>空契约（程序未装配）：无可断言项，调用方按「未装配」自行降级。</summary>
    public static readonly SurfaceCapabilityContract Empty = new(
        string.Empty,
        SurfaceDecoration.None,
        SurfaceDecoration.None,
        string.Empty,
        string.Empty,
        SurfaceBackdropAdmission.Unknown,
        Array.Empty<SurfaceStructuralSlot>(),
        Array.Empty<SurfaceIssue>(),
        Array.Empty<SurfaceIssue>(),
        Array.Empty<SurfaceSlotVerdict>());

    private SurfaceCapabilityContract(
        string profile,
        SurfaceDecoration requires,
        SurfaceDecoration unmet,
        string carrier,
        string channel,
        SurfaceBackdropAdmission backdropAdmission,
        IReadOnlyList<SurfaceStructuralSlot> slots,
        IReadOnlyList<SurfaceIssue> violations,
        IReadOnlyList<SurfaceIssue> degradations,
        IReadOnlyList<SurfaceSlotVerdict> slotVerdicts)
    {
        Profile = profile;
        Requires = requires;
        Unmet = unmet;
        Carrier = carrier;
        Channel = channel;
        BackdropAdmission = backdropAdmission;
        Slots = slots;
        Violations = violations;
        Degradations = degradations;
        SlotVerdicts = slotVerdicts;

        // 槽名 → 裁决（**唯一读取面**）：建表时按 Ordinal 去重，消费方不再线性首命中。
        var verdictMap = new Dictionary<string, SurfaceGlassVerdict>(StringComparer.Ordinal);
        foreach (var verdict in slotVerdicts)
        {
            verdictMap.TryAdd(verdict.Slot, verdict.Verdict);
        }

        SlotVerdictMap = verdictMap;
    }

    /// <summary>被判定的外观档。</summary>
    public string Profile { get; }

    /// <summary>被对照的载体 id（本契约现在会把 <see cref="Requires"/> 逐位与该载体的 <c>caps</c> 对照）。</summary>
    public string Carrier { get; }

    /// <summary>被对照的写面通道（<c>draw</c> / <c>property</c> …；能力三态按「载体 × 通道 × 图元」求值）。</summary>
    public string Channel { get; }

    /// <summary>
    /// 载体兑现不了的 <c>requires</c> 位（**降档**结论：本档对该载体的实际承诺 = <see cref="EffectiveRequires"/>）。
    /// <para>不再允许「结构槽与材质都声明了 ⇒ 判绿」：声明只是必要条件，载体 caps 说做不到就是做不到。</para>
    /// </summary>
    public SurfaceDecoration Unmet { get; }

    /// <summary>该载体上真正可兑现的下界（<see cref="Requires"/> 扣除 <see cref="Unmet"/>）。</summary>
    public SurfaceDecoration EffectiveRequires => Requires & ~Unmet;

    /// <summary>
    /// 可兑现但只是近似的能力位（载体 caps = <c>emulated</c> 且该位允许近似）。
    /// <para>与 <see cref="Violations"/> 分开：近似是已声明事实，不是违例；但它必须是可读的，不许静默吞掉。</para>
    /// </summary>
    public IReadOnlyList<SurfaceIssue> Degradations { get; }

    /// <summary>逐槽玻璃判定（「哪些区域可以是玻璃」的唯一判定表）。</summary>
    public IReadOnlyList<SurfaceSlotVerdict> SlotVerdicts { get; }

    /// <summary>
    /// 逐槽判定的按键索引（**唯一读取面**）：槽名唯一性由建表处保证，
    /// 消费方（选层 / 合成 / 诊断）一律按键读取，禁线性首命中（首命中会掩盖重复槽）。
    /// </summary>
    public IReadOnlyDictionary<string, SurfaceGlassVerdict> SlotVerdictMap { get; }

    /// <summary>
    /// 本载体在本通道上对 <c>backdrop</c> 的兑现等级（**唯一判据结果**：能力三态→准入等级的映射只在本类做一次）。
    /// <para>下游（选层 / 合成 / 主题运行期）读本值，禁止再自行解释 <c>emulated</c>。</para>
    /// </summary>
    public SurfaceBackdropAdmission BackdropAdmission { get; }

    /// <summary>本载体在本通道上是否算「能出玻璃」（<see cref="SurfaceGlassAdmissionRules.Admits"/> 的读取面）。</summary>
    public bool AdmitsGlassBackdrop => BackdropAdmission.Admits();

    /// <summary>
    /// 能力三态 → 玻璃准入等级（**唯一映射点**）。
    /// <para>未声明载体/通道（<paramref name="known"/> = false）⇒ <see cref="SurfaceBackdropAdmission.Unknown"/>，不当作不支持。</para>
    /// </summary>
    /// <param name="state">能力三态。</param>
    /// <param name="known">该「载体 × 通道」是否已声明（可判定）。</param>
    public static SurfaceBackdropAdmission AdmissionOf(CapabilityState state, bool known)
    {
        if (!known) return SurfaceBackdropAdmission.Unknown;
        return state switch
        {
            CapabilityState.Supported => SurfaceBackdropAdmission.Supported,
            CapabilityState.Emulated => SurfaceBackdropAdmission.Emulated,
            _ => SurfaceBackdropAdmission.Unsupported,
        };
    }

    /// <summary>档级能力下界（已按 extends 链合并）。</summary>
    public SurfaceDecoration Requires { get; }

    /// <summary>参与判定的结构槽。</summary>
    public IReadOnlyList<SurfaceStructuralSlot> Slots { get; }

    /// <summary>违例（**非空即红**；受控码见 <see cref="ResolutionIssueCodes"/> 与 <c>contract-*</c> / <c>decor-undeclared</c>）。</summary>
    public IReadOnlyList<SurfaceIssue> Violations { get; }

    /// <summary>契约是否成立。</summary>
    public bool IsSatisfied => Violations.Count == 0;

    /// <summary>
    /// 声明期缺陷码（A 类；**唯一分类实现**）：这些码代表「声明缺/写错/越域」，只能在解析期判红。
    /// <para>消费方 = 装配入口的 fail-fast（<see cref="Share.SurfacePaint.Appearance.SkinAppearanceInstaller"/>）；
    /// 门禁侧清单见 <c>Baselines\Ui\DegradeReasonDisposition.psd1</c>（清册只登记，不产生第二套判定逻辑）。</para>
    /// </summary>
    private static readonly HashSet<string> DeclarationFaultCodes = new(StringComparer.Ordinal)
    {
        "decor-undeclared",
        "glass-undeclared",
        "glass-look-undeclared",
        "carrier-undeclared",
        "contract-backdrop-structural-exception",
        "contract-declared-not-delivered",
        "contract-consumed-not-declared",
        "property-contract-missing",
        "declaration",
        "slot-unclaimed",
        "tier-unavailable",
        "layer-unknown",
        "value-out-of-domain",
        "material-missing",
        "family-unregistered",
        "backdrop-scope-undeclared",
        "backdrop-scope-self-feedback",
        "program-unavailable",
        "stage-orphan",
        "volume-frame-source-missing",
    };

    /// <summary>
    /// 声明期缺陷（A 类）子集：非空 ⇒ 装配必须失败（不得降级继续出像素）。
    /// <para>分级只在这里做一次；载体不得再各自维护「哪些码算声明错」。</para>
    /// </summary>
    public IReadOnlyList<SurfaceIssue> DeclarationFaults
    {
        get
        {
            var faults = new List<SurfaceIssue>();
            foreach (var issue in Violations)
            {
                if (IsDeclarationFault(issue.Code)) faults.Add(issue);
            }

            return faults;
        }
    }

    /// <summary>
    /// 码是否属于声明期缺陷（A 类；**唯一分类判据**）。
    /// <para>用途：装配入口对契约违例与计划降级共用同一分级，禁各自再写一份码表。</para>
    /// </summary>
    /// <param name="code">受控码（可空）。</param>
    public static bool IsDeclarationFault(string? code)
        => !string.IsNullOrEmpty(code) && DeclarationFaultCodes.Contains(code!);



    /// <summary>结构上限 = 装饰位全集的并（枚举定义处新增一位即自动纳入，无需改表）。</summary>
    private static readonly SurfaceDecoration StructuralCeiling = Ceiling();

    /// <summary>
    /// 结构槽词表（**唯一来源**，原在载体侧 <c>SkinAppearanceInstaller</c>）：只列区域主容器，叶子槽不入表。
    /// <para>
    /// 这里的 <c>Capacity</c> = **结构上限**（本槽作为区域主容器可承接的全部装饰位），不是该槽的实际容量：
    /// 实际容量由声明投影得出（<see cref="ProjectCapacities"/>），因此「把某个槽改成玻璃」只需改声明里的
    /// 该槽材质（<c>decor</c> + <c>backdrop</c> 层），不需要在代码里再加一次「这个槽能不能放 backdrop」。
    /// </para>
    /// </summary>
    public static IReadOnlyList<SurfaceStructuralSlot> StructuralSlots { get; } = new[]
    {
        new SurfaceStructuralSlot(SurfaceSlotNames.HostSurface, StructuralCeiling),
        new SurfaceStructuralSlot(SurfaceSlotNames.PanelSurface, StructuralCeiling),
        new SurfaceStructuralSlot(SurfaceSlotNames.SidebarSurface, StructuralCeiling),
        new SurfaceStructuralSlot(SurfaceSlotNames.ComposerSurface, StructuralCeiling),
        new SurfaceStructuralSlot(SurfaceSlotNames.StreamSurface, StructuralCeiling),
        new SurfaceStructuralSlot(SurfaceSlotNames.RegionSurface, StructuralCeiling),
    };

    /// <summary>
    /// 参与容量投影/玻璃裁决的槽：结构槽 + **声明面实际映射过**的可玻璃叶子槽。
    /// <para>可玻璃叶子槽 = <see cref="LeafDeclarations"/> 中显式判为 <see cref="LeafBackdropRule.GlassLeaf"/> 的行
    /// （**唯一登记表**；此前另有一份 <c>GlassLeafSlots</c> 数组，同一槽名要在两处各写一次）。</para>
    /// <para>按 program 过滤是必要的：旧夹具/旧声明没有 <c>control_surface</c> 映射时不得凭空多出一个
    /// <c>contract-slot-unmapped</c> 违例（零回归），只有新档声明该槽才进入裁决。</para>
    /// </summary>
    /// <param name="program">表面程序（决定哪些可玻璃叶子槽被声明）。</param>
    /// <param name="degradations">可见化登记（可玻璃叶子槽未被任何档映射时记 <c>contract-slot-unmapped</c>，不静默跳过）。</param>
    private static IReadOnlyList<SurfaceStructuralSlot> ProjectedSlotsOf(
        SurfaceProgramDeclaration program, List<SurfaceIssue>? degradations)
    {
        var all = new List<SurfaceStructuralSlot>(StructuralSlots.Count + LeafDeclarations.Count);
        all.AddRange(StructuralSlots);
        foreach (var leaf in LeafDeclarations)
        {
            if (leaf.Rule != LeafBackdropRule.GlassLeaf) continue;
            if (!IsMappedInAnyProfile(program, leaf.Slot))
            {
                // 可玻璃叶子槽没有任何档声明 ⇒ 本档不会裁决它（族表却可能把控件指向该槽）。
                // 不判红（旧夹具/旧声明零回归），但必须可见：否则「声明了却永远不裁决」是静默事实。
                degradations?.Add(new SurfaceIssue(
                    "contract-slot-unmapped", leaf.Slot + ":glass-leaf-not-mapped-in-any-profile"));
                continue;
            }

            all.Add(new SurfaceStructuralSlot(leaf.Slot, StructuralCeiling));
        }

        return all;
    }

    private static bool IsMappedInAnyProfile(SurfaceProgramDeclaration program, string slot)
    {
        foreach (var profile in program.Profiles.Values)
        {
            if (profile.Materials.ContainsKey(slot)) return true;
        }

        return false;
    }

    /// <summary>叶子槽的 backdrop 结构判定（**唯一判据**，逐槽显式声明；不由「是不是叶子」推断）。</summary>
    private enum LeafBackdropRule
    {
        /// <summary>该叶子有可承载 backdrop 的面：**不是**结构例外（声明写 backdrop 不判红）。
        /// <para>注意：不作例外 ≠ 能判玻璃——玻璃归属仍只由 <see cref="StructuralSlots"/> 的容量投影决定；
        /// 要让一个叶子真正成为玻璃面，须把它移入结构槽表，本枚举不承担那件事。</para></summary>
        AreaBound,

        /// <summary>该叶子没有承接位（stroke-only / 无独立面 / 与宿主同面）：结构例外，禁写 backdrop。</summary>
        NoBackdropArea,

        /// <summary>该叶子有自有绘制面与会话：参与玻璃裁决（等同结构槽的承接位）。</summary>
        GlassLeaf,
    }

    /// <summary>叶子槽声明：槽名 + 结构判定 + 理由（理由必填，禁止静默默认）。</summary>
    /// <param name="Slot">语义槽。</param>
    /// <param name="Rule">backdrop 结构判定（显式选择）。</param>
    /// <param name="Reason">判定理由（可读、可复核）。</param>
    private readonly record struct LeafSlotDeclaration(string Slot, LeafBackdropRule Rule, string Reason)
    {
        /// <summary>是否承接 backdrop（结构例外 ⇔ false）。</summary>
        internal bool AcceptsBackdrop => Rule != LeafBackdropRule.NoBackdropArea;
    }

    /// <summary>
    /// 叶子槽的唯一声明表（槽名、判定、理由各一处）。
    /// <para>新增叶子：必须在此加一条并**显式**选 <see cref="LeafBackdropRule"/>；
    /// 想要一个能作背板的叶子就选 <see cref="LeafBackdropRule.AreaBound"/>，它不会再被当成例外。</para>
    /// <para>声明顺序 = <see cref="LeafSlots"/> 的对外顺序；本字段须在 <see cref="LeafSlots"/> 之前初始化（静态字段按文本序执行）。</para>
    /// </summary>
    private static readonly IReadOnlyList<LeafSlotDeclaration> LeafDeclarations = new[]
    {
        new LeafSlotDeclaration(SurfaceSlotNames.BubbleSurface, LeafBackdropRule.NoBackdropArea, "leaf-part-face-shares-host-session"),
        new LeafSlotDeclaration(SurfaceSlotNames.BubbleStroke, LeafBackdropRule.NoBackdropArea, "leaf-stroke-no-area"),
        new LeafSlotDeclaration(SurfaceSlotNames.PanelStroke, LeafBackdropRule.NoBackdropArea, "leaf-stroke-no-area"),
        new LeafSlotDeclaration(SurfaceSlotNames.OverlaySurface, LeafBackdropRule.NoBackdropArea, "leaf-overlay-samples-host-self"),
        new LeafSlotDeclaration(SurfaceSlotNames.RowSurface, LeafBackdropRule.NoBackdropArea, "leaf-row-no-draw-surface"),
        new LeafSlotDeclaration(SurfaceSlotNames.RowHover, LeafBackdropRule.NoBackdropArea, "leaf-row-no-draw-surface"),
        new LeafSlotDeclaration(SurfaceSlotNames.ControlFace, LeafBackdropRule.NoBackdropArea, "leaf-property-face-no-session"),
        new LeafSlotDeclaration(SurfaceSlotNames.ControlSurface, LeafBackdropRule.GlassLeaf, "leaf-owner-draw-glass-face"),
        // 角色槽（role_nested_slot / role_leaf_slot 的落点）：各档 materials 已按角色映射，词表必须认得，
        // 否则 contract-slot-vocabulary-drift 恒红。二者结构上无承接位：继承祖先/属性面，不自建 backdrop。
        new LeafSlotDeclaration(SurfaceSlotNames.NestedSurface, LeafBackdropRule.NoBackdropArea, "leaf-nested-inherits-ancestor-face"),
        new LeafSlotDeclaration(SurfaceSlotNames.LeafSurface, LeafBackdropRule.NoBackdropArea, "leaf-property-face-inherits-ancestor"),
    };

    /// <summary>
    /// 叶子槽（**不在结构槽表**：没有区域主容器的承接位）。与 <see cref="StructuralSlots"/> 合起来是本契约认得的全部槽名。
    /// <para>profile 的 <c>materials</c> 只能出现这两张表的并集：新增/改名槽必须同时改这里，否则
    /// <c>contract-slot-vocabulary-drift</c> 判红（槽位清单不再各写各的）。</para>
    /// <para><b>「是叶子」≠「不能作背板」</b>：本表只回答「槽名认不认得」；
    /// 是否结构例外由 <see cref="LeafDeclarations"/> 的 <see cref="LeafBackdropRule"/> 决定
    /// （<see cref="BackdropStructuralExceptions"/> 由它投影）。新增叶子必须显式选一个规则并给理由——
    /// 不存在「默认按叶子当例外」的路径。</para>
    /// </summary>
    public static IReadOnlyList<string> LeafSlots { get; } = LeafDeclarations.Select(item => item.Slot).ToArray();

    /// <summary>
    /// 背板结构例外表（**唯一例外**）：这些槽没有区域主容器的承接位，结构上不承接 <c>backdrop</c>。
    /// <para>
    /// 例外必须带理由，且**不允许**用「容量投影算成 0」隐式表达：声明若仍给例外槽写 <c>backdrop</c>，
    /// <see cref="Evaluate"/> 直接判红 <c>contract-backdrop-structural-exception</c>（含槽/档/材质/理由）。
    /// </para>
    /// <para>本表 = <see cref="LeafDeclarations"/> 中 <see cref="LeafBackdropRule.NoBackdropArea"/> 的投影：
    /// 判据是「有没有承接位」，不是「是不是叶子」（<see cref="LeafBackdropRule.AreaBound"/> 的叶子不进本表）。</para>
    /// </summary>
    public static IReadOnlyDictionary<string, string> BackdropStructuralExceptions { get; } =
        BuildBackdropStructuralExceptions();

    /// <summary>由叶子声明投影出例外表（只收显式判为 <see cref="LeafBackdropRule.NoBackdropArea"/> 的槽）。</summary>
    private static IReadOnlyDictionary<string, string> BuildBackdropStructuralExceptions()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var declaration in LeafDeclarations)
        {
            if (declaration.AcceptsBackdrop) continue;
            map[declaration.Slot] = declaration.Reason;
        }

        return map;
    }

    /// <summary>槽名是否属于本契约词表（结构槽 ∪ 叶子槽）。</summary>
    /// <param name="slot">语义槽。</param>
    public static bool IsKnownSlot(string slot)
    {
        foreach (var structural in StructuralSlots)
        {
            if (string.Equals(structural.Slot, slot, StringComparison.Ordinal)) return true;
        }

        foreach (var leaf in LeafSlots)
        {
            if (string.Equals(leaf, slot, StringComparison.Ordinal)) return true;
        }

        return false;
    }

    /// <summary>
    /// 能力位 ↔ 词 ↔ 载体图元（与 <see cref="SurfaceDecorPlan.Parse"/> 同一词表，不新造词）。
    /// <para>该位是否兑现的判据只有一条：<see cref="SurfaceGlassAdmissionRules.AdmitsGlass"/>（emulated 计入，记降级）。
    /// 旧表在这里放了 per-位 <c>RequiresExact</c>，让 <c>backdrop</c> 与合成侧对同一个 <c>emulated</c> 得出相反结论（E1）。</para>
    /// <para>**这是 requires 位 → 载体 caps 键的唯一翻译表**：别处再写一份映射即第二真值。</para>
    /// </summary>
    private static readonly (SurfaceDecoration Bit, string Word, string Primitive)[] Words =
    {
        (SurfaceDecoration.PageField, "pagefield", "gradient"),
        (SurfaceDecoration.Chrome, "chrome", "shadow"),
        (SurfaceDecoration.Ring, "ring", "specular"),
        (SurfaceDecoration.EdgeBand, "edgeband", "stroke"),
        (SurfaceDecoration.Texture, "texture", "texture"),
        // backdrop 是玻璃体积的承诺：兑现判据同一条判据——emulated（玻璃色拌进底色）算「能出玻璃」但必须记降级。
        (SurfaceDecoration.Backdrop, "backdrop", "backdrop"),
    };

    /// <summary>
    /// 求值：档 + 载体 → 违例清单。
    /// </summary>
    /// <param name="program">表面程序。</param>
    /// <param name="context">解析上下文（能力矩阵 / 层规格 / 资源问题）。</param>
    /// <param name="carrierId">载体 id。</param>
    /// <param name="profileId">外观档（空 ⇒ 声明默认档）。</param>
    /// <param name="channel">写面通道（空 ⇒ 缺省通道）。</param>
    public static SurfaceCapabilityContract Evaluate(
        SurfaceProgramDeclaration program,
        SurfaceResolveContext context,
        string carrierId,
        string? profileId,
        string? channel = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(context);

        var profileName = string.IsNullOrWhiteSpace(profileId) ? program.ActiveProfile : profileId!;
        if (string.IsNullOrWhiteSpace(profileName)) profileName = SurfaceResolver.DefaultProfile;

        var effectiveChannel = string.IsNullOrWhiteSpace(channel) ? CapabilityMatrix.DefaultChannel : channel!;
        var profile = program.EffectiveProfile(profileName);
        if (profile is null)
        {
            return new SurfaceCapabilityContract(
                profileName,
                SurfaceDecoration.None,
                SurfaceDecoration.None,
                carrierId ?? string.Empty,
                effectiveChannel,
                SurfaceBackdropAdmission.Unknown,
                Array.Empty<SurfaceStructuralSlot>(),
                new[] { new SurfaceIssue("contract-profile-unknown", profileName) },
                Array.Empty<SurfaceIssue>(),
                Array.Empty<SurfaceSlotVerdict>());
        }

        var violations = new List<SurfaceIssue>();
        var degradations = new List<SurfaceIssue>();
        var verdicts = new List<SurfaceSlotVerdict>();
        var requires = SurfaceDecorPlan.Parse(profile.Requires, out var unknownWords);
        foreach (var word in unknownWords)
        {
            violations.Add(new SurfaceIssue("contract-unknown-word", profileName + ":" + word));
        }

        if (!profile.RequiresDeclared)
        {
            violations.Add(new SurfaceIssue("contract-requires-undeclared", profileName));
        }

        // 槽名词表单源：profile 映射出现结构槽/叶子槽之外的键 ⇒ 声明与判据漂移（改名漏改即红）。
        foreach (var slotName in profile.Materials.Keys.OrderBy(key => key, StringComparer.Ordinal))
        {
            if (!IsKnownSlot(slotName))
            {
                violations.Add(new SurfaceIssue(
                    "contract-slot-vocabulary-drift", profileName + ":" + slotName));
            }
        }

        // 同一槽只解析一次：结构槽循环与逐槽判定循环共用本缓存（旧实现把同批材质解析了两遍）。
        var materials = new Dictionary<string, ResolvedMaterial?>(StringComparer.Ordinal);
        ResolvedMaterial? MaterialOf(string slot)
        {
            if (materials.TryGetValue(slot, out var cached)) return cached;
            var resolved = SurfaceResolver.ResolveProfileSlot(
                program, context, profileName, carrierId, slot, channel);
            materials[slot] = resolved;
            return resolved;
        }

        // 结构容量 = **声明投影**（唯一来源）：不再在代码里另写一份「这个槽能不能放 backdrop」的名单。
        // 例外表只否掉例外槽的 backdrop 位，且这些槽声明 backdrop 会被判红（不静默归零）。
        var slots = ProjectCapacities(program, violations, degradations);

        // 玻璃意图单源：全局 glass_intent + 档级 values.glass 覆盖 + 例外表。
        // 意图不再读材质 decor（槽不自己投票）；delivers 仍读层栈，属实现事实。
        // surfaces 的词义引用「声明投影出的容量」，不另存一份容量名单。
        var glassIntent = GlassIntentModeOf(program, profileName, violations);
        var glassExceptions = GlassExceptionsOf(program, slots, violations);
        bool AcceptsBackdrop(string slot) => ProjectedAcceptsBackdrop(slots, slot);

        bool IntentOf(string slot)
            => glassIntent != GlassIntentMode.None
               && !glassExceptions.Contains(slot)
               && (glassIntent == GlassIntentMode.All || AcceptsBackdrop(slot));

        // requires 里没有任何结构槽可承接 ⇒ 声明了也无处兑现（容量超限的唯一降级/判红点，不另设第二处）。
        var capacity = SurfaceDecoration.None;
        foreach (var slot in slots) capacity |= slot.Capacity;
        var unroutable = requires & ~capacity;
        foreach (var (bit, word, _) in Words)
        {
            if ((unroutable & bit) != 0)
            {
                violations.Add(new SurfaceIssue("contract-unroutable", profileName + ":" + word));
            }
        }

        foreach (var slot in slots)
        {
            var material = MaterialOf(slot.Slot);
            if (material is null)
            {
                violations.Add(new SurfaceIssue("contract-slot-unmapped", slot.Slot));
                continue;
            }

            // ④ 静默缺声明不再合法：必须显式写 decor（空串 = 本面不承接装饰）。
            if (!material.DecorDeclared)
            {
                violations.Add(new SurfaceIssue(
                    "decor-undeclared", slot.Slot + ":" + material.MaterialId));
                continue;
            }

            var demanded = slot.Capacity & requires;
            var declared = material.Decoration;
            var intentGlass = IntentOf(slot.Slot);
            foreach (var (bit, word, _) in Words)
            {
                // backdrop 位的「声明」= 玻璃意图；其余位仍读材质 decor。
                var fulfilled = bit == SurfaceDecoration.Backdrop ? intentGlass : (declared & bit) != 0;
                if ((demanded & bit) != 0 && !fulfilled)
                {
                    violations.Add(new SurfaceIssue(
                        SurfaceReasonCode.Of(SurfaceReason.DeclaredNotDelivered),
                        slot.Slot + ":" + word + ":" + material.MaterialId));
                }
            }

            // ring 的「被消费」判据是层栈，不是 decor 字符串。
            var hasSpectral = HasSpectralLayer(material);
            if ((demanded & SurfaceDecoration.Ring) != 0 && !hasSpectral)
            {
                violations.Add(new SurfaceIssue(
                    "contract-ring-layer-missing", slot.Slot + ":" + material.MaterialId));
            }

            // backdrop 同构：decor 声明了不算数，层栈里必须真有 backdrop 层（否则「透亮」是染色假象）。
            var hasBackdrop = HasBackdropLayer(material);
            if ((demanded & SurfaceDecoration.Backdrop) != 0 && !hasBackdrop)
            {
                violations.Add(new SurfaceIssue(
                    "contract-backdrop-layer-missing", slot.Slot + ":" + material.MaterialId));
            }

            // ② 反向：有实现却没说 ⇒ 被消费的能力必须声明。
            if (hasSpectral && (declared & SurfaceDecoration.Ring) == 0)
            {
                violations.Add(new SurfaceIssue(
                    SurfaceReasonCode.Of(SurfaceReason.ConsumedNotDeclared), slot.Slot + ":ring:" + material.MaterialId));
            }

            if (hasBackdrop && !intentGlass)
            {
                violations.Add(new SurfaceIssue(
                    SurfaceReasonCode.Of(SurfaceReason.ConsumedNotDeclared), slot.Slot + ":backdrop:" + material.MaterialId));
            }
        }

        // 载体对照（**新增的第二向断言**）：requires 的每一位都要在该载体的 caps 里兑现。
        // 只查「结构槽承接 ⇒ 材质声明」会自证可用（04 §4.3 第 2 条）。这里把「要求什么 / 实际什么 / 哪个键」写死进违例明细。
        var unmet = SurfaceDecoration.None;
        var backdropCarrierState = CarrierState(context.Capabilities, carrierId, effectiveChannel, "backdrop", out var backdropCarrierKnown);
        // 三态 → 准入等级只在这里算一次；下面的逐槽裁决与下游（选层/合成）都读这个结论，不再各自解释 emulated。
        var backdropAdmission = AdmissionOf(backdropCarrierState, backdropCarrierKnown);
        foreach (var slot in slots)
        {
            var demanded = slot.Capacity & requires;
            if (demanded == SurfaceDecoration.None) continue;

            foreach (var (bit, word, primitive) in Words)
            {
                if ((demanded & bit) == 0) continue;
                var state = CarrierState(context.Capabilities, carrierId, effectiveChannel, primitive, out var known);
                var admission = AdmissionOf(state, known);
                if (admission.Admits())
                {
                    if (admission == SurfaceBackdropAdmission.Emulated)
                    {
                        // 近似是已声明事实，不算违例；但必须可读（否则「emulated 当 supported 用」又成为静默事实）。
                        // 与不兑现同码：同一事实（载体没按要求兑现该位），差别只在观察点（本清单 vs Violations）与 actual。
                        degradations.Add(new SurfaceIssue(
                            SurfaceReasonCode.CarrierUnmet(word),
                            slot.Slot + ":" + word + ":" + carrierId + "/" + effectiveChannel
                            + ":required=supported|emulated" + ":actual=" + StateWord(state)));
                    }

                    continue;
                }

                if (admission == SurfaceBackdropAdmission.Unknown) continue;

                violations.Add(new SurfaceIssue(
                    SurfaceReasonCode.CarrierUnmet(word),
                    slot.Slot + ":" + word + ":" + carrierId + "/" + effectiveChannel
                    + ":required=supported|emulated" + ":actual=" + StateWord(state)));
                unmet |= bit;
            }
        }

        // 逐槽玻璃判定（判定表 = 本清单；消费方读它，禁各自据 decor/层栈再推一遍）。
        // 「承接 backdrop」= 声明投影出的容量含该位（例外槽已在投影里被否掉并单独判红）。
        var structural = new HashSet<string>(StringComparer.Ordinal);
        foreach (var slot in slots)
        {
            // 与 IntentOf 读**同一个**投影（<see cref="ProjectedAcceptsBackdrop"/>）：
            // 禁在此再内联一次「Capacity 含 backdrop」的判定，否则投影改口径时这里会静默滞后。
            if (ProjectedAcceptsBackdrop(slots, slot.Slot)) structural.Add(slot.Slot);
        }

        foreach (var slotName in profile.Materials.Keys.OrderBy(key => key, StringComparer.Ordinal))
        {
            var material = MaterialOf(slotName);
            if (material is null) continue;

            var declares = IntentOf(slotName);
            var delivers = HasBackdropLayer(material);
            // 结构槽不承接 backdrop（叶子槽/区域槽）时，声明+层栈齐备也不是玻璃面——旧实现漏了这一维（E2）。
            var carrierOk = structural.Contains(slotName) && backdropAdmission.Admits();
            var verdict = (declares, delivers) switch
            {
                (false, false) => SurfaceGlassVerdict.NonGlass,
                (true, false) => SurfaceGlassVerdict.NotDelivered,
                (false, true) => SurfaceGlassVerdict.Undeclared,
                _ => carrierOk ? SurfaceGlassVerdict.Glass : SurfaceGlassVerdict.CarrierUnmet,
            };
            verdicts.Add(new SurfaceSlotVerdict(
                slotName, material.MaterialId, structural.Contains(slotName), declares, delivers, verdict));
        }

        // 槽唯一性断言：判定表按键读取，出现同名两行即「同槽两结论」（禁首命中掩盖）。
        if (verdicts.Count != new HashSet<string>(verdicts.Select(item => item.Slot), StringComparer.Ordinal).Count)
        {
            violations.Add(new SurfaceIssue("contract-slot-verdict-duplicate", profileName));
        }

        return new SurfaceCapabilityContract(
            profileName, requires, unmet, carrierId ?? string.Empty, effectiveChannel, backdropAdmission,
            slots, violations, degradations, verdicts);
    }

    /// <summary>装饰位全集（结构上限的唯一构造点；枚举新增一位即自动纳入）。</summary>
    private static SurfaceDecoration Ceiling()
    {
        var bits = SurfaceDecoration.None;
        foreach (SurfaceDecoration bit in Enum.GetValues(typeof(SurfaceDecoration)))
        {
            bits |= bit;
        }

        return bits;
    }

    /// <summary>
    /// 结构容量的**唯一来源** = 声明投影：对每个已声明外观档（含 extends 合并），把该档映射到某结构槽的材质
    /// <c>decor</c> 取并，再与结构上限取交。
    /// <para>
    /// 为什么要跨档取并：容量回答「这个槽**能不能**承接这一位」，不是「本档有没有」；本档缺失由
    /// <c>contract-declared-not-delivered</c> 判红（否则本档缺失会被容量一起抹掉，判据失效）。
    /// </para>
    /// <para>
    /// 例外槽（<see cref="BackdropStructuralExceptions"/>）只否掉 <c>backdrop</c> 一位，声明越界则在此处判红
    /// <c>contract-backdrop-structural-exception</c>——不用「容量算成 0」隐式表达。
    /// </para>
    /// </summary>
    /// <param name="program">表面程序（声明源）。</param>
    /// <param name="violations">违例登记（例外越界在此追加）。</param>
    private static IReadOnlyList<SurfaceStructuralSlot> ProjectCapacities(
        SurfaceProgramDeclaration program, List<SurfaceIssue> violations, List<SurfaceIssue>? degradations)
    {
        var allSlots = ProjectedSlotsOf(program, degradations);
        var projected = new SurfaceDecoration[allSlots.Count];
        foreach (var declaredProfile in program.Profiles.Keys)
        {
            var profile = program.EffectiveProfile(declaredProfile);
            if (profile is null) continue;

            foreach (var pair in profile.Materials)
            {
                if (!program.Materials.TryGetValue(pair.Value, out var material)) continue;

                var declared = SurfaceDecorPlan.Parse(material.Decor, out _);
                if (BackdropStructuralExceptions.TryGetValue(pair.Key, out var reason))
                {
                    if ((declared & SurfaceDecoration.Backdrop) != 0)
                    {
                        violations.Add(new SurfaceIssue(
                            new ContractFramework.Diagnostics.OutletRecord(
                                SurfaceReasonCode.BackdropStructuralException(
                                    pair.Key, declaredProfile, material.Name, reason))));
                    }

                    declared &= ~SurfaceDecoration.Backdrop;
                }

                var index = IndexOfStructuralSlot(allSlots, pair.Key);
                if (index >= 0) projected[index] |= declared;
            }
        }

        var slots = new SurfaceStructuralSlot[allSlots.Count];
        for (var i = 0; i < slots.Length; i++)
        {
            slots[i] = new SurfaceStructuralSlot(
                allSlots[i].Slot, projected[i] & allSlots[i].Capacity);
        }

        return slots;
    }

    /// <summary>结构槽在词表中的下标（叶子槽/词表外槽 ⇒ -1：没有区域主容器承接位）。</summary>
    /// <param name="slot">语义槽。</param>
    private static int IndexOfStructuralSlot(IReadOnlyList<SurfaceStructuralSlot> allSlots, string slot)
    {
        for (var i = 0; i < allSlots.Count; i++)
        {
            if (string.Equals(allSlots[i].Slot, slot, StringComparison.Ordinal)) return i;
        }

        return -1;
    }

    /// <summary>玻璃意图模式（词表 none/surfaces/all；单源 = 设置 <c>glass_intent</c>）。</summary>
    private enum GlassIntentMode
    {
        None,
        Surfaces,
        All,
    }

    /// <summary>例外理由词表（与声明注释同一张表；未知理由 ⇒ 该条不生效并判红）。</summary>
    private static readonly IReadOnlySet<string> GlassExceptionReasons =
        new HashSet<string>(new[] { "stroke-only", "state-variant", "platform-native" }, StringComparer.Ordinal);

    /// <summary>
    /// 解析本档生效的玻璃意图模式：全局 <c>glass_intent</c> 是根，档自己的 <c>values.glass</c> 才是覆盖。
    /// 覆盖只读本档记录、不沿 extends 合并，否则 default 的覆盖会漏到 glass_dark / glass_light。
    /// 缺失/非法 ⇒ <see cref="GlassIntentMode.None"/> + <c>contract-glass-intent-*</c>（fail-closed）。
    /// </summary>
    private static GlassIntentMode GlassIntentModeOf(
        SurfaceProgramDeclaration program, string profileName, List<SurfaceIssue> violations)
    {
        if (!program.Settings.TryGetValue("glass_intent", out var declared) || string.IsNullOrWhiteSpace(declared))
        {
            violations.Add(new SurfaceIssue("contract-glass-intent-undeclared", profileName + ":glass_intent"));
            return GlassIntentMode.None;
        }

        var word = program.Profiles.TryGetValue(profileName, out var profile)
                   && profile.Values is not null
                   && profile.Values.TryGetValue("glass", out var own)
                   && !string.IsNullOrWhiteSpace(own)
            ? own
            : declared;

        var normalized = word.Trim().ToLowerInvariant();
        if (normalized == "none") return GlassIntentMode.None;
        if (normalized == "surfaces") return GlassIntentMode.Surfaces;
        if (normalized == "all") return GlassIntentMode.All;

        violations.Add(new SurfaceIssue("contract-glass-intent-invalid", profileName + ":" + word));
        return GlassIntentMode.None;
    }

    /// <summary>
    /// 解析意图例外表（<c>槽=理由</c>，逗号/分号分隔）。两表互斥域：
    /// <list type="bullet">
    /// <item>容量例外（<see cref="BackdropStructuralExceptions"/>）覆盖的槽 ⇒ <c>contract-glass-exception-overlap</c>；</item>
    /// <item>容量投影装不下 <c>backdrop</c> 的槽 ⇒ 同一码（软理由不得盖硬约束）；</item>
    /// <item>未注册槽或未知理由 ⇒ <c>contract-glass-exception-drift</c>。</item>
    /// </list>
    /// 命中任一条都不生效（不因笔误或双写把某个槽静默排除）。
    /// </summary>
    private static IReadOnlySet<string> GlassExceptionsOf(
        SurfaceProgramDeclaration program,
        IReadOnlyList<SurfaceStructuralSlot> slots,
        List<SurfaceIssue> violations)
    {
        var exceptionSlots = new HashSet<string>(StringComparer.Ordinal);
        if (!program.Settings.TryGetValue("glass_exceptions", out var text) || string.IsNullOrWhiteSpace(text))
        {
            return exceptionSlots;
        }

        foreach (var part in text.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split(new[] { '=' }, 2);
            var slot = pair[0].Trim();
            var reason = pair.Length == 2 ? pair[1].Trim() : string.Empty;

            if (!IsKnownSlot(slot))
            {
                violations.Add(new SurfaceIssue("contract-glass-exception-drift", slot + "=" + reason));
                continue;
            }

            // 域互斥：同一个槽只能有一个理由。装不下背板的槽归容量例外（结构事实），不归意图例外（设计偏好）。
            if (BackdropStructuralExceptions.ContainsKey(slot))
            {
                violations.Add(new SurfaceIssue(
                    "contract-glass-exception-overlap",
                    slot + ":owned-by=BackdropStructuralExceptions:declared-in=glass_exceptions:reason=" + reason));
                continue;
            }

            if (!ProjectedAcceptsBackdrop(slots, slot))
            {
                violations.Add(new SurfaceIssue(
                    "contract-glass-exception-overlap",
                    slot + ":owned-by=capacity-projection:declared-in=glass_exceptions:reason=" + reason));
                continue;
            }

            if (!GlassExceptionReasons.Contains(reason))
            {
                violations.Add(new SurfaceIssue("contract-glass-exception-drift", slot + "=" + reason));
                continue;
            }

            exceptionSlots.Add(slot);
        }

        return exceptionSlots;
    }

    /// <summary>声明投影出的容量是否承接 <c>backdrop</c>（不另存名单；例外槽已在投影里被否掉）。</summary>
    private static bool ProjectedAcceptsBackdrop(IReadOnlyList<SurfaceStructuralSlot> slots, string slot)
    {
        foreach (var projected in slots)
        {
            if (string.Equals(projected.Slot, slot, StringComparison.Ordinal))
                return (projected.Capacity & SurfaceDecoration.Backdrop) != 0;
        }

        return false;
    }

    /// <summary>查询「载体 × 通道 × 图元」的能力三态（未声明载体/通道 ⇒ 不可判定，<paramref name="known"/> = false）。</summary>
    private static CapabilityState CarrierState(
        CapabilityMatrix capabilities, string? carrier, string channel, string primitive, out bool known)
    {
        known = capabilities.HasCarrier(carrier ?? string.Empty)
                && capabilities.Channels(carrier!).Contains(channel, StringComparer.Ordinal);
        return known ? capabilities.StateOf(carrier!, channel, primitive) : CapabilityState.Unsupported;
    }

    private static string StateWord(CapabilityState state) => state switch
    {
        CapabilityState.Supported => "supported",
        CapabilityState.Emulated => "emulated",
        _ => "unsupported",
    };

    /// <summary>层栈里是否真有虹彩环实现（<c>specular</c> 且 <c>mode=spectral</c>）。</summary>
    /// <param name="material">已解析材质。</param>
    public static bool HasSpectralLayer(ResolvedMaterial material)
        => material.Layers.Any(layer =>
            string.Equals(layer.Primitive, "specular", StringComparison.OrdinalIgnoreCase)
            && layer.Params.TryGetValue("mode", out var mode)
            && string.Equals(mode, "spectral", StringComparison.OrdinalIgnoreCase));

    /// <summary>层栈里是否真有玻璃体积实现（<c>backdrop</c> 层）。</summary>
    /// <param name="material">已解析材质。</param>
    public static bool HasBackdropLayer(ResolvedMaterial material)
        => material.Layers.Any(layer =>
            string.Equals(layer.Primitive, "backdrop", StringComparison.OrdinalIgnoreCase));
}
