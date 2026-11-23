namespace Operation.ReconcileDriven.Reference;

/// <summary>
/// 变更五型（本框架的判决表）：只有 C1/C2/C3 可自动；C4/C5 必须人工。
/// <para>判据统一为「唯一性 + 身份保持 + 可逆性」三条：三项全满足才可自动；任一不满足即转人工。
/// 刻意不以「影响面大小」作判据（<c>AX.BlastRadiusNonExemption</c>）。</para>
/// </summary>
public enum ReferenceChangeKind
{
    /// <summary>C1 内容变：同文件改内容 ⇒ 重算摘要（自动）。</summary>
    ContentChanged = 0,

    /// <summary>C2 位置变（唯一）：slug 全仓命中恰 1 条 ⇒ 更新位置（自动）。</summary>
    LocationChanged = 1,

    /// <summary>C3 新增登记：物理有、声明无 ⇒ 追加声明（需显式开关；不覆盖既有）。</summary>
    NewlyDeclared = 2,

    /// <summary>C4 位置变（歧义）：slug 命中 &gt; 1 ⇒ 转人工（RD5）。</summary>
    Ambiguous = 3,

    /// <summary>C5 删除 / 语义变：物理消失或身份被改 ⇒ 转人工（RD1）。</summary>
    RemovedOrRenamed = 4,
}
