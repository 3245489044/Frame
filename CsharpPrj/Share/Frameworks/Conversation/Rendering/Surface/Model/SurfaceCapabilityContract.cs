#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Share.Conversation.Rendering.Surface;

/// <summary>结构槽：区域主容器的语义槽 + 该槽**可承接**的能力位（实际下界 = 本值 ∧ 档级 <c>requires</c>）。</summary>
/// <param name="Slot">语义槽（<c>host_surface</c> / <c>panel_surface</c> …）。</param>
/// <param name="Capacity">该槽可承接的能力位（不是「必须满」，而是「允许承接」）。</param>
public sealed record SurfaceStructuralSlot(string Slot, SurfaceDecoration Capacity);

/// <summary>
/// 能力契约（**唯一求值点**）：<c>档级 requires</c> ⊕ <c>结构槽</c> ⊕ <c>实际材质 decor/层栈</c>。
/// <para>
/// 两个方向都断言：
/// ① 声明的能力必须真的被消费——<c>requires</c> 的每一位，必须落在某个结构槽的可承接范围内，
///    且该槽材质显式声明了该位；<c>ring</c> 还要求层栈里真有 <c>specular(mode=spectral)</c> 层。
/// ② 被消费的能力必须真的被声明——材质层栈含 spectral 层却没写 <c>ring</c>，即违例。
/// </para>
/// <para>
/// 另：结构槽材质必须显式写 <c>decor</c>（<c>decor=""</c> 合法 = 本面不承接装饰；根本不写 ⇒ 红）。
/// 本类不读环境/质量/温控开关，也不读 ambient：声明不满足就是红，不许静默降级。
/// </para>
/// </summary>
public sealed class SurfaceCapabilityContract
{
    /// <summary>空契约（程序未装配）：无可断言项，调用方按「未装配」自行降级。</summary>
    public static readonly SurfaceCapabilityContract Empty = new(
        string.Empty,
        SurfaceDecoration.None,
        Array.Empty<SurfaceStructuralSlot>(),
        Array.Empty<SurfaceIssue>());

    private SurfaceCapabilityContract(
        string profile,
        SurfaceDecoration requires,
        IReadOnlyList<SurfaceStructuralSlot> slots,
        IReadOnlyList<SurfaceIssue> violations)
    {
        Profile = profile;
        Requires = requires;
        Slots = slots;
        Violations = violations;
    }

    /// <summary>被判定的外观档。</summary>
    public string Profile { get; }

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

    /// <summary>能力位 ↔ 词（与 <see cref="SurfaceDecorPlan.Parse"/> 同一词表，不新造词）。</summary>
    private static readonly (SurfaceDecoration Bit, string Word)[] Words =
    {
        (SurfaceDecoration.PageField, "pagefield"),
        (SurfaceDecoration.Chrome, "chrome"),
        (SurfaceDecoration.Ring, "ring"),
        (SurfaceDecoration.EdgeBand, "edgeband"),
        (SurfaceDecoration.Texture, "texture"),
        (SurfaceDecoration.Backdrop, "backdrop"),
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

        var profile = program.EffectiveProfile(profileName);
        if (profile is null)
        {
            return new SurfaceCapabilityContract(
                profileName,
                SurfaceDecoration.None,
                Array.Empty<SurfaceStructuralSlot>(),
                new[] { new SurfaceIssue("contract-profile-unknown", profileName) });
        }

        var violations = new List<SurfaceIssue>();
        var requires = SurfaceDecorPlan.Parse(profile.Requires, out var unknownWords);
        foreach (var word in unknownWords)
        {
            violations.Add(new SurfaceIssue("contract-unknown-word", profileName + ":" + word));
        }

        if (!profile.RequiresDeclared)
        {
            violations.Add(new SurfaceIssue("contract-requires-undeclared", profileName));
        }

        // requires 里没有任何结构槽可承接 ⇒ 声明了也无处兑现。
        var capacity = SurfaceDecoration.None;
        foreach (var slot in StructuralSlots) capacity |= slot.Capacity;
        var unroutable = requires & ~capacity;
        foreach (var (bit, word) in Words)
        {
            if ((unroutable & bit) != 0)
            {
                violations.Add(new SurfaceIssue("contract-unroutable", profileName + ":" + word));
            }
        }

        foreach (var slot in StructuralSlots)
        {
            var material = SurfaceResolver.ResolveProfileSlot(
                program, context, profileName, carrierId, slot.Slot, channel);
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
            foreach (var (bit, word) in Words)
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

        return new SurfaceCapabilityContract(profileName, requires, StructuralSlots, violations);
    }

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
