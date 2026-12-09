using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UniversalWorkflowFramework.StorageFramework.Batch;

namespace UniversalWorkflowFramework.StorageFramework.Delete;

/// <summary>
/// 通用删除入口（引擎级、零领域）：域 recipe 注册表 + 统一流水线
/// Resolve → Guard → Execute → Cascade → Verify → Report。
/// </summary>
public interface IDeleteFabric
{
    /// <summary>整批删除（逐项结果；禁整批静默）。</summary>
    Task<DeleteReceipt> DeleteAsync(DeleteRequest request, CancellationToken ct = default);

    /// <summary>取域 recipe（未注册 / 未解析 ⇒ false，调用方负责可见化拒绝）。</summary>
    bool TryGetRecipe(string domain, out IDeleteRecipe recipe);
}

/// <summary>
/// 删除流水线唯一实现。
/// <para>纪律：本类不含任何具体域分支；域差异只经 <see cref="IDeleteRecipe"/> 数据表达。</para>
/// <para>状态语义：未命中探针 ⇒ <c>Skipped</c>（已证不存在）；探针命中但删除未命中 ⇒ <c>Rejected(probe-delete-mismatch)</c>；
/// 删除后任一声明形态仍存在且版本未前进 ⇒ <c>Rejected(revision-not-advanced)</c>（禁「视为已删除」）；
/// 载体版本前进（逻辑删除/墓碑）⇒ <c>Ok</c>（读己之写由版本对账承担，不靠重查碰运气）。</para>
/// </summary>
public sealed class DeleteFabric : IDeleteFabric
{
    /// <summary>
    /// 级联诊断出口（可选接线）：<c>Skipped</c> 级联过去被当成成功静默计入 executed，
    /// 导致「声明了级联但没生效」不可见。未接线时落 <see cref="System.Diagnostics.Trace"/>，绝不静默丢弃。
    /// </summary>
    public static Action<string, string>? Diagnostics;

    private static void Report(string category, string message)
    {
        var sink = Diagnostics;
        if (sink is not null)
        {
            sink(category, message);
            return;
        }

        System.Diagnostics.Trace.WriteLine($"[DeleteFabric/{category}] {message}");
    }

    private readonly Dictionary<string, IDeleteRecipe> _recipes = new(StringComparer.Ordinal);
    private readonly Func<string, IDeleteRecipe?>? _fallback;

    /// <param name="fallback">未显式注册域的兜底解析（如节点域载体）；null ⇒ 未注册域一律拒绝。</param>
    public DeleteFabric(Func<string, IDeleteRecipe?>? fallback = null)
        => _fallback = fallback;

    /// <summary>登记域配方（同域重复登记 = 后写覆盖；装配期只应一次）。</summary>
    public DeleteFabric Register(IDeleteRecipe recipe)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        _recipes[recipe.Domain] = recipe;
        return this;
    }

    /// <inheritdoc />
    public bool TryGetRecipe(string domain, out IDeleteRecipe recipe)
    {
        recipe = null!;
        if (string.IsNullOrWhiteSpace(domain)) return false;
        if (_recipes.TryGetValue(domain.Trim(), out var registered))
        {
            recipe = registered;
            return true;
        }

        var resolved = _fallback?.Invoke(domain.Trim());
        if (resolved is null) return false;
        recipe = resolved;
        return true;
    }

    /// <inheritdoc />
    public async Task<DeleteReceipt> DeleteAsync(DeleteRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var keys = request.SafeKeys;
        if (keys.Count == 0) return DeleteReceipt.Empty;

        if (!TryGetRecipe(request.Domain, out var recipe))
        {
            return new DeleteReceipt(keys
                .Select(k => DeleteItemOutcome.Rejected(k, $"domain-not-registered:{request.Domain}"))
                .ToArray());
        }

        var items = new List<DeleteItemOutcome>(keys.Count);
        foreach (var key in keys)
        {
            ct.ThrowIfCancellationRequested();
            items.Add(await DeleteOneAsync(recipe, key, request, ct).ConfigureAwait(false));
        }

        return new DeleteReceipt(items);
    }

    private static async Task<DeleteItemOutcome> DeleteOneAsync(
        IDeleteRecipe recipe, string requestedKey, DeleteRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(requestedKey))
            return DeleteItemOutcome.Rejected(requestedKey ?? string.Empty, "key-empty");

        var candidates = (recipe.ResolveKeys(requestedKey) ?? Array.Empty<string>())
            .Where(static k => !string.IsNullOrWhiteSpace(k))
            .Select(static k => k.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (candidates.Length == 0)
            return DeleteItemOutcome.Rejected(requestedKey, "key-not-resolvable");

        var guard = await recipe.GuardAsync(candidates[0], request, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(guard))
            return DeleteItemOutcome.Rejected(requestedKey, $"guard:{guard}");

        string carrierKey;
        string? probeEvidence = null;
        var probed = new List<string>(candidates.Length);
        // 删除前快照（读己之写的另一侧）：完成证据 = 不存在（AbsentAfterDelete）∨ 版本前进（RevisionAdvanced）。
        var before = new Dictionary<string, (long Revision, bool Supported)>(StringComparer.Ordinal);

        if (recipe.ProbeRequired)
        {
            DeleteProbe? hit = null;
            foreach (var candidate in candidates)
            {
                var probe = await recipe.ProbeAsync(candidate, ct).ConfigureAwait(false);
                probed.Add($"{candidate}:{(probe.Exists ? "hit" : "absent")}");
                if (!probe.Exists) continue;
                // 版本支持性是探针的显式事实（不再由 revision>0 反推）。
                before[candidate] = (probe.Revision, probe.RevisionSupported);
                hit ??= probe;
            }

            if (hit is null)
            {
                // 幂等跳过 ≠ 无清理职责：载体缺席时级联仍按**尽力而为**执行。
                // 既有缺陷：此处直接返回 Skipped ⇒ round-residue 等清理级联永不执行（残留占号 ⇒ 同键重跑撞幂等）。
                // 纪律：幂等跳过必须保持成功（必需级联失败不抬成拒绝）；MustCompleteBeforeRebuild 未生效 ⇒ 登记重建阻断。
                var skippedEvidence = new List<CascadeEvidence>();
                var skippedBlockers = new List<string>();
                if (request.Mode != DeleteMode.Direct)
                {
                    var ordered = OrderCascades(recipe.Cascades, out var cycleError);
                    if (cycleError is null)
                    {
                        foreach (var cascade in ordered)
                        {
                            // 载体缺席时只执行显式声明 RunsWhenCarrierAbsent 的级联（清理职责独立于载体）。
                            if (!cascade.RunsWhenCarrierAbsent)
                            {
                                skippedEvidence.Add(new CascadeEvidence(cascade.Name, 0));
                                if (cascade.MustCompleteBeforeRebuild) skippedBlockers.Add(cascade.Name);
                                continue;
                            }

                            var outcome = await cascade.Execute(candidates[0], request, ct).ConfigureAwait(false);
                            var applied = outcome is not null && outcome.Status == BatchItemStatus.Ok;
                            skippedEvidence.Add(new CascadeEvidence(cascade.Name, outcome?.Affected ?? 0));
                            if (applied) continue;

                            Report("DeleteCascade_skipped",
                                $"domain={request.Domain} carrier={candidates[0]} cascade={cascade.Name} status={outcome?.Status.ToString() ?? "null"} reason={outcome?.Message ?? "no-outcome"} (carrier-absent)");
                            if (cascade.MustCompleteBeforeRebuild) skippedBlockers.Add(cascade.Name);
                        }
                    }
                }

                // 幂等：全部声明形态都不存在 ⇒ 已验证的跳过（带已探测键清单，禁空口报成功）
                return DeleteItemOutcome.Skipped(
                    requestedKey, string.Join(",", probed), "目标在全部声明载体形态下均不存在（已验证）")
                    with
                    {
                        Completion = new DeleteCompletion(DeleteCompletionKind.AbsentAfterDelete, "verified-absent"),
                        CascadeEvidence = skippedEvidence,
                        PendingRebuildBlockers = skippedBlockers,
                    };
            }

            carrierKey = hit.CarrierKey ?? candidates[0];
            probeEvidence = $"{hit.Evidence}:{carrierKey}";
        }
        else
        {
            carrierKey = candidates[0];
        }

        var primary = await recipe.DeleteAsync(carrierKey, request, ct).ConfigureAwait(false);
        if (primary is null)
            return DeleteItemOutcome.Rejected(requestedKey, "carrier-returned-null", carrierKey, probeEvidence);

        if (primary.Status == BatchItemStatus.NotFound)
        {
            return recipe.ProbeRequired
                ? DeleteItemOutcome.Rejected(
                    requestedKey, $"probe-delete-mismatch:{primary.Message}", carrierKey, probeEvidence)
                : DeleteItemOutcome.NotFound(
                    requestedKey, primary.Message ?? "载体不存在", carrierKey, probeEvidence);
        }

        if (primary.Status is not (BatchItemStatus.Ok or BatchItemStatus.Skipped))
            return DeleteItemOutcome.Of(requestedKey, carrierKey, primary.Status, primary.Message, probeEvidence);

        var executed = new List<string>();
        var pendingRebuildBlockers = new List<string>();
        var cascadeEvidence = new List<CascadeEvidence>();
        if (request.Mode != DeleteMode.Direct)
        {
            var ordered = OrderCascades(recipe.Cascades, out var cycleError);
            if (cycleError is not null)
                return DeleteItemOutcome.Rejected(requestedKey, cycleError, carrierKey, probeEvidence, executed)
                    with { CascadeEvidence = cascadeEvidence };

            foreach (var cascade in ordered)
            {
                var outcome = await cascade.Execute(carrierKey, request, ct).ConfigureAwait(false);
                if (outcome is not null && outcome.Status is not (BatchItemStatus.Ok or BatchItemStatus.Skipped))
                {
                    cascadeEvidence.Add(new CascadeEvidence(cascade.Name, outcome.Affected));
                    return DeleteItemOutcome.Rejected(
                        requestedKey, $"cascade:{cascade.Name}:{outcome.Message}", carrierKey, probeEvidence, executed)
                        with { CascadeEvidence = cascadeEvidence };
                }

                // 未生效（null / Skipped）判据只算一次（N-03）：可见化 + 必需级联拒绝 + 不计入 executed。
                var notApplied = outcome is null || outcome.Status == BatchItemStatus.Skipped;
                if (notApplied)
                {
                    cascadeEvidence.Add(new CascadeEvidence(cascade.Name, outcome?.Affected ?? 0));
                    Report("DeleteCascade_skipped",
                        $"domain={request.Domain} carrier={carrierKey} cascade={cascade.Name} status={outcome?.Status.ToString() ?? "null"} reason={outcome?.Message ?? "no-outcome"}");

                    // 必需级联未生效 ⇒ 删除不成立（完成判据纳入级联，不把「声明了但没做」当过客）。
                    if (cascade.Required)
                    {
                        return DeleteItemOutcome.Rejected(
                            requestedKey,
                            $"cascade:{cascade.Name}:not-applied:{outcome?.Message ?? "no-outcome"}",
                            carrierKey, probeEvidence, executed)
                            with { CascadeEvidence = cascadeEvidence };
                    }

                    // 非必需但未生效：可见化后不计入 executed（否则回执 cascades=… 把「没做」记成「做了」）。
                    // 双轴：声明 MustCompleteBeforeRebuild 的级联未生效 ⇒ 删除仍成立，但登记「不得重建」。
                    if (cascade.MustCompleteBeforeRebuild)
                        pendingRebuildBlockers.Add(cascade.Name);
                    continue;
                }

                executed.Add(cascade.Name);
                cascadeEvidence.Add(new CascadeEvidence(cascade.Name, outcome!.Affected));
            }
        }

        // Verify：完成证据的唯一裁决 = CompletionRules.Judge（本处只提供结构快照，禁自写布尔组合）。
        // 版本支持性来自探针显式事实；无版本轴的载体不得以「重查」冒充版本对账。
        var completion = new DeleteCompletion(
            DeleteCompletionKind.AbsentAfterDelete, CompletionReasonCodes.VerifiedAbsent);
        if (recipe.ProbeRequired)
        {
            foreach (var candidate in candidates)
            {
                var after = await recipe.ProbeAsync(candidate, ct).ConfigureAwait(false);
                if (!after.Exists) continue;

                var hasBefore = before.TryGetValue(candidate, out var snapshot);
                var judged = CompletionRules.Judge(CompletionIntent.Delete, new CarrierSnapshot(
                    ExistsAfter: true,
                    RevisionBefore: hasBefore ? snapshot.Revision : 0,
                    RevisionAfter: after.Revision,
                    RevisionComparable: hasBefore && (snapshot.Supported || after.RevisionSupported),
                    BeforeObserved: hasBefore));

                if (judged.Kind == DeleteCompletionKind.RevisionAdvanced)
                {
                    completion = judged;
                    continue;
                }

                if (string.Equals(judged.ReasonCode, CompletionReasonCodes.RevisionUnsupported, StringComparison.Ordinal))
                {
                    // 载体无版本轴且删除后仍存在 ⇒ 完成不可判定（Unknown），不得伪装成业务拒绝。
                    return DeleteItemOutcome
                        .Of(requestedKey, carrierKey, BatchItemStatus.Unknown,
                            $"{judged.ReasonCode}:{candidate}:before={judged.Before}:after={judged.After}",
                            probeEvidence, executed)
                        with { Completion = judged, CascadeEvidence = cascadeEvidence };
                }

                // 前后版本是完成判据的唯一输入事实：拒绝文案带上它们，下一次可直接区分「删除没落」与「删除后被写回」。
                return DeleteItemOutcome.Rejected(
                    requestedKey,
                    $"{judged.ReasonCode}:{candidate}:before={judged.Before}:after={judged.After}",
                    carrierKey, probeEvidence, executed)
                    with { Completion = judged, CascadeEvidence = cascadeEvidence };
            }
        }

        return DeleteItemOutcome.Ok(requestedKey, carrierKey, probeEvidence, executed, primary.Message)
            with
            {
                Completion = completion,
                PendingRebuildBlockers = pendingRebuildBlockers,
                CascadeEvidence = cascadeEvidence,
            };
    }


    /// <summary>级联依赖拓扑排序（声明序作稳定序；环 ⇒ <c>cascade-cycle</c>）。</summary>
    private static IReadOnlyList<DeleteCascade> OrderCascades(
        IReadOnlyList<DeleteCascade> cascades, out string? error)
    {
        error = null;
        if (cascades is null || cascades.Count == 0) return Array.Empty<DeleteCascade>();

        var byName = new Dictionary<string, DeleteCascade>(StringComparer.Ordinal);
        foreach (var cascade in cascades) byName[cascade.Name] = cascade;

        var indegree = new Dictionary<string, int>(StringComparer.Ordinal);
        var dependents = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var cascade in cascades)
        {
            indegree[cascade.Name] = 0;
            dependents[cascade.Name] = new List<string>();
        }

        foreach (var cascade in cascades)
        {
            foreach (var requirement in cascade.Requires ?? Array.Empty<string>())
            {
                if (!byName.ContainsKey(requirement)) continue; // 外部前置 = 已满足
                indegree[cascade.Name]++;
                dependents[requirement].Add(cascade.Name);
            }
        }

        var ready = cascades.Where(c => indegree[c.Name] == 0).Select(c => c.Name).ToList();
        var ordered = new List<DeleteCascade>(cascades.Count);
        while (ready.Count > 0)
        {
            var name = ready[0];
            ready.RemoveAt(0);
            ordered.Add(byName[name]);
            foreach (var next in dependents[name])
            {
                if (--indegree[next] == 0) ready.Add(next);
            }
        }

        if (ordered.Count != cascades.Count)
        {
            error = "cascade-cycle";
            return Array.Empty<DeleteCascade>();
        }

        return ordered;
    }
}
