using System.Threading;
using System.Threading.Tasks;
using UniversalWorkflowFramework.Relations;

namespace Operation.DataStoreDriven.Entities;

/// <summary>
/// 实体生命周期端口（唯一编排面）：落地与清理各一个原语，域差异全部来自注册表数据。
/// <para>实现不得内嵌实体类型字面量分支（新增实体 = 注册一行，不改本端口）。</para>
/// </summary>
public interface IEntityLifecyclePort
{
    /// <summary>落地：行面 → 端点面，两段各自三态。</summary>
    /// <param name="entity">实体引用。</param>
    /// <param name="mode">落地模式。</param>
    /// <param name="ct">取消令牌。</param>
    Task<EntityLandingFacts> LandAsync(
        EntityRef entity, LandingMode mode = LandingMode.EnsureEndpoint, CancellationToken ct = default);

    /// <summary>清理：删除流水线 + 各面复读事实。</summary>
    /// <param name="entity">实体引用。</param>
    /// <param name="mode">清理模式。</param>
    /// <param name="ct">取消令牌。</param>
    Task<EntityPurgeFacts> PurgeAsync(
        EntityRef entity, PurgeMode mode = PurgeMode.Cascade, CancellationToken ct = default);

    /// <summary>物化：逐载体探测 → 缺失修复 → 复读 → 回执（唯一写入口）。</summary>
    /// <param name="entity">实体引用。</param>
    /// <param name="ct">取消令牌。</param>
    Task<MaterializeReceipt> MaterializeAsync(
        EntityRef entity, CancellationToken ct = default);
}
