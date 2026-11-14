#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Modules.CapabilityResolution;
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
/// <param name="DeclaresBackdrop">材质 <c>decor</c> 是否含 <c>backdrop</c>。</param>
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
/// <param name="Capacity">该槽可承接的能力位（不是「必须满」，而是「允许承接」）。</param>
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
///    其余 ⇒ <c>contract-carrier-unmet</c> 并进入 <see cref="Unmet"/>（<see cref="EffectiveRequires"/> 降档）。
/// </para>
/// <para>
/// 另：结构槽材质必须显式写 <c>decor</c>（<c>decor=""</c> 合法 = 本面不承接装饰；根本不写 ⇒ 红）。
/// 本类不读环境/质量/温控开关，也不读 ambient：声明不满足就是红，不许静默降级。
/// 「本槽是不是玻璃面」只看 <see cref="SlotVerdicts"/>（声明 + 层栈 + 载体三事实的推导结果）。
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
    /// 结构槽表（**唯一来源**，原在载体侧 <c>SkinAppearanceInstaller</c>）。
    /// 只列区域主容器；叶子槽（行/属性面/覆盖层）不入表。
    /// </summary>
    public static IReadOnlyList<SurfaceStructuralSlot> StructuralSlots { get; } = new[]
    {
        new SurfaceStructuralSlot("host_surface", SurfaceDecoration.PageField | SurfaceDecoration.Ring),
        new SurfaceStructuralSlot("panel_surface", SurfaceDecoration.Chrome | SurfaceDecoration.Ring | SurfaceDecoration.EdgeBand | SurfaceDecoration.Backdrop),
        new SurfaceStructuralSlot("sidebar_surface", SurfaceDecoration.Chrome | SurfaceDecoration.Ring | SurfaceDecoration.EdgeBand | SurfaceDecoration.Backdrop),
        new SurfaceStructuralSlot("composer_surface", SurfaceDecoration.Chrome | SurfaceDecoration.Ring | SurfaceDecoration.EdgeBand | SurfaceDecoration.Backdrop),
        new SurfaceStructuralSlot("stream_surface", SurfaceDecoration.Ring),
        // 区域容器（L2）：只承接区域底色，不承接任何装饰位（decor 显式空 + 层栈无 spectral/backdrop）。
        new SurfaceStructuralSlot("region_surface", SurfaceDecoration.None),
    };

    /// <summary>
    /// 叶子槽（**不在结构槽表**：没有区域主容器的承接位）。与 <see cref="StructuralSlots"/> 合起来是本契约认得的全部槽名。
    /// <para>profile 的 <c>materials</c> 只能出现这两张表的并集：新增/改名槽必须同时改这里，否则
    /// <c>contract-slot-vocabulary-drift</c> 判红（槽位清单不再各写各的）。</para>
    /// </summary>
    public static IReadOnlyList<string> LeafSlots { get; } = new[]
    {
        "bubble_surface",
        "bubble_stroke",
        "panel_stroke",
        "overlay_surface",
        "row_surface",
        "row_hover",
        "control_face",
    };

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

        // requires 里没有任何结构槽可承接 ⇒ 声明了也无处兑现。
        var capacity = SurfaceDecoration.None;
        foreach (var slot in StructuralSlots) capacity |= slot.Capacity;
        var unroutable = requires & ~capacity;
        foreach (var (bit, word, _) in Words)
        {
            if ((unroutable & bit) != 0)
            {
                violations.Add(new SurfaceIssue("contract-unroutable", profileName + ":" + word));
            }
        }

        foreach (var slot in StructuralSlots)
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
            foreach (var (bit, word, _) in Words)
            {
                if ((demanded & bit) != 0 && (declared & bit) == 0)
                {
                    violations.Add(new SurfaceIssue(
                        "contract-declared-not-delivered", slot.Slot + ":" + word + ":" + material.MaterialId));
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
                    "contract-consumed-not-declared", slot.Slot + ":ring:" + material.MaterialId));
            }

            if (hasBackdrop && (declared & SurfaceDecoration.Backdrop) == 0)
            {
                violations.Add(new SurfaceIssue(
                    "contract-consumed-not-declared", slot.Slot + ":backdrop:" + material.MaterialId));
            }
        }

        // 载体对照（**新增的第二向断言**）：requires 的每一位都要在该载体的 caps 里兑现。
        // 只查「结构槽承接 ⇒ 材质声明」会自证可用（04 §4.3 第 2 条）。这里把「要求什么 / 实际什么 / 哪个键」写死进违例明细。
        var unmet = SurfaceDecoration.None;
        var backdropCarrierState = CarrierState(context.Capabilities, carrierId, effectiveChannel, "backdrop", out var backdropCarrierKnown);
        // 三态 → 准入等级只在这里算一次；下面的逐槽裁决与下游（选层/合成）都读这个结论，不再各自解释 emulated。
        var backdropAdmission = AdmissionOf(backdropCarrierState, backdropCarrierKnown);
        foreach (var slot in StructuralSlots)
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
                        degradations.Add(new SurfaceIssue(
                            "contract-carrier-emulated",
                            slot.Slot + ":" + word + ":" + carrierId + "/" + effectiveChannel
                            + ":required=supported|emulated" + ":actual=" + StateWord(state)));
                    }

                    continue;
                }

                if (admission == SurfaceBackdropAdmission.Unknown) continue;

                violations.Add(new SurfaceIssue(
                    "contract-carrier-unmet",
                    slot.Slot + ":" + word + ":" + carrierId + "/" + effectiveChannel
                    + ":required=supported|emulated" + ":actual=" + StateWord(state)));
                unmet |= bit;
            }
        }

        // 逐槽玻璃判定（判定表 = 本清单；消费方读它，禁各自据 decor/层栈再推一遍）。
        var structural = new HashSet<string>(StringComparer.Ordinal);
        foreach (var slot in StructuralSlots)
        {
            if ((slot.Capacity & SurfaceDecoration.Backdrop) != 0) structural.Add(slot.Slot);
        }

        foreach (var slotName in profile.Materials.Keys.OrderBy(key => key, StringComparer.Ordinal))
        {
            var material = MaterialOf(slotName);
            if (material is null) continue;

            var declares = (material.Decoration & SurfaceDecoration.Backdrop) != 0;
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

        return new SurfaceCapabilityContract(
            profileName, requires, unmet, carrierId ?? string.Empty, effectiveChannel, backdropAdmission,
            StructuralSlots, violations, degradations, verdicts);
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
