#nullable enable

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FrameworkAbstractions.ComponentRegistry;
using FrameworkAbstractions.WinFormsAbstractions;
using FrontEndDriven.Container;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.State.Commands;
using Modules.Threading;
using Share.StateManagement;
using TConfig;

namespace FrontEndDriven.LoadRender;

/// <summary>
/// 唯一「加载即渲染」权威服务（Phase B·P1 根因，实施文档 §5.1 / §8 步骤2）：
/// 脚本 load/load-config-show 从「只读文件」升级为「真正渲染进 ECS 渲染世界」。
/// 流程：① 读 + 解析配置 → ② 定渲染目标 scope = 主内容区（contentContainer 绑定 scope，即 Content）
/// → ③ ContainerCommandExecutor.LoadToScopeAsync 渲染进主内容区（替换既有 Content 内容，作为整体融入主窗口）
/// → ④ 结构化结果。
/// 注：不再为独立配置新建窗体（用户方向：作为整体融入主窗口，Content 冲突由「同 scope 重载替换」天然消解）。
/// <para><b>挂载幂等</b>：以 <c>(配置绝对路径, 目标 scope)</c> 为键；同键已挂载 ⇒ 跳过重复渲染并落
/// <c>ConfigLoadRender_already_mounted</c>（正文含 <c>already-mounted</c>），不再二次替换 Content
/// （消除脚本重复 load/sideload 造成的布局与合成代次重置）。
/// 需要强制刷新同一配置时，换 scope 或重启进程（本服务不提供按文件时间戳失效的隐式刷新）。</para>
/// </summary>
public sealed class ConfigLoadRenderService : IConfigLoadRenderService
{
    /// <summary>
    /// 各 scope 当前已挂载的配置绝对路径（服务实例级，随服务生命周期释放）。
    /// <para>唯一写入点 = <see cref="LoadAndShowCoreAsync"/> 的渲染成功出口；判据 = <c>(scope, 配置绝对路径)</c>
    /// 与当前挂载一致 **且容器挂载状态仍为 Mounted** 才跳过。用「当前值」而非「曾经挂载过的键集合」，
    /// 使 A→B→A 的第三次加载仍能正常刷新。作用域销毁后挂载状态落 Orphaned，旧登记不再产生假成功。</para>
    /// </summary>
    private readonly ConcurrentDictionary<string, string> _mountedByScope =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly Func<string, Task<UIConfiguration?>> _configLoader;
    private readonly ContainerCommandExecutor _executor;
    private readonly HostMountService _hostMount;
    private readonly IRenderTargetRouter _router;

    public ConfigLoadRenderService(
        Func<string, Task<UIConfiguration?>> configLoader,
        ContainerCommandExecutor executor,
        HostMountService hostMount,
        IRenderTargetRouter? router = null)
    {
        _configLoader = configLoader ?? throw new ArgumentNullException(nameof(configLoader));
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        _hostMount = hostMount ?? throw new ArgumentNullException(nameof(hostMount));
        // F3：渲染目标按配置角色路由（消灭无条件定 Content 硬编码）；未装配时回退既有主内容区语义（向后兼容）。
        _router = router ?? new RenderTargetRouter(hostMount);
    }

    /// <summary>
    /// 同步命令 ↔ 异步渲染桥（实施文档 §6.2 方案①）。
    /// <para><b>A 线契约</b>：只允许非 UI 线程调用。UI 线程必须走 <see cref="LoadAndShowAsync"/>；
    /// 若在 UI 线程命中未完成任务，等待策略直接违约（Warning + 调试断言 + 抛），不再用 DoEvents 嵌套泵硬等
    /// （嵌套泵会重入命令/渲染路径，是上一轮 livelock 的同族形态）。</para>
    /// </summary>
    public LoadRenderResult LoadAndShow(string configPath, LoadRenderOptions? options = null)
        => WinFormsUiWaitPolicy.Instance.GetResult(
            LoadAndShowAsync(configPath, options),
            "ConfigLoadRenderService.LoadAndShow");

    /// <summary>异步入口（UI 线程唯一允许的形态）：等待渲染完成但不阻塞消息循环。
    /// <para>取消贯通（L3）：<paramref name="cancellationToken"/> 一路传进 scope 渲染段，
    /// 命令取消 / 外层预算放弃后不再出现「加载链内工作继续跑」。</para></summary>
    public async Task<LoadRenderResult> LoadAndShowAsync(string configPath, LoadRenderOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(configPath))
            return new LoadRenderResult { Succeeded = false, Error = "配置文件路径为空" };

        var scope = Path.GetFileNameWithoutExtension(configPath);
        try
        {
            return await LoadAndShowCoreAsync(configPath, options ?? new LoadRenderOptions(), cancellationToken)
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            FrontEndDrivenLog.Log("ConfigLoadRender_cancelled", new { scope, configPath });
            return new LoadRenderResult
            {
                Scope = scope,
                ConfigPath = configPath,
                Succeeded = false,
                Stage = "resolve",
                ReasonCode = "cancelled",
                Error = $"scope '{scope}' 加载被取消（命令/外层预算已取消）",
            };
        }
        catch (Exception ex)
        {
            FrontEndDrivenLog.Log("ConfigLoadRender_Exception",
                new { scope, configPath, error = ex.Message, exceptionType = ex.GetType().FullName });
            return new LoadRenderResult
            {
                Scope = scope,
                ConfigPath = configPath,
                Succeeded = false,
                Error = $"load 渲染异常: {ex.Message}"
            };
        }
    }

    private async Task<LoadRenderResult> LoadAndShowCoreAsync(string configPath, LoadRenderOptions options,
        CancellationToken cancellationToken = default)
    {
        var configBaseName = Path.GetFileNameWithoutExtension(configPath);
        var result = new LoadRenderResult { Scope = configBaseName, ConfigPath = configPath };

        // 原文仅在「加载器崩溃 / 非 UI 配置 / 无内容宿主」三条退化分支才被消费；
        // 原实现在入口无条件整文件读取一次，随后加载器又读一次（正常 GUI 路径 = 同一文件读两遍）。
        string? rawTextCache = null;
        var rawTextRead = false;
        string? RawText()
        {
            if (rawTextRead) return rawTextCache;
            rawTextRead = true;
            rawTextCache = TryReadRawText(configPath);
            return rawTextCache;
        }

        // ① 配置加载（复用 StateCenter 同源 configLoader）。
        // 判别结果使「加载器崩溃」「文件内容不是 UI 配置」「解析成功」三者无法再合流成同一个 null：
        // 旧实现把崩溃折成 config==null，再以「文件可读」判 Succeeded=true（崩溃被伪装成成功）。
        var (loadState, config, cause) = await TryLoadConfigAsync(_configLoader, configPath).ConfigureAwait(false);

        if (loadState == ConfigLoadState.Crashed)
        {
            FrontEndDrivenLog.Log("ConfigLoadRender_config_loader_crashed",
                new { configPath, error = cause!.GetType().FullName, message = cause.Message });
            result.Succeeded = false;
            result.ConfigText = RawText();
            result.Error = $"配置加载器崩溃（{cause.GetType().Name}: {cause.Message}）";
            return result;
        }

        // 非 UI 配置（解析成功但返回 null，如工作流脚本）→ 只读退化，返回原始文本（兼容旧 load/sideload 行为）。
        if (loadState == ConfigLoadState.NotUiConfiguration)
        {
            var raw = RawText();
            result.Succeeded = raw != null;
            result.ConfigText = raw;
            result.Error = raw == null ? "配置加载失败（无法解析为 UIConfiguration）" : null;
            return result;
        }

        // 走到这里 config 必非空：泛型已由加载器签名推断，状态位只区分「崩溃 / 非 UI / 解析成功」。

        // ② 定渲染目标 scope（F3：按配置角色路由——Content 进主内容区；Shell 幂等跳过/拒绝）。
        //    消灭 ResolveContentScope 无条件定 Content 的硬编码（D2）。
        var target = _router.Resolve(config, configPath);
        if (target.Action == RenderTargetAction.IdempotentSkip)
        {
            // A6：成功结果不得携带 Error（Succeeded=true + Error!=null 会让上层无法区分成功与失败）。
            // 幂等跳过属合法成功，说明文本只进日志。
            FrontEndDrivenLog.Log("ConfigLoadRender_IdempotentSkip",
                new { configBaseName, configPath, message = target.Message });
            result.Succeeded = true;
            return result;
        }

        if (target.Action == RenderTargetAction.Reject)
        {
            result.Succeeded = false;
            result.Error = target.Message;
            return result;
        }

        var contentScope = target.Scope;
        if (string.IsNullOrWhiteSpace(contentScope) || !_hostMount.IsBound(contentScope))
        {
            // 无主内容区宿主（非 GUI / 无主窗口装配）→ UI 配置未渲染，不得谎报成功。
            // A6：Succeeded=false 时 Error 说明「未渲染」，原文仍经 ConfigText 回传供调用方自取。
            var raw = RawText();
            result.Succeeded = false;
            result.ConfigText = raw;
            result.Error = raw == null
                ? "配置读取失败，且未找到主内容区宿主"
                : $"未找到主内容区宿主（{RenderTargetRouter.ContentScopeFallback}），UI 配置未渲染";
            FrontEndDrivenLog.Log("ConfigLoadRender_NoContentHostReadOnly",
                new { configBaseName, configPath, message = result.Error });
            return result;
        }
        result.Scope = contentScope!;

        // 幂等闸：该 scope 当前已挂载的正是同一配置，且容器挂载事实仍为 Mounted ⇒ 不再重复替换 Content。
        // 静态登记曾被作用域销毁后继续命中（宿主已清空却返回成功）；现以容器挂载状态为存活事实，
        // 旧登记在销毁后不再短路，重复加载会重新渲染而不是静默跳过。
        var normalizedPath = NormalizeConfigPath(configPath);
        if (_mountedByScope.TryGetValue(contentScope!, out var mountedPath)
            && string.Equals(mountedPath, normalizedPath, StringComparison.OrdinalIgnoreCase)
            && _hostMount.GetMountState(contentScope!) == ContainerMountState.Mounted)
        {
            FrontEndDrivenLog.Log("ConfigLoadRender_already_mounted",
                new { configBaseName, contentScope, configPath });
            result.Succeeded = true;
            result.AlreadyMounted = true;
            result.HostChildCount = _hostMount.GetDirectChildCount(contentScope!);
            result.NodeCount = GetNodeCount(contentScope!);
            return result;
        }

        // 本次即将重新渲染：旧登记立即失效（失败时也不得让下一轮被幂等闸吞掉）。
        _mountedByScope.TryRemove(contentScope!, out _);

        // ③ 渲染进主内容区（Content scope，替换既有内容——同 scope 重载天然消解 Content 冲突，作为整体融入主窗口）。
        FrontEndDrivenLog.Log("ConfigLoadRender_RenderIntoContent",
            new { configBaseName, contentScope, configPath });

        // 加载会话（§12.1 唯一会话对象）：令牌 + 预算 + 阶段轨迹随异步上下文流动，
        // 供 initCommands 内的渲染函数读取最后完成段（D21）与取消令牌（L3）。
        using var session = LoadSession.Begin(contentScope!, configPath, cancellationToken, UiTimeouts.AfterLoadBatchCap);

        // L1 单一结果契约：消费 LoadResult（含 LoadOutcome），不再接收 bool 后自拼失败文案（D3）。
        var scopeLoad = await _executor.LoadToScopeAsync(contentScope!, configPath, cancellationToken).ConfigureAwait(false);
        result.MountedCount = scopeLoad.Outcome?.MountedCount ?? 0;
        result.NodeCount = scopeLoad.NodeCount;

        if (!scopeLoad.Succeeded)
        {
            result.Succeeded = false;
            result.Stage = (scopeLoad.Outcome?.Phase ?? LoadPhase.Unknown).ToString().ToLowerInvariant();
            result.ReasonCode = scopeLoad.FailureCode ?? "unknown";
            result.HostChildCount = scopeLoad.NodeCount;
            // 唯一文案出口 = LoadOutcomeText（真因原样透传：postload-timeout / render-failed / resolve-*）。
            result.Error = scopeLoad.Describe();

            FrontEndDrivenLog.Log("ConfigLoadRender_load_failed", new
            {
                configBaseName,
                contentScope,
                configPath,
                stage = result.Stage,
                reasonCode = result.ReasonCode,
                mounted = result.MountedCount,
                nodeCount = result.NodeCount,
                elapsed = LoadOutcomeText.DescribeElapsed(scopeLoad.Outcome),
                error = result.Error,
            });
            return result;
        }

        // 只有渲染成功才登记「已挂载」：失败不得让下一次重试被幂等闸吞掉。
        _mountedByScope[contentScope!] = normalizedPath;
        result.Succeeded = true;
        result.HostChildCount = _hostMount.GetDirectChildCount(contentScope!);
        // NodeCount 优先取状态中心实时值；探测失败(0)时回退本次渲染的已挂载数（0 不得同时表示「空」与「探测失败」）。
        var liveNodeCount = GetNodeCount(contentScope!);
        result.NodeCount = liveNodeCount == 0 ? result.MountedCount : liveNodeCount;
        FrontEndDrivenLog.Log("ConfigLoadRender_load_outcome", new
        {
            configBaseName,
            contentScope,
            stage = "completed",
            mounted = result.MountedCount,
            nodeCount = result.NodeCount,
            hostChildCount = result.HostChildCount,
            elapsed = LoadOutcomeText.DescribeElapsed(scopeLoad.Outcome),
        });
        return result;
    }

    private enum ConfigLoadState
    {
        Parsed,
        NotUiConfiguration,
        Crashed,
    }

    /// <summary>
    /// 配置加载的判别结果：<see cref="ConfigLoadState.Crashed"/> 与 <see cref="ConfigLoadState.NotUiConfiguration"/>
    /// 是**不同事实**，调用方无法再把二者当成同一个 null 处理。
    /// 泛型化：配置类型由加载器签名推断，核心目录内不出现可变配置类型。
    /// </summary>
    private static async Task<(ConfigLoadState State, T? Config, Exception? Cause)> TryLoadConfigAsync<T>(
        Func<string, Task<T?>> loader,
        string configPath) where T : class
    {
        try
        {
            var config = await loader(configPath).ConfigureAwait(false);
            return config is null
                ? (ConfigLoadState.NotUiConfiguration, null, null)
                : (ConfigLoadState.Parsed, config, null);
        }
        catch (Exception ex)
        {
            return (ConfigLoadState.Crashed, null, ex);
        }
    }

    private int GetNodeCount(string scope)
    {
        try
        {
            var center = AppServiceProvider.Resolve<IStateCenter>();
            var info = center?.Scopes.GetState(scope);
            return info?.NodeCount ?? 0;
        }
        catch (Exception ex)
        {
            // 0 不能同时表示「空 scope」与「探测失败」：失败必须留下证据，而不是静默归零。
            FrontEndDrivenLog.Log("ConfigLoadRender_node_count_probe_failed",
                new { scope, error = ex.GetType().Name, message = ex.Message });
            return 0;
        }
    }

    /// <summary>幂等键的路径归一：绝对路径（失败回退原字符串；不改变语义，只避免 ./ 与 ../ 造成的重复键）。</summary>
    private static string NormalizeConfigPath(string configPath)
    {
        try
        {
            return Path.GetFullPath(configPath);
        }
        catch
        {
            return configPath;
        }
    }

    private static string? TryReadRawText(string configPath)
    {
        try
        {
            return File.Exists(configPath) ? File.ReadAllText(configPath) : null;
        }
        catch
        {
            return null;
        }
    }

}
