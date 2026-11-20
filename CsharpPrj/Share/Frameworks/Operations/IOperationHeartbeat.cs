namespace Share.Frameworks.Operations;

/// <summary>
/// 跨进程心跳：Provider 的每个阶段必须打点；Watchdog 只认心跳，不认日志。
/// </summary>
public interface IOperationHeartbeat
{
    void Beat(string stage, string? detail = null);

    void NoteExternal(string channel, string detail);

    void AddProgress(string key, long delta);

    OperationSnapshot Snapshot();
}
