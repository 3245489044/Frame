using System;
using System.Collections.Generic;

namespace Operation.ReconcileDriven.Reference;

/// <summary>
/// 引用布局（角色 → 逻辑根 + 目录 + 文件形态 + 是否进快照）。
/// <para>布局是数据（外置 <c>reference-layout.json</c>），本类型零领域逻辑；目录扫描归 Host/Agent 适配层。</para>
/// </summary>
/// <param name="Role">角色名（稳定身份，如 <c>skill-body</c>）。</param>
/// <param name="RootName">逻辑根名（相对配置根的父目录解析；禁盘符）。</param>
/// <param name="Dirs">相对根的目录集。</param>
/// <param name="Recursive">是否递归。</param>
/// <param name="Pattern">文件形态（如 <c>SKILL.md</c> / <c>*.cs</c>）。</param>
/// <param name="Declared">是否进入冻结快照（false = 仅供诊断扫描）。</param>
public sealed record ReferenceLayoutRole(
    string Role,
    string RootName,
    IReadOnlyList<string> Dirs,
    bool Recursive,
    string Pattern,
    bool Declared);

/// <summary>引用布局集合（按角色序）。</summary>
public sealed record ReferenceLayout(IReadOnlyList<ReferenceLayoutRole> Roles)
{
    /// <summary>空布局（判据无标的 ⇒ 调用方须显式失败，禁静默通过）。</summary>
    public static readonly ReferenceLayout Empty = new(Array.Empty<ReferenceLayoutRole>());

    /// <summary>是否含任一角色。</summary>
    public bool IsEmpty => Roles.Count == 0;

    /// <summary>按角色名取；未声明返回 null。</summary>
    public ReferenceLayoutRole? Role(string role)
    {
        foreach (var r in Roles)
        {
            if (string.Equals(r.Role, role, StringComparison.OrdinalIgnoreCase))
            {
                return r;
            }
        }

        return null;
    }
}
