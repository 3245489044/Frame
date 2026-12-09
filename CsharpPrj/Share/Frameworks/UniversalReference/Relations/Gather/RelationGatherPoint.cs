using UniversalWorkflowFramework.Relations.Kernel;

namespace UniversalWorkflowFramework.Relations.Gather;

/// <summary>
/// 关系聚拢点实现：把「operation 解析 / 端点 provision / 写读转发」收到单一求值入口。
/// <para>调用方不持 operation 字面量、不直连 <c>IResourceReferenceStore</c>；域差异全部经
/// <see cref="RelationAdapterRegistry"/> 数据化。</para>
/// </summary>
public sealed class RelationGatherPoint : IRelationGatherPoint, IRelationGatherPointByEdge
{
    private readonly IRelationCommandPort _commands;
    private readonly IRelationQueryPort _queries;
    private readonly RelationPlanCatalog _catalog;
    private readonly RelationAdapterRegistry _adapters;
    private readonly IRelationDiagnostics? _diagnostics;
    private readonly IRelationTransactionPort? _transactions;
    private readonly Func<IEntityMaterializer?>? _materializerOf;

    public RelationGatherPoint(
        IRelationCommandPort commands,
        IRelationQueryPort queries,
        RelationPlanCatalog catalog,
        RelationAdapterRegistry adapters,
        IRelationDiagnostics? diagnostics = null,
        IRelationTransactionPort? transactions = null,
        Func<IEntityMaterializer?>? materializerOf = null)
    {
        _commands = commands ?? throw new ArgumentNullException(nameof(commands));
        _queries = queries ?? throw new ArgumentNullException(nameof(queries));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _adapters = adapters ?? throw new ArgumentNullException(nameof(adapters));
        _diagnostics = diagnostics;
        _transactions = transactions;
        _materializerOf = materializerOf;
    }

    // 与写入口同源：命令端口的 Describe 已含 [Edge] 声明/废弃校验，禁在本层直读目录绕过策略。
    public RelationOperation? Describe(string operation) => _commands.Describe(operation);

    public async Task<RelationResult> InvokeAsync(
        RelationIntent intent, RelationRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var operation = ResolveOperation(request, intent);
        if (operation is null)
            return RelationResults.Rejected(string.Empty, null,
                string.IsNullOrWhiteSpace(request.Operation)
                    ? $"未提供 operation（edge+intent={intent}；须在 [Relation] 声明，或用 InvokeByEdgeAsync）"
                    : $"operation '{request.Operation}' 与 intent={intent} 不匹配（声明面为 remove 时只能用于 Remove）");

        return await InvokeCoreAsync(intent, operation, request, ct).ConfigureAwait(false);
    }

    public async Task<RelationResult> InvokeByEdgeAsync(
        string edge, RelationIntent intent, RelationRequest request, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(edge);
        ArgumentNullException.ThrowIfNull(request);

        var operation = _catalog.ResolveByEdge(edge, remove: intent == RelationIntent.Remove);
        if (operation is null)
            return RelationResults.Rejected(edge, edge, $"edge '{edge}' 未声明唯一 {(intent == RelationIntent.Remove ? "remove" : "ensure")} operation");

        return await InvokeCoreAsync(intent, operation.Id, request, ct).ConfigureAwait(false);
    }

    public Task<RelationResult> InvokeByOperationAsync(
        string operation, RelationIntent intent, RelationRequest request, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentNullException.ThrowIfNull(request);
        return InvokeCoreAsync(intent, operation, request, ct);
    }

    public Task<RelationQueryResult> DeriveAsync(string deriveId, RelationScope scope, CancellationToken ct = default)
        => _queries.DeriveAsync(deriveId, scope, ct);

    private async Task<RelationResult> InvokeCoreAsync(
        RelationIntent intent, string operation, RelationRequest request, CancellationToken ct)
    {
        var plan = _catalog.Resolve(operation);
        if (plan is null)
            return RelationResults.Rejected(operation, null, $"operation '{operation}' 未在 [Relation] 声明");

        // K4：装配了事务端口 ⇒ provision + edge 走同一事务；body 抛 ⇒ 整组回滚（禁悬挂边/漏 provision）。
        if (intent == RelationIntent.Ensure && _transactions is { } transactions)
        {
            return await InvokeAtomicEnsureAsync(plan, operation, request, transactions, ct).ConfigureAwait(false);
        }

        var diagnostics = new List<string>();
        // provision 只在写入方向发生（删除方向补建端点会复活镜像，语义相反）。
        if (intent == RelationIntent.Ensure)
        {
            var provision = await EnsureProvisionedAsync(plan, request, diagnostics, ct).ConfigureAwait(false);
            if (!provision.ok)
                return new RelationResult(false, operation, plan.Edge, 0, diagnostics, RelationOutcome.Rejected);
        }

        var result = intent == RelationIntent.Remove
            ? await _commands.RemoveAsync(operation, request, ct).ConfigureAwait(false)
            : await _commands.EnsureAsync(operation, request, ct).ConfigureAwait(false);

        // provision 诊断一并回传：未注册实体/适配器异常不得只写进旁路诊断而丢失。
        return diagnostics.Count == 0
            ? result
            : result with { Diagnostics = result.Diagnostics.Concat(diagnostics).ToArray() };
    }

    /// <summary>
    /// 事务内提交（K4）：provision 与 edge 同事务；provision 失败或边写失败 ⇒ body 抛 ⇒ 载体回滚。
    /// <para>未提交 ⇒ 显式拒绝（body 的返回值不得当成功，可能已被回滚）。</para>
    /// </summary>
    private async Task<RelationResult> InvokeAtomicEnsureAsync(
        RelationOperation plan, string operation, RelationRequest request,
        IRelationTransactionPort transactions, CancellationToken ct)
    {
        var diagnostics = new List<string>();
        RelationResult? captured = null;
        string? failureReason = null;

        var outcome = await transactions.ExecuteAsync(async token =>
        {
            var provision = await EnsureProvisionedAsync(plan, request, diagnostics, token).ConfigureAwait(false);
            if (!provision.ok)
            {
                failureReason = "provision-failed";
                throw new InvalidOperationException("relation-provision-failed");
            }

            captured = await _commands.EnsureAsync(operation, request, token).ConfigureAwait(false);
            if (captured is { Ok: false })
            {
                failureReason = "edge-write-failed";
                throw new InvalidOperationException("relation-edge-write-failed");
            }
        }, ct).ConfigureAwait(false);

        if (!outcome.IsCommitted)
        {
            return RelationResults.Rejected(
                operation, plan.Edge,
                outcome.Reason ?? failureReason ?? "relation-transaction-rolled-back");
        }

        if (captured is null)
            return RelationResults.Rejected(operation, plan.Edge, "relation-transaction-empty");

        return diagnostics.Count == 0
            ? captured
            : captured with { Diagnostics = captured.Diagnostics.Concat(diagnostics).ToArray() };
    }

    /// <summary>
    /// 端点 provision（谁建实体谁建镜像）：声明面 <c>provision=</c> 给定实体集（缺省 = src+tgt）；
    /// 未注册 ⇒ 跳过并记诊断（不静默）。同一 (实体,键) 只镜像一次。
    /// </summary>
    private async Task<(bool ok, List<string> diagnostics)> EnsureProvisionedAsync(
        RelationOperation plan, RelationRequest request, List<string> diagnostics, CancellationToken ct)
    {
        var entities = string.IsNullOrWhiteSpace(plan.Provision)
            ? new[] { plan.Source, plan.Target }
            : plan.Provision.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var ok = true;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var materializer = _materializerOf?.Invoke();
        foreach (var entity in entities)
        {
            // 单一执行原语（B5）：装配了物化端口 ⇒ 逐载体 probe → repair → re-probe，
            // 不再按实体名走「只建端点」的弱供给链（端点可用但行缺失会被判成成功）。
            if (materializer is not null)
            {
                foreach (var key in KeysOf(entity, plan, request))
                {
                    if (!seen.Add(entity + "|" + key)) continue;
                    try
                    {
                        var receipt = await materializer.MaterializeAsync(entity, key, ct).ConfigureAwait(false);
                        if (receipt.AllRequiredPresent) continue;

                        var unmet = receipt.MissingCarriers.Count > 0
                            ? receipt.MissingCarriers
                            : receipt.UnobservableCarriers;
                        diagnostics.Add(
                            $"carrier-missing：{entity}:{key}｜outcome={receipt.Outcome}｜missing=[{string.Join(",", unmet)}]（{plan.Edge}）");
                        _diagnostics?.RelationWriteUnavailable(plan.Id, plan.Edge, "carrier-missing", entity, key);
                        ok = false;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        diagnostics.Add($"provision-failed：{entity}:{key}｜{ex.GetType().Name}: {ex.Message}");
                        _diagnostics?.RelationWriteUnavailable(plan.Id, plan.Edge, "provision-failed", entity, key);
                        ok = false;
                    }
                }

                continue;
            }

            var provision = _adapters.TryGet(entity);
            if (provision is null)
            {
                // 声明对称性（P2）：被 exists= 探针判定的端点若同时声明了 provision=，缺适配器即「声明了必补却不补」，
                // 软跳过会把它推给下游写前门变成「端点缺失」拒绝（症状离根因极远）⇒ 此处硬失败。
                var required = (string.Equals(entity, plan.Source, StringComparison.Ordinal) && plan.Probes("src"))
                               || (string.Equals(entity, plan.Target, StringComparison.Ordinal) && plan.Probes("tgt"));
                var detail = required
                    ? $"provision-unregistered-required：实体 '{entity}' 由 exists= 判定却无 provision 适配器（{plan.Edge}）"
                    : $"provision-unregistered：实体 '{entity}' 未注册 provision 适配器（{plan.Edge}）";
                diagnostics.Add(detail);
                _diagnostics?.RelationWriteUnavailable(
                    plan.Id, plan.Edge, required ? "provision-unregistered-required" : "provision-unregistered", entity,
                    string.Equals(entity, plan.Target, StringComparison.Ordinal) && request.Targets().Count > 0
                        ? request.Targets()[0]
                        : request.SourceKey);
                if (required) ok = false;
                continue;
            }

            foreach (var key in KeysOf(entity, plan, request))
            {
                if (!seen.Add(entity + "|" + key)) continue;
                try
                {
                    await provision(key, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // provision 失败必须终止写入（否则会写出指向未创建实体的悬挂边），并带出原始异常信息。
                    diagnostics.Add($"provision-failed：{entity}:{key}｜{ex.GetType().Name}: {ex.Message}");
                    _diagnostics?.RelationWriteUnavailable(plan.Id, plan.Edge, "provision-failed", entity, key);
                    ok = false;
                }
            }
        }

        return (ok, diagnostics);
    }

    /// <summary>该端点实体在本请求中对应的键集（批量 arity=many 逐键 provision）。</summary>
    private static IEnumerable<string> KeysOf(string entity, RelationOperation plan, RelationRequest request)
    {
        if (string.Equals(entity, plan.Source, StringComparison.Ordinal))
        {
            if (!string.IsNullOrWhiteSpace(request.SourceKey)) yield return request.SourceKey;
            yield break;
        }

        if (!string.Equals(entity, plan.Target, StringComparison.Ordinal)) yield break;

        foreach (var key in request.Targets())
        {
            if (!string.IsNullOrWhiteSpace(key)) yield return key;
        }
    }

    private string? ResolveOperation(RelationRequest request, RelationIntent intent)
    {
        if (string.IsNullOrWhiteSpace(request.Operation)) return null;

        // intent 必须与声明面方向一致：用 ensure 入口执行 remove operation 会反向删边并额外 provision。
        var plan = _catalog.Resolve(request.Operation);
        if (plan is null) return request.Operation; // 交给 InvokeCore 报「未声明」

        var declaredRemove = plan.IsRemove();
        return declaredRemove == (intent == RelationIntent.Remove) ? request.Operation : null;
    }
}
