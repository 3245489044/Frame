namespace Operation.ReconcileDriven.Reference;

/// <summary>单条引用的解析结局（运行期首读出口；不阻断，只可见化）。</summary>
public enum ReferenceResolveStatus
{
    /// <summary>身份可解析且位置在位。</summary>
    Resolved = 0,

    /// <summary>身份不在声明/快照集合内（未登记）。</summary>
    NotDeclared = 1,

    /// <summary>声明有、物理无（悬空，RD1）。</summary>
    FileMissing = 2,

    /// <summary>文件在位但内容摘要与记录不符（RD3）。</summary>
    HashMismatch = 3,

    /// <summary>逻辑根未声明/不可解析（布局缺失）。</summary>
    RootUnresolved = 4,
}

/// <summary>
/// 解析结果：<see cref="ReferenceId"/> → 状态 + 位置 + 结构理由。
/// <para>理由字段（<see cref="Detail"/>）只承载可复算事实（缺失路径 / 摘要差异），禁执行者叙述。</para>
/// </summary>
public sealed record ReferenceResolution(
    ReferenceId Id,
    ReferenceResolveStatus Status,
    ReferenceLocation? Location = null,
    string? Detail = null)
{
    /// <summary>是否可消费（仅 Resolved 为真）。</summary>
    public bool IsResolved => Status == ReferenceResolveStatus.Resolved;

    /// <summary>出口可见化原因码（Unknown 角标 / 诊断渲染的唯一取词面）。</summary>
    public string ReasonCode => Status switch
    {
        ReferenceResolveStatus.Resolved => "resolved",
        ReferenceResolveStatus.NotDeclared => "not-declared",
        ReferenceResolveStatus.FileMissing => "file-missing",
        ReferenceResolveStatus.HashMismatch => "hash-mismatch",
        _ => "root-unresolved",
    };
}
