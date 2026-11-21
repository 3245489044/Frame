using System;
using System.Collections.Generic;

namespace Operation.DataStoreDriven.Abstractions;

/// <summary>
/// 成员键集读结果（history→task / history→node 统一形态）。
/// <para><see cref="EmptyReasons"/> 是空集的**唯一出口**（来源 = 声明面 <c>[Derive].empty</c>）：
/// 空集不携带原因即视为判据不合格（禁出站丢弃，<c>AX.NoSilentOutlet</c>）。</para>
/// </summary>
/// <param name="Keys">成员键（顺序由实现声明面决定）。</param>
/// <param name="EmptyReasons">空因（非空集时为空数组）。</param>
public sealed record MemberKeySetResult(
    IReadOnlyList<string> Keys,
    IReadOnlyList<string> EmptyReasons)
{
    /// <summary>空集工厂（空因必填，禁止无因空集）。</summary>
    public static MemberKeySetResult Empty(string reason)
        => new(Array.Empty<string>(), string.IsNullOrWhiteSpace(reason) ? new[] { "no-reason" } : new[] { reason });

    /// <summary>非空集工厂（无空因）。</summary>
    public static MemberKeySetResult Of(IReadOnlyList<string> keys)
        => new(keys, Array.Empty<string>());
}

/// <summary>
/// 反向读口结果（member → containers）：成员项 + 空因 + 序可判性。
/// <para><see cref="OrderDecidable"/>=false ⇔ 存在未盖章边（<c>CreatedSeq == 0</c>）：
/// 此时「最近归属」不可判，必须以诊断显式可见，禁由键名序冒充时序。</para>
/// </summary>
/// <param name="Members">成员项（按 <c>CreatedSeq</c> 降序、同序按容器键 ordinal 稳定）。</param>
/// <param name="EmptyReasons">空因（空集必带）。</param>
/// <param name="OrderDecidable">序是否可判（全盖章 = true）。</param>
/// <param name="Diagnostics">诊断（如 <c>unstamped-order:&lt;n&gt;</c>）。</param>
public sealed record ContainerMembershipResult(
    IReadOnlyList<ContainerMembership> Members,
    IReadOnlyList<string> EmptyReasons,
    bool OrderDecidable,
    IReadOnlyList<string> Diagnostics)
{
    /// <summary>空集工厂（空因必填；序按可判 —— 空集不存在「未盖章」问题）。</summary>
    public static ContainerMembershipResult Empty(string reason)
        => new(
            Array.Empty<ContainerMembership>(),
            string.IsNullOrWhiteSpace(reason) ? new[] { "no-reason" } : new[] { reason },
            OrderDecidable: true,
            Array.Empty<string>());

    /// <summary>构造并裁定序可判性（唯一构造点：未盖章数 → 诊断）。</summary>
    public static ContainerMembershipResult Of(IReadOnlyList<ContainerMembership> members, string? emptyReason = null)
    {
        if (members.Count == 0)
            return Empty(emptyReason ?? "no-membership");

        var unstamped = 0;
        for (var i = 0; i < members.Count; i++)
        {
            if (members[i].CreatedSeq <= 0) unstamped++;
        }

        return unstamped == 0
            ? new ContainerMembershipResult(members, Array.Empty<string>(), OrderDecidable: true, Array.Empty<string>())
            : new ContainerMembershipResult(
                members,
                Array.Empty<string>(),
                OrderDecidable: false,
                new[] { "unstamped-order:" + unstamped.ToString(System.Globalization.CultureInfo.InvariantCulture) });
    }
}
