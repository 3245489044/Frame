using System;
using System.Threading;
using System.Threading.Tasks;
using Modules.Threading;
using Operation.LoopFoldMethod.Contracts;
using Operation.LoopFoldMethod.Routing;
using Share.TaskStatusPool.Loops;

namespace Operation.LoopFoldMethod.Core;

/// <summary>
/// 作用点 —— 脊柱管道的一级固定壳：固定 <see cref="StageId"/> + 路由（自由，选哪个 handler）
/// + 有界守卫（固定：协作取消 / bounded grace）。框架对每级承诺：有界、单义、stall 可定位。
/// Handle 语义：有界守卫内 router.Select(call) → handler.HandleAsync(call) → 咨询 MayYield 是否收敛。
/// </summary>
/// <typeparam name="TState">状态点类型。</typeparam>
public sealed class ActionPoint<TState>
{
    /// <summary>本作用点阶段（固定枚举，不可改）。</summary>
    public ActionStageId StageId { get; }

    /// <summary>路由：自由层，每级决定选哪个 handler。</summary>
    public IActionRouter<TState> Router { get; }

    /// <summary>有界守卫超时（&gt;0 且非 Infinite 时对单次 HandleAsync 施以 bounded grace）；默认零 = 仅协作取消。</summary>
    public TimeSpan Timeout { get; }

    /// <summary>可选终止作用域（存在时其令牌并入有界守卫的外部取消面）。</summary>
    public TerminationScope? Scope { get; }

    public ActionPoint(ActionStageId stageId, IActionRouter<TState> router, TimeSpan? timeout = null, TerminationScope? scope = null)
    {
        ArgumentNullException.ThrowIfNull(router);
        StageId = stageId;
        Router = router;
        Timeout = timeout ?? TimeSpan.Zero;
        Scope = scope;
    }

    /// <summary>
    /// 在有界守卫内执行本作用点：Select → HandleAsync → MayYield。
    /// </summary>
    /// <returns>处理后状态 + 收敛终态（handler 就此收敛时非 null，供管道终止后续级）+ 失败事实
    /// （E-12：超时/Abort/TM 一律带阶段标识，取消仍是上抛 OCE 而非失败）。</returns>
    public async Task<(HandlerOutcome<TState> Outcome, LoopDecision? Yield, Failure? Failure)> RunAsync(
        ActionCall<TState> call, CancellationToken ct)
    {
        // 路由：自由层选择 handler（窄接缝）。有路由但 Select 未命中 → fail-fast（不静默吞语义）。
        var handler = Router.Select(call)
            ?? throw new InvalidOperationException(
                $"作用点 {StageId} 已注册 Router 但未为调用匹配 handler（call.Stage={call.Stage}）。");

        // 有界守卫归一（A₀）：单次 HandleAsync 的有界执行上收 Modules.Threading.Bounded（BoundedExecution——
        // 协作取消 + 自身预算耗尽抛强类型 BoundedTimeoutException，外层取消一律上抛 OCE 不误报超时）。
        // 终止作用域存在时其令牌并入外部取消面（父预算/强制退出可贯穿到本级）。
        // E-06：链接令牌的生命周期绑定本次调用（using），不把未释放的 CTS 交给调用方持有。
        using var linked = ct.CanBeCanceled && Scope?.Token.CanBeCanceled == true
            ? CancellationTokenSource.CreateLinkedTokenSource(ct, Scope!.Token)
            : null;
        var external = linked?.Token
            ?? (ct.CanBeCanceled ? ct : Scope?.Token ?? default);
        HandlerOutcome<TState> outcome;
        LoopDecision? yield;
        if (Timeout > TimeSpan.Zero && Timeout != System.Threading.Timeout.InfiniteTimeSpan)
        {
            try
            {
                using var scope = BoundedExecution.CreateRoot($"action:{StageId}", external: external);
                outcome = await scope.RunStepAsync("handle", t => handler.HandleAsync(call, t), Timeout).ConfigureAwait(false);
                // 咨询收敛：handler 就此收敛则给出终态决策（TS/TO/TM）。
                yield = handler.MayYield(out var decision) ? decision : null;
            }
            catch (BoundedTimeoutException)
            {
                // BoundedExecution 保证仅「自身预算耗尽」抛此强类型（外层取消已上抛 OCE）→ 确定性预算终止：
                // 以 Timeout 终态短路口停止后续级（SpinalDecisions.IsTerminal(Timeout)=true），状态保持进入前快照。
                // E-12：失败事实带阶段标识（此前阶段信息被吞，超时统一落成 Abort）。
                return (new HandlerOutcome<TState>(call.State), LoopDecision.Timeout,
                    Failure.Domain(
                        FailureCodes.Timeout,
                        $"阶段 {StageId} 超出有界守卫预算（{Timeout}）。",
                        step: StageId.ToString()));
            }
        }
        else
        {
            // 未设预算：仅协作取消（响应外层 ct），不引入额外超时、零误杀。
            outcome = await handler.HandleAsync(call, external).ConfigureAwait(false);
            yield = handler.MayYield(out var decision) ? decision : null;
        }

        // 失败侧终态必须携带失败事实（E-12）：handler 只给决策时由本层补具体码 + 阶段标识。
        return (outcome, yield, yield is { } yielded ? FailureFor(yielded) : null);
    }

    private Failure? FailureFor(LoopDecision decision) => decision switch
    {
        LoopDecision.Abort => Failure.Domain(
            FailureCodes.ExecutionFailure, $"阶段 {StageId} 判定 Abort，但未提供失败事实。", step: StageId.ToString()),
        LoopDecision.Timeout => Failure.Domain(
            FailureCodes.Timeout, $"阶段 {StageId} 判定超时，但未提供失败事实。", step: StageId.ToString()),
        LoopDecision.TripTerminated => Failure.Domain(
            FailureCodes.ExecutionFailure, $"阶段 {StageId} 判定熔断，但未提供失败事实。", step: StageId.ToString()),
        _ => null,
    };
}
