using System;
using System.Threading;
using System.Threading.Tasks;
using FrontEndDriven.Diagnostics;
using Share.StateManagement;

namespace FrontEndDriven.State.Commands;

public sealed class ContainerCommandExecutor
{
    // 2026-08-06 重构（E2/C1）：ContainerProjector 已删除（RenderAsync 无调用方且恒真统计），
    // Load 一律经 StateCenter.Scopes.LoadAsync（ScopeLifecycleAdapter 状态管线），无投影器依赖。
    // 2026-12-11 批 0/1（L1 单一结果契约）：返回值由 bool 改为 LoadResult（携带 LoadOutcome 的
    // phase/reasonCode/真实挂载数），服务层禁止再把失败压成 bool + 自拼文案（D3）。

    /// <summary>加载并渲染 scope，返回结构化结果（调用方必须读 <see cref="LoadResult.Outcome"/>）。
    /// <para>取消贯通（L3）：<paramref name="cancellationToken"/> 直传状态机，渲染段与 afterLoad 预算同源。</para></summary>
    public async Task<LoadResult> LoadToScopeAsync(string scope, string configPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(scope)) throw new ArgumentException("作用域不能为空", nameof(scope));
        if (string.IsNullOrWhiteSpace(configPath)) throw new ArgumentException("配置路径不能为空", nameof(configPath));

        // 2026-08-05 StateCenter 收敛：Load 一律经 StateCenter.Scopes.LoadAsync（事务化 + R6 幂等短路归 StateCenter）。
        // 旧 ContainerStateStore 回填已删除——StateChanged 无消费者（状态查询统一经 StateCenter.Scopes.GetState/StateKey.Container），
        // 避免「StateCenter 与 ContainerStateStore 双写」状态事实分裂。
        var center = FrameworkAbstractions.ComponentRegistry.AppServiceProvider.Resolve<IStateCenter>()
            ?? throw new InvalidOperationException(
                "IStateCenter 未注册到 AppServiceProvider（StateCenterFactory 装配缺失）。请检查 StateServiceCollection.RegisterAll 已创建 StateCenter。");

        var result = await center.Scopes.LoadAsync(scope, configPath, cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!result.Succeeded)
        {
            FrontEndDrivenLog.Log("ContainerCommandExecutor_Load_NotSucceeded",
                new
                {
                    scope,
                    configPath,
                    stage = result.FailureCode ?? "unknown",
                    reason = result.Outcome?.Reason.ToString() ?? "unknown",
                    error = result.Error,
                    nodeCount = result.NodeCount,
                    mounted = result.Outcome?.MountedCount ?? 0,
                    configVersion = result.ConfigVersion,
                    elapsed = LoadOutcomeText.DescribeElapsed(result.Outcome),
                });
        }

        return result;
    }
}
