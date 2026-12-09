using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UniversalWorkflowFramework.Core.Models;

namespace UniversalWorkflowFramework.Relations.Mounting;

/// <summary>
/// 实体键文法（域自持；框架不拼串）。归一失败必须给出原因，禁静默丢键。
/// </summary>
public interface IEntityKeyGrammar
{
    /// <summary>归一：去空白 / 命名空间 / 实例身份；失败返回 false + reason。</summary>
    bool TryNormalize(string raw, string? ns, out string key, out string reason);

    /// <summary>端点键（图端点）与行键的映射；域自行拥有。</summary>
    string EndpointKey(string key, string? ns);

    /// <summary>
    /// 行键候选（规范形态优先、兼容形态兜底；空集 ⇒ 键不可解析）。
    /// <para>缺省 = 归一后的单键；多形态行键（规范键 + 只读兼容裸键）由域覆写，不得在调用点各写一套。</para>
    /// </summary>
    IReadOnlyList<string> RowKeyCandidates(string raw)
    {
        if (TryNormalize(raw, null, out var key, out _) && !string.IsNullOrWhiteSpace(key))
        {
            return new[] { key };
        }

        return Array.Empty<string>();
    }
}

/// <summary>
/// 实体域 SPI（轴 A）：键文法 / 存在性探针 / 端点镜像。
/// <para>未装配探针或镜像 ⇒ 保留 null，由网关按姿态可见化（不伪装成事实）。</para>
/// </summary>
public interface IEntityDomain
{
    string EntityType { get; }

    IEntityKeyGrammar Keys { get; }

    /// <summary>行存在性探针（域级；实体可用性由关系写前 <c>IEntityExistenceProbe</c> 按载体判定）。</summary>
    IRowExistence? Probe { get; }

    Func<string, CancellationToken, Task>? Mirror { get; }

    /// <summary>存储域键（行端口解析用；null ⇒ 与 <see cref="EntityType"/> 同名）。</summary>
    string? StoreDomain { get; }

    /// <summary>删除配方名（delete-recipes 声明）；null ⇒ 未声明清理面（调用方须显式 NotApplicable）。</summary>
    string? PurgeRecipe { get; }

    /// <summary>该实体写入的观测表集（切面/账本）；null ⇒ 未声明。</summary>
    IReadOnlyList<string>? ObservationTables { get; }
}

/// <summary>实体域描述（数据化：新增实体 = 注册一行）。</summary>
/// <param name="EntityType">实体类型（与 <c>[FactEntity]</c> 同词表）。</param>
/// <param name="Keys">键文法。</param>
/// <param name="Probe">行存在性探针（未装配 ⇒ null）。</param>
/// <param name="Mirror">端点镜像（未声明 ⇒ null）。</param>
/// <param name="StoreDomain">存储域键（null ⇒ 与实体类型同名）。</param>
/// <param name="PurgeRecipe">删除配方名（null ⇒ 未声明清理面）。</param>
/// <param name="ObservationTables">写入的观测表集（null ⇒ 未声明）。</param>
/// <param name="Endpoint">
/// 端点资源标识投影（键 + 命名空间 → 图端点）。null ⇒ 旧行为 <c>{EntityType, Id=key}</c>。
/// 关系内核 / 载体探针 / 镜像必须共用本投影，禁各自拼 Id / 丢 Location。
/// </param>
/// <param name="Carriers">
/// 声明面载体集（<c>[Carrier]</c> 的运行时投影）。<b>null/空 = 未声明载体集</b> ⇒ 存在性判据不可用
/// （映射状态 = <see cref="EntityMapping.CarriersMissing"/>，只可见化、禁据此拒绝）。
/// <para>
/// 不再承诺「空 ⇒ 回退行+端点两载体」：该回落语义若需要，必须在声明面显式写出，
/// 禁由各消费方各判一套（同一事实两个真值）。
/// </para>
/// </param>
public sealed record EntityDomain(
    string EntityType,
    IEntityKeyGrammar Keys,
    IRowExistence? Probe = null,
    Func<string, CancellationToken, Task>? Mirror = null,
    string? StoreDomain = null,
    string? PurgeRecipe = null,
    IReadOnlyList<string>? ObservationTables = null,
    IReadOnlyList<EntityCarrierSpec>? Carriers = null,
    Func<string, string?, ResourceIdentifier>? Endpoint = null) : IEntityDomain
{
    /// <summary>端点资源标识（域自持键文法；与镜像/关系内核/探针同源）。</summary>
    public ResourceIdentifier EndpointOf(string key, string? ns)
        => Endpoint?.Invoke(key, ns)
           ?? new ResourceIdentifier { ResourceType = EntityType, Id = key };
}

/// <summary>
/// 声明面载体（<c>[Carrier]</c> 的运行时投影）：落点/键模板/必要性/探针与修复符号。
/// <para>探针/修复符号由适配器解析（L3 不感知存储）；未解析 ⇒ Unknown（不得折叠 Missing）。</para>
/// </summary>
/// <param name="CarrierId">载体 id。</param>
/// <param name="Place">落点（存储域/图/池）。</param>
/// <param name="KeyTemplate">键模板（<c>{key}</c> 由实体键替换）。</param>
/// <param name="Requirement">必要性。</param>
/// <param name="ProbeId">探针符号。</param>
/// <param name="RepairId">修复符号（空 ⇒ 不可修复）。</param>
/// <param name="ProducerId">
/// 生产者 id（声明面 <c>producer=</c> 的运行时投影）：required 载体必须登记「谁写」。
/// <para>供给闭包口径 <c>supply(c) = producer(c) ∪ repair(c)</c>：有生产者即视为可兑现，
/// 不再要求该载体可事后修复（行载体 <c>repair=unsupported</c> 正是此形态）。</para>
/// </param>
public sealed record EntityCarrierSpec(
    string CarrierId,
    string Place,
    string KeyTemplate,
    CarrierRequirement Requirement,
    string ProbeId,
    string RepairId,
    string? ProducerId = null);

/// <summary>
/// 实体域注册表（唯一注册点；网关不认识 history/task/node 字符串）。
/// </summary>
public sealed class EntityDomainRegistry
{
    private readonly Dictionary<string, IEntityDomain> _domains = new(StringComparer.Ordinal);

    /// <summary>注册域（重复 ⇒ 抛：禁静默覆盖）。</summary>
    public void Register(IEntityDomain domain)
    {
        ArgumentNullException.ThrowIfNull(domain);
        ArgumentException.ThrowIfNullOrWhiteSpace(domain.EntityType);
        if (!_domains.TryAdd(domain.EntityType, domain))
            throw new InvalidOperationException($"实体域重复注册：{domain.EntityType}（单一实现原则）");
    }

    /// <summary>取域（未注册 ⇒ null）。</summary>
    public IEntityDomain? TryGet(string entityType)
        => !string.IsNullOrWhiteSpace(entityType) && _domains.TryGetValue(entityType, out var found) ? found : null;

    /// <summary>已注册域数（结构计数，门禁判据）。</summary>
    public int Count => _domains.Count;

    /// <summary>已注册实体类型（只读快照；门禁对账用）。</summary>
    public IReadOnlyList<string> RegisteredTypes => _domains.Keys.OrderBy(static k => k, StringComparer.Ordinal).ToList();

    /// <summary>解析完整域描述（生命周期 kernel 的唯一取用面；未注册 ⇒ null）。</summary>
    public EntityDomain? TryResolve(string entityType)
        => TryGet(entityType) is EntityDomain descriptor ? descriptor : null;
}

/// <summary>身份键文法（history / task / session：trim 后非空即可；保留实例身份）。</summary>
public sealed class IdentityKeyGrammar : IEntityKeyGrammar
{
    public static readonly IdentityKeyGrammar Instance = new();

    public bool TryNormalize(string raw, string? ns, out string key, out string reason)
    {
        key = (raw ?? string.Empty).Trim();
        reason = key.Length == 0 ? "empty-key" : string.Empty;
        return key.Length > 0;
    }

    public string EndpointKey(string key, string? ns) => key;
}

/// <summary>
/// 节点键文法：trim 后非空；**保留 <c>{node}@{instance}</c> 的实例身份**（设计单 §2.3），
/// 不剥 <c>@</c>/<c>:</c> 前缀（那会破坏端点身份）。
/// </summary>
public sealed class NodeKeyGrammar : IEntityKeyGrammar
{
    public static readonly NodeKeyGrammar Instance = new();

    public bool TryNormalize(string raw, string? ns, out string key, out string reason)
    {
        key = (raw ?? string.Empty).Trim();
        reason = key.Length == 0 ? "empty-node-key" : string.Empty;
        return key.Length > 0;
    }

    public string EndpointKey(string key, string? ns) => key;
}
