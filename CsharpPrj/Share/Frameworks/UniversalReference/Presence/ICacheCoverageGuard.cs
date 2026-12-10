namespace UniversalWorkflowFramework.Presence;

/// <summary>读模型覆盖快照：已水合水位与本次所需序号（Covered = 水位是否覆盖）。</summary>
/// <param name="HydratedMax">已水合到的最大序号。</param>
/// <param name="RequiredSeq">本次读取所需的序号（committed 头）。</param>
public readonly record struct CoverageSnapshot(long HydratedMax, long RequiredSeq)
{
    /// <summary>水位是否覆盖所需序号。</summary>
    public bool Covered => HydratedMax >= RequiredSeq;
}

/// <summary>
/// 读模型覆盖自证：查询前必须断言覆盖，不覆盖时调用方返回 Undecidable，
/// 禁把「索引未覆盖」表达成「过滤后得到空集」（后者会被上层读成「不存在」）。
/// </summary>
public interface ICacheCoverageGuard
{
    /// <summary>当前覆盖快照。</summary>
    CoverageSnapshot Snapshot();

    /// <summary>断言覆盖所需序号；false ⇒ 调用方必须返回 Undecidable。</summary>
    /// <param name="requiredSeq">所需序号。</param>
    bool EnsureCovered(long requiredSeq);
}
