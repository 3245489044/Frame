using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UniversalWorkflowFramework.Core.Models;

namespace UniversalWorkflowFramework.StorageFramework.Abstractions;

/// <summary>
/// 资源 + 引用关系存储端口。数据模型复用 UniversalReference 的 <see cref="Resource"/> /
/// <see cref="ResourceIdentifier"/>（Operation.DataStoreDriven 依赖 UniversalReference 底层基础设施）。
/// </summary>
public interface IResourceReferenceStore
{
    Task InitializeAsync(CancellationToken ct = default);

    Task AddResourceAsync(ResourceIdentifier resourceId, IReadOnlyDictionary<string, object>? metadata = null, string? symbol = null, CancellationToken ct = default);

    Task UpdateResourceAsync(ResourceIdentifier resourceId, IReadOnlyDictionary<string, object>? metadata = null, string? symbol = null, CancellationToken ct = default);

    Task<Resource?> GetResourceAsync(ResourceIdentifier resourceId, CancellationToken ct = default);

    Task<IReadOnlyList<Resource>> GetAllResourcesAsync(CancellationToken ct = default);

    Task RemoveResourceAsync(ResourceIdentifier resourceId, CancellationToken ct = default);

    Task AddReferenceAsync(ResourceIdentifier sourceId, ResourceIdentifier targetId, string refType, double strength = 1.0, CancellationToken ct = default);

    /// <summary>
    /// 写边（带写边角色 + 结构化裁决）；relation 内核的唯一写面。
    /// <para><paramref name="role"/> 为开放受控词（business / reconcile / declare）；
    /// 实现具备写前门时返回 Written/Skipped/Denied，不具备时返回 <c>WrittenWithoutPolicy</c>（显式降级，禁伪装）。</para>
    /// </summary>
    Task<ReferenceWriteOutcome> AddReferenceResultAsync(ResourceIdentifier sourceId, ResourceIdentifier targetId, string refType, string role, double strength = 1.0, CancellationToken ct = default);

    Task RemoveReferenceAsync(ResourceIdentifier sourceId, ResourceIdentifier targetId, string refType, CancellationToken ct = default);

    /// <summary>删边（带写边角色 + 结构化裁决；未命中必须显式返回 NotFound，禁静默成功）。</summary>
    Task<ReferenceDeleteOutcome> RemoveReferenceResultAsync(ResourceIdentifier sourceId, ResourceIdentifier targetId, string refType, string role, CancellationToken ct = default);


    Task<IReadOnlyList<ResourceReference>> GetReferencesAsync(ResourceIdentifier resourceId, bool includeIncoming = true, CancellationToken ct = default);

    /// <summary>
    /// 全边枚举（迁移/对账用；返回图中全部引用边，含 <see cref="ResourceReference.CreatedSeq"/>）。
    /// <para>
    /// 缺省 = 不可判定（T 出口）：实现须显式提供；禁以「逐端点取边」冒充全边——
    /// 后者只覆盖已注册端点，未注册端点的边会被静默漏掉（DUP-4/ERR-1）。
    /// </para>
    /// </summary>
    Task<IReadOnlyList<ResourceReference>> GetAllReferencesAsync(CancellationToken ct = default)
        => throw new NotSupportedException(
            "resource-reference-store: 未实现全边枚举（禁以逐端点读冒充；须由边真源实现）");
}

/// <summary>一条引用关系记录。</summary>
public sealed class ResourceReference
{
    public ResourceIdentifier Source { get; set; } = new();
    public ResourceIdentifier Target { get; set; } = new();
    public string RefType { get; set; } = string.Empty;
    public double Strength { get; set; } = 1.0;
    public bool IsIncoming { get; set; }

    /// <summary>
    /// 图内单调创建序号（0 = 未盖章；与 <c>EdgeDoc.CreatedSeq</c> 同源）。
    /// <para>反向读口（member→containers）的时序序**唯一合法载体**：禁按键名 ordinal 冒充时序
    /// （否则「最近一次归属」会被键名排序伪装，属错误判据）。</para>
    /// </summary>
    public long CreatedSeq { get; set; }
}
