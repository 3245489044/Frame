using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FrontEndDriven.Eventing;
using Modules.Threading.Settlement;

namespace FrontEndDriven.Lifecycle;

/// <summary>
/// 生命周期钩子执行器：收敛为 <see cref="InitCommandExecutor"/> 的薄委托——
/// <c>lifecycle.onBeforeLoad/onAfterLoad</c> 与 <c>initCommands</c> 共用同一命令语义
/// （裸函数名 / `exec &lt;Func&gt; [k=v...] output=&lt;Control&gt;`），消除双轨差异。
/// <para>返回批量最差结局：调用方据此把「钩子失败」并入 load 结论（U6）。
/// 取消令牌原样下传（L3）：预算耗尽后不再逐条发起后续钩子。</para>
/// </summary>
public static class LifecycleHookExecutor
{
    public static Task<CallOutcomeKind> ExecuteHooksAsync(
        EventPlatform platform,
        IEnumerable<string>? hookNames,
        string scope,
        CancellationToken cancellationToken = default)
        => InitCommandExecutor.ExecuteAllAsync(platform, hookNames, scope, cancellationToken);
}