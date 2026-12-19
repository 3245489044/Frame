using CallCenter.LlmGate.Api;
using CallCenter.LlmGate.Model;

namespace CallCenter.LlmGate.Ports;

/// <summary>控制面（写）。实现方：同进程 GateCore 或跨进程 HTTP 客户端。</summary>
public interface ILlmGateControl
{
    string Status();
    string SetMode(string mode);
    string Halt(string? reason);
    string Resume();
    bool TryApprove(string callId, out string message);
    bool TryDeny(string callId, string? reason, out string message);

    /// <summary>配置只读视图（无 key 值）。</summary>
    GateConfigView GetConfig();

    /// <summary>保存并热应用配置（失败不改变运行时面）。</summary>
    string SetConfig(GateConfigUpdate update);

    // ---- 多 API 管理面 ----
    IReadOnlyList<LlmApiView> ListApis();
    string UpsertApi(LlmApiConfig config);
    string SetApiState(string apiId, string state);
    string RotateApiKey(string apiId, string apiKey);

    // ---- 异步面（UI 函数库唯一入口）----
    // 默认实现 = 把同步端口包成已完成任务：同进程 GateCore 是纯内存操作，异步化无收益；
    // 跨进程 HTTP 端口（LlmGateHttpPorts）重写为真 await，把等待还给线程池，
    // 不再在 UI 线程上同步等待网络往返（P0：ECS 分发线程被 LlmGate 同步 HTTP 独占 2s）。

    Task<string> StatusAsync() => Task.FromResult(Status());

    Task<string> SetModeAsync(string mode) => Task.FromResult(SetMode(mode));

    Task<string> HaltAsync(string? reason) => Task.FromResult(Halt(reason));

    Task<string> ResumeAsync() => Task.FromResult(Resume());

    Task<GateConfigView> GetConfigAsync() => Task.FromResult(GetConfig());

    Task<string> SetConfigAsync(GateConfigUpdate update) => Task.FromResult(SetConfig(update));

    /// <summary>异步放行。<c>out</c> 参数无法跨 await，异步面改用回执结构。</summary>
    Task<GateAck> TryApproveAsync(string callId)
        => Task.FromResult(new GateAck(TryApprove(callId, out var message), message));

    /// <summary>异步拒绝。<c>out</c> 参数无法跨 await，异步面改用回执结构。</summary>
    Task<GateAck> TryDenyAsync(string callId, string? reason)
        => Task.FromResult(new GateAck(TryDeny(callId, reason, out var message), message));
}

/// <summary>跨进程命令回执：是否成功 + 原文案（替代无法跨 await 的 out 参数）。</summary>
public readonly record struct GateAck(bool Ok, string Message);

/// <summary>读面（只读快照）。</summary>
public interface ILlmGateQuery
{
    GateStats SnapshotStats();
    IReadOnlyList<LlmCallSpan> SnapshotCalls(string? filter, int take);
    IReadOnlyList<PendingView> SnapshotPending();
    LlmCallSpan? Find(string callId);

    /// <summary>单 API 当日统计/健康快照；API 不存在返回 null。</summary>
    LlmApiStatsView? GetApiStats(string apiId);

    // ---- 异步面（同 ILlmGateControl：进程内直返，跨进程真 await）----

    Task<GateStats> SnapshotStatsAsync() => Task.FromResult(SnapshotStats());

    Task<IReadOnlyList<LlmCallSpan>> SnapshotCallsAsync(string? filter, int take)
        => Task.FromResult(SnapshotCalls(filter, take));

    Task<IReadOnlyList<PendingView>> SnapshotPendingAsync() => Task.FromResult(SnapshotPending());

    Task<LlmCallSpan?> FindAsync(string callId) => Task.FromResult(Find(callId));
}
