using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Operation.DataStoreDriven.Abstractions;
using Usharp.Semantics;

namespace Usharp.Adapters.Declarations;

/// <summary>
/// 声明入库闭环（L6）：把磁盘 <c>.ushar</c> 声明导入配置库（<c>usharp/**</c> 键域），
/// 返回可注册为运行期唯一声明源的后端声明库（<see cref="IDeclarationStore"/>）。
/// <para>
/// 迁移期口径：磁盘每次引导**覆盖**入库（磁盘 = 导入真源，保证库与盘一致）；装载面经
/// <c>DeclarationStoreAccess</c> 读库。fully 切 primary 后可停用导入（退役磁盘读）。
/// </para>
/// </summary>
public static class DeclarationStoreBootstrap
{
    /// <summary>前缀域：逻辑名 <c>workflows/task-provision</c> ⇒ 配置键 <c>usharp/workflows/task-provision</c>。</summary>
    public const string Prefix = "usharp/";

    /// <summary>构建后端声明库并把磁盘 <c>.ushar</c> 导入库；<paramref name="diskRoot"/> 缺/不存在 ⇒ 仅返回空库。</summary>
    /// <remarks>兼容入口只返回存储；删除失败会通过 <see cref="DeclarationStoreSyncDiagnostics"/> 报告。
    /// 需要逐项删除结果的调用方应改用 <see cref="BuildAndSyncAsync"/>。</remarks>
    public static async Task<IDeclarationStore> BuildAndImportAsync(
        IConfigStore configStore, string? diskRoot, Func<string, string?>? logicalNameOf = null, CancellationToken ct = default)
    {
        var result = await BuildAndSyncAsync(configStore, diskRoot, logicalNameOf, ct).ConfigureAwait(false);
        DeclarationStoreSyncDiagnostics.Report(result);
        return result.Store;
    }

    /// <summary>
    /// 磁盘 → 后端全量对账：upsert 当前文件，并删除后端前缀域中已消失的逻辑名。
    /// 后端不支持删除时不会抛异常或假装成功；<see cref="DeclarationSyncResult.ObsoleteNotDeleted"/>
    /// 与 <see cref="DeclarationSyncResult.Warnings"/> 明确列出未完成项。
    /// </summary>
    public static async Task<DeclarationSyncResult> BuildAndSyncAsync(
        IConfigStore configStore, string? diskRoot, Func<string, string?>? logicalNameOf = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(configStore);
        var backend = new ConfigDeclarationBackend(configStore);
        return await SynchronizeAsync(backend, Prefix, diskRoot, logicalNameOf, ct).ConfigureAwait(false);
    }

    /// <summary>通用外部后端对账入口；删除能力通过 <see cref="IDeclarationDeleteBackend"/> 可选提供。</summary>
    public static async Task<DeclarationSyncResult> SynchronizeAsync(
        IDeclarationBackend backend, string prefix, string? diskRoot,
        Func<string, string?>? logicalNameOf = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(backend);
        prefix ??= string.Empty;
        IDeclarationStore store = backend is IDeclarationDeleteBackend deleteCapability
            ? new DeletableBackendDeclarationStore(deleteCapability, prefix)
            : new BackendDeclarationStore(backend, prefix);
        if (string.IsNullOrWhiteSpace(diskRoot) || !Directory.Exists(diskRoot))
        {
            return new DeclarationSyncResult(store, 0, Array.Empty<string>(), Array.Empty<string>(),
                new[] { $"磁盘声明根不存在，未执行删除对账：{diskRoot}" });
        }

        var disk = new FileDeclarationStore(diskRoot, logicalNameOf);
        var entries = await disk.ListAsync(ct).ConfigureAwait(false);
        var desired = new HashSet<string>(StringComparer.Ordinal);
        var written = 0;
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(entry.LogicalName)) continue;
            var logicalName = UsharpSourceLoader.NormalizeLogicalName(entry.LogicalName);
            desired.Add(logicalName);
            await store.PutAsync(entry with { LogicalName = logicalName }, ct).ConfigureAwait(false);
            written++;
        }

        var existing = await store.ListAsync(ct).ConfigureAwait(false);
        var obsolete = existing
            .Select(e => UsharpSourceLoader.NormalizeLogicalName(e.LogicalName))
            .Where(name => !desired.Contains(name))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        var deleted = new List<string>();
        var notDeleted = new List<string>();
        var warnings = new List<string>();

        if (obsolete.Count > 0 && backend is not IDeclarationDeleteBackend)
        {
            notDeleted.AddRange(obsolete);
            warnings.Add($"后端不支持删除：{obsolete.Count} 个陈旧声明键未清理（{string.Join(", ", obsolete)}）。");
        }
        else if (backend is IDeclarationDeleteBackend deleteBackend)
        {
            foreach (var name in obsolete)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    await deleteBackend.DeleteAsync(prefix + name, ct).ConfigureAwait(false);
                    deleted.Add(name);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    notDeleted.Add(name);
                    warnings.Add($"删除陈旧声明 '{name}' 失败：{ex.GetType().Name}: {ex.Message}");
                }
            }
        }

        return new DeclarationSyncResult(store, written, deleted, notDeleted, warnings);
    }
}
