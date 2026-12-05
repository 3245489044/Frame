namespace Operation.StateBlock.Decision;

/// <summary>一次 Loop 核心状态保存的完整键值批次（键为不含分层前缀的 LoopKeys 名称）。</summary>
public sealed record LoopStateBatch(IReadOnlyList<KeyValuePair<string, object?>> Values);

/// <summary>
/// 真正的原子批量写端口：实现方必须在同一持久化事务/同一原子提交中写入全部值。
/// LoopStateStore 不会在其失败后逐键重试，避免留下混合状态。
/// </summary>
public interface ILoopStateBatchWriter
{
    void WriteBatch(LoopStateBatch batch);
}
