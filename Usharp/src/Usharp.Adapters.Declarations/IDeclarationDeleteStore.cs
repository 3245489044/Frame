using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Usharp.Semantics;

namespace Usharp.Adapters.Declarations;

/// <summary>
/// 可按键域列举/删除的后端扩展（E39）。<see cref="ConfigDeclarationBackend"/> 实现；
/// 外部 <see cref="IDeclarationBackend"/> 不实现时，同步报告会明确列出未能清理的陈旧键。
/// </summary>
public interface IDeclarationDeleteBackend : IDeclarationBackend
{
    /// <summary>删除完整存储键；不存在视为成功。</summary>
    Task DeleteAsync(string key, CancellationToken ct = default);
}

/// <summary>
/// 带逻辑名删除能力的后端声明存储（E39）。仅在后端实现 <see cref="IDeclarationDeleteBackend"/> 时返回；
/// 其余情况仍返回普通 <see cref="BackendDeclarationStore"/>，调用方不得据此假定可删除。
/// </summary>
public sealed class DeletableBackendDeclarationStore : IDeclarationStore, IDeclarationDeleteStore
{
    private readonly IDeclarationDeleteBackend _backend;
    private readonly string _prefix;
    private readonly BackendDeclarationStore _inner;

    public DeletableBackendDeclarationStore(IDeclarationDeleteBackend backend, string prefix = "", string? lib = null)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _prefix = prefix ?? string.Empty;
        _inner = new BackendDeclarationStore(backend, prefix, lib);
    }

    public Task<IReadOnlyList<DeclarationEntry>> ListAsync(CancellationToken ct = default) => _inner.ListAsync(ct);

    public Task<DeclarationEntry?> GetAsync(string logicalName, CancellationToken ct = default) => _inner.GetAsync(logicalName, ct);

    public Task<bool> ExistsAsync(string logicalName, CancellationToken ct = default) => _inner.ExistsAsync(logicalName, ct);

    public Task PutAsync(DeclarationEntry entry, CancellationToken ct = default) => _inner.PutAsync(entry, ct);

    public Task DeleteAsync(string logicalName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(logicalName)) return Task.CompletedTask;
        var normalized = UsharpSourceLoader.NormalizeLogicalName(logicalName);
        return _backend.DeleteAsync(_prefix + normalized, ct);
    }
}

/// <summary>声明同步结果：已写入、已删除、未能删除及明确警告。</summary>
public sealed record DeclarationSyncResult(
    IDeclarationStore Store,
    int Written,
    IReadOnlyList<string> Deleted,
    IReadOnlyList<string> ObsoleteNotDeleted,
    IReadOnlyList<string> Warnings)
{
    /// <summary>是否完成完全对账；false 时调用方不得声称“库≡盘”。</summary>
    public bool IsFullySynchronized => ObsoleteNotDeleted.Count == 0 && Warnings.Count == 0;
}

/// <summary>兼容入口的可见告警出口；宿主可订阅并接入既有日志/诊断体系。</summary>
public static class DeclarationStoreSyncDiagnostics
{
    /// <summary>每条同步警告触发一次；参数为完整警告文本。无订阅者时写 stderr，保证不静默。</summary>
    public static event Action<string>? WarningReported;

    internal static void Report(DeclarationSyncResult result)
    {
        foreach (var warning in result.Warnings)
        {
            var handlers = WarningReported;
            if (handlers is null)
                Console.Error.WriteLine("声明同步警告：" + warning);
            else
                handlers.Invoke(warning);
        }
    }
}
