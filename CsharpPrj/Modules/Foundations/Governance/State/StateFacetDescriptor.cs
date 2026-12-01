using System;
using System.Collections.Generic;

namespace Modules.Governance.State;

/// <summary>
/// 状态类（8 类，受控词）：按**语义**分类，不按模块分类。
/// <para>每类只允许一种写原语（见 <see cref="StateWritePrimitives"/>）；类与原语的对应是全仓唯一映射。</para>
/// </summary>
public enum StateClass
{
    /// <summary>事实：发生过的、append-only。</summary>
    Fact = 0,

    /// <summary>快照：可折叠的当前值。</summary>
    Snapshot = 1,

    /// <summary>意图：待执行的请求。</summary>
    Intent = 2,

    /// <summary>判定：成败与失败类别。</summary>
    Verdict = 3,

    /// <summary>计量：已用 / 预留 / 上限。</summary>
    Meter = 4,

    /// <summary>租约：谁有执行权。</summary>
    Lease = 5,

    /// <summary>政策：阈值与规则（装配期写入，运行期只读）。</summary>
    Policy = 6,

    /// <summary>游标：消费进度。</summary>
    Cursor = 7,
}

/// <summary>写原语（只允许三种）：状态变更的唯一入口形态。</summary>
public enum StateWritePrimitive
{
    /// <summary>一组原子变更 + 版本 + 幂等（快照 / 意图 / 政策）。</summary>
    Commit = 0,

    /// <summary>状态机转移（幂等 trigger；租约 / 生命周期）。</summary>
    Transition = 1,

    /// <summary>追加一条事实或计量（事实 / 判定 / 计量 / 游标）。</summary>
    Record = 2,
}

/// <summary>状态格生命周期（决定持久化策略）：Transient 进程内不落盘；Live 进程内可投影；Durable 跨重启；Terminal 终态。</summary>
public enum StateCellLifecycle
{
    /// <summary>轮内暂存（重启即失，允许）。</summary>
    Transient = 0,

    /// <summary>进程内在途（重启即空，但必须可见化）。</summary>
    Live = 1,

    /// <summary>跨重启可见（必须声明载体）。</summary>
    Durable = 2,

    /// <summary>终态（有界保留后由快照接管）。</summary>
    Terminal = 3,
}

/// <summary>状态类 → 写原语的单表映射（新增状态类只改本表；禁各切面自判）。</summary>
public static class StateWritePrimitives
{
    /// <summary>该状态类唯一允许的写原语（未声明状态类 ⇒ 抛，不静默缺省）。</summary>
    public static StateWritePrimitive For(StateClass stateClass) => stateClass switch
    {
        StateClass.Fact => StateWritePrimitive.Record,
        StateClass.Snapshot => StateWritePrimitive.Commit,
        StateClass.Intent => StateWritePrimitive.Commit,
        StateClass.Verdict => StateWritePrimitive.Record,
        StateClass.Meter => StateWritePrimitive.Record,
        StateClass.Lease => StateWritePrimitive.Transition,
        StateClass.Policy => StateWritePrimitive.Commit,
        StateClass.Cursor => StateWritePrimitive.Record,
        _ => throw new ArgumentOutOfRangeException(nameof(stateClass), stateClass, "状态类未在受控词内。"),
    };
}

/// <summary>状态目录声明维护的违规项（受控码 + 说明；空表 = 声明自洽）。</summary>
public sealed record StateFacetFault(string Code, string Message);

/// <summary>
/// 一个状态 facet 的声明（不可变）：facet 受控词 + 状态类 + 允许出现的层 + 唯一 Owner + 生命周期 + 读投影白名单。
/// <para>纪律：① 一个 facet 一个 Owner（生命周期最长的权威写入点，不是最方便的调用点）；
/// ② facet 词表由消费方（产品）声明，框架不解释含义；③ Durable 必须声明载体。</para>
/// </summary>
/// <param name="Facet">facet 受控词（非空；全目录唯一）。</param>
/// <param name="Class">状态类（决定唯一写原语）。</param>
/// <param name="ScopeKinds">允许出现的层（子层不得写父层专属 facet）。</param>
/// <param name="Owner">唯一写者（模块 / 端口名）。</param>
/// <param name="Lifecycle">生命周期（决定持久化策略）。</param>
/// <param name="DurableCarrier">Durable 载体标识（非 Durable ⇒ null）。</param>
/// <param name="Projections">允许的读投影白名单（未登记投影 = 违规；空表 = 无读投影）。</param>
public sealed record StateFacetDescriptor(
    string Facet,
    StateClass Class,
    IReadOnlyList<StateScopeKind> ScopeKinds,
    string Owner,
    StateCellLifecycle Lifecycle,
    string? DurableCarrier,
    IReadOnlyList<string> Projections)
{
    /// <summary>该 facet 唯一允许的写原语（由状态类派生，不单独声明）。</summary>
    public StateWritePrimitive Primitive => StateWritePrimitives.For(Class);

    /// <summary>是否可出现在指定层（未声明 ⇒ false）。</summary>
    public bool AllowsScope(StateScopeKind kind)
    {
        foreach (var candidate in ScopeKinds)
        {
            if (candidate == kind) return true;
        }

        return false;
    }

    /// <summary>是否允许某读投影（未登记 ⇒ false；空表 ⇒ 全部禁止）。</summary>
    public bool AllowsProjection(string? projection)
    {
        if (string.IsNullOrWhiteSpace(projection)) return false;
        foreach (var candidate in ScopeProjectionsSafe)
        {
            if (string.Equals(candidate, projection.Trim(), StringComparison.Ordinal)) return true;
        }

        return false;
    }

    private IReadOnlyList<string> ScopeProjectionsSafe => Projections ?? Array.Empty<string>();

    /// <summary>形态校验（不合格 ⇒ 抛；目录校验与单条自检共用同一判据）。</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Facet))
        {
            throw new ArgumentException("StateFacetDescriptor.Facet 不可为空。", nameof(Facet));
        }

        if (!Enum.IsDefined(Class))
        {
            throw new ArgumentOutOfRangeException(nameof(Class), Class, "状态类未在受控词内。");
        }

        if (!Enum.IsDefined(Lifecycle))
        {
            throw new ArgumentOutOfRangeException(nameof(Lifecycle), Lifecycle, "生命周期未在受控词内。");
        }

        if (string.IsNullOrWhiteSpace(Owner))
        {
            throw new ArgumentException("StateFacetDescriptor.Owner 不可为空（一个 facet 必须有一个唯一写者）。", nameof(Owner));
        }

        if (ScopeKinds is null || ScopeKinds.Count == 0)
        {
            throw new ArgumentException("StateFacetDescriptor.ScopeKinds 不可为空。", nameof(ScopeKinds));
        }

        foreach (var kind in ScopeKinds)
        {
            if (!Enum.IsDefined(kind))
            {
                throw new ArgumentOutOfRangeException(nameof(ScopeKinds), kind, "作用域层级未在受控词内。");
            }
        }

        if (Lifecycle == StateCellLifecycle.Durable && string.IsNullOrWhiteSpace(DurableCarrier))
        {
            throw new ArgumentException(
                "Durable 状态必须声明载体（否则跨重启语义不明）。", nameof(DurableCarrier));
        }
    }
}

/// <summary>
/// 状态目录的通用校验（机制层）：只校验声明之间的自洽，不解释任何 facet 语义。
/// <para>产品目录（如 <c>AgentStateCatalog</c>）在其上再补领域约束（与数据面词表不重名等）。</para>
/// </summary>
public static class StateFacetCatalog
{
    /// <summary>声明自洽校验（纯函数）；空表 = 可对外使用。</summary>
    public static IReadOnlyList<StateFacetFault> Validate(IReadOnlyList<StateFacetDescriptor>? declarations)
    {
        var faults = new List<StateFacetFault>();

        if (declarations is null || declarations.Count == 0)
        {
            faults.Add(new("state-facet-empty", "状态目录未声明任何 facet。"));
            return faults;
        }

        var seenFacets = new HashSet<string>(StringComparer.Ordinal);

        foreach (var declaration in declarations)
        {
            if (declaration is null)
            {
                faults.Add(new("state-facet-null", "状态目录含空声明。"));
                continue;
            }

            try
            {
                declaration.Validate();
            }
            catch (ArgumentException exception)
            {
                faults.Add(new("state-facet-invalid", $"{declaration.Facet}: {exception.Message}"));
                continue;
            }

            var facet = declaration.Facet.Trim();
            if (!seenFacets.Add(facet))
            {
                faults.Add(new("state-facet-duplicate", $"facet '{facet}' 被声明多次（facet 必须唯一，一个 facet 只允许一个 Owner）。"));
                continue;
            }

            var scopeSeen = new HashSet<StateScopeKind>();
            foreach (var kind in declaration.ScopeKinds)
            {
                if (!scopeSeen.Add(kind))
                {
                    faults.Add(new("state-facet-scope-duplicate", $"facet '{facet}' 的允许层重复声明 {kind}。"));
                }
            }

            if (declaration.Lifecycle != StateCellLifecycle.Durable
                && !string.IsNullOrWhiteSpace(declaration.DurableCarrier))
            {
                faults.Add(new("state-facet-carrier-unexpected",
                    $"facet '{facet}' 非 Durable 却声明载体 '{declaration.DurableCarrier}'（载体语义错位）。"));
            }

            if (declaration.Projections is { Count: > 0 })
            {
                var projectionSeen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var projection in declaration.Projections)
                {
                    if (string.IsNullOrWhiteSpace(projection))
                    {
                        faults.Add(new("state-facet-projection-empty", $"facet '{facet}' 含空投影声明。"));
                        continue;
                    }

                    if (!projectionSeen.Add(projection.Trim()))
                    {
                        faults.Add(new("state-facet-projection-duplicate",
                            $"facet '{facet}' 的投影 '{projection}' 重复声明。"));
                    }
                }
            }
        }

        return faults;
    }
}
