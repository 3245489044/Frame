
#nullable enable

using System;
using System.Linq;
using System.Threading.Tasks;
using FrameworkAbstractions.ComponentRegistry;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.Pipeline;
using TConfig;

namespace FrontEndDriven.Lifecycle;

/// <summary>
/// 启动编排（2026-08-06 M4b 收敛：移除 IScopeDestroyer 职责与未使用依赖，仅保留 BootstrapAsync）。
/// 作用域销毁统一经 StateCenter → EcsGate.DestroyScopeAsync → ICompositionLifecycle.ScopeDestroyed 单一路径，
/// 不再由本类承载销毁钩子编排（DestroyScopeAsync/IScopeDestroyer 已删除）。
/// 2026-08-06 M3 收敛：boot 两阶段渲染统一经 RenderRequestQueue FullLoad（StateCenter 事务化渲染），
/// 消除「boot 直连 executor vs 其他触发方入队」双轨（D6）。
/// </summary>
public sealed class ConfigurationLifecycleManager
{
    public async Task BootstrapAsync(UIConfiguration bootConfig)
        => await BootstrapAsync(bootConfig, BootRouteRequest.None, pageKindOf: null).ConfigureAwait(true);

    /// <summary>
    /// 启动编排（**唯一消费方** = 本方法）：boot 声明只作为「默认路由」，显式路由（CLI）由
    /// <see cref="BootRoutePlanner"/> 统一裁决后再执行——启动页选择权不再散落在调用方。
    /// </summary>
    /// <param name="bootConfig">主布局配置（只读 boot 段）。</param>
    /// <param name="request">显式路由请求（<c>--config</c> / <c>--self-test</c>）。</param>
    /// <param name="pageKindOf">按配置文件名取页面 <c>pageKind</c>（未声明 ⇒ null）。</param>
    /// <returns>本次实际执行的启动计划（供启动日志/验收逐拍对账）。</returns>
    public async Task<BootRoutePlan> BootstrapAsync(
        UIConfiguration bootConfig,
        BootRouteRequest request,
        Func<string, string?>? pageKindOf)
    {
        ArgumentNullException.ThrowIfNull(bootConfig);

        // 规划先于任何渲染：冲突/自检页混入 boot 必须在窗口装内容前 fail-fast（不留半成品首屏）。
        var plan = BootRoutePlanner.Plan(bootConfig.Boot, request, pageKindOf);
        FrontEndDrivenLog.Log("ConfigurationLifecycleManager_boot_route",
            new
            {
                contentPage = plan.ContentPage ?? "(none)",
                contentSource = plan.ContentSource,
                contentKind = BootRoutePlanner.CodeOf(plan.ContentKind),
                selfTest = plan.IsSelfTest,
                steps = plan.Steps.Select(step => new
                {
                    step.Id,
                    step.Load,
                    step.Scope,
                    step.Host,
                    kind = BootRoutePlanner.CodeOf(step.Kind),
                    step.Source,
                }).ToArray(),
            });

        if (plan.Steps.Count == 0)
            return plan;

        var queue = ResolveQueue();
        foreach (var phase in plan.Steps)
        {
            // F5（boot 串行就绪闸门）：await EnqueueFullLoad 的结果契约保证——
            // 下一 phase 在上一 phase 完整渲染挂载（StateCenter 落 Loaded/Mounted）后才入队其宿主解析，
            // 杜绝「宿主未就绪即按名查找」的 boot 竞态噪音（D4）；无需额外显式调度。
            var phaseStarted = System.Diagnostics.Stopwatch.StartNew();
            var outcome = await queue.EnqueueFullLoad(phase.Scope, phase.Load, "boot").ConfigureAwait(true);
            FrontEndDrivenLog.Log("ConfigurationLifecycleManager_bootstrap_phase",
                new
                {
                    phase = phase.Id,
                    scope = phase.Scope,
                    elapsedMs = phaseStarted.ElapsedMilliseconds,
                    succeeded = outcome.Succeeded,
                });
            if (outcome.Succeeded)
            {
                // 启动期让点：boot 各 phase 是连续的同步渲染块，第一个 phase 已可上屏；
                // 让出一次消息循环 ⇒ 壳先绘制，再把剩余 phase 的 UI 占用拆成独立连续段。
                await Task.Yield();
                continue;
            }

            // E-09 修复：boot 阶段失败必须中止后续阶段并向上抛出——此前丢弃 bool，
            // 「首屏渲染全失败 + 主窗体空白」仍被装配成功掩盖（无任何可见失败）。
            var error = outcome.Error ?? "渲染未成功（未提供原因）";
            FrontEndDrivenLog.Log("ConfigurationLifecycleManager_bootstrap_failed",
                new { phase = phase.Id, scope = phase.Scope, configPath = phase.Load, error });
            throw new InvalidOperationException(
                $"boot 阶段渲染失败：phase={phase.Id}, scope={phase.Scope}, config={phase.Load}, error={error}");
        }

        return plan;
    }

    private static RenderRequestQueue ResolveQueue()
        => AppServiceProvider.Resolve<RenderRequestQueue>()
            ?? throw new InvalidOperationException("RenderRequestQueue 未注册到 AppServiceProvider");
}
