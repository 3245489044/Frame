namespace Share.StateManagement
{
    // Failed: 渲染失败终态（保留 ConfigVersion/LastError）。重试必须走完整事务，不得被幂等短路吞掉（E1 修复）。
    public enum ScopeState { Empty, Declared, Loading, Loaded, Failed, Destroying, Destroyed }

    public sealed record ScopeLifecycleInfo(
        string Scope,
        ScopeState State,
        long ConfigVersion,
        string? ConfigPath,
        int NodeCount,
        string? LastError,
        DateTime UpdatedAtUtc);

    /// <summary>
    /// 作用域生命周期：状态转移由 StateHoldDriven 的 ScopeLifecycleStateMachine 实现（纯逻辑），
    /// 渲染段委托给注册的 Provider（FrontEndDriven.State 的 ScopeLifecycleAdapter 实现）。
    /// </summary>
    public interface IScopeLifecycle
    {
        /// <summary>加载并渲染作用域。<paramref name="cancellationToken"/> 贯通到等待点（预算/宿主取消），
        /// 默认值保持源兼容；实现必须让等待可被取消或到上界放弃，不得裸 await 无出口。</summary>
        Task<LoadResult> LoadAsync(string scope, string configPath, bool forceReload = false, CancellationToken cancellationToken = default);

        Task DestroyAsync(string scope);

        ScopeLifecycleInfo? GetState(string scope);

        IReadOnlyCollection<string> GetScopes();

        event Action<ScopeLifecycleInfo>? ScopeStateChanged;
    }

    /// <summary>
    /// 加载结果（L1 单一结果契约）：<see cref="Outcome"/> 是结构化真源，
    /// <see cref="Error"/> 退化为面向旧消费方的只读投影（由 Outcome 单点生成，不得再各自自拼）。
    /// </summary>
    public sealed record LoadResult(
        string Scope,
        bool Succeeded,
        long ConfigVersion,
        int NodeCount,
        string? Error = null)
    {
        /// <summary>结构化结局（phase + reasonCode + 真实计数 + 降级项；全部载荷的唯一承载点）。</summary>
        public LoadOutcome? Outcome { get; init; }

        /// <summary>受控判据码（如 <c>postload-timeout</c>）；无结构化结局时为 null。</summary>
        public string? FailureCode => Outcome is { } outcome ? LoadOutcomeText.Code(outcome) : null;

        /// <summary>当前失败相位（成功或无结构化结局时为 null）。</summary>
        public LoadPhase? FailurePhase => Outcome is { Succeeded: false } outcome ? outcome.Phase : null;

        /// <summary>单一文案出口（旧消费方读 <see cref="Error"/>，新消费方读本方法/Outcome）。</summary>
        public string Describe() => Outcome is { } outcome
            ? LoadOutcomeText.Describe(Scope, outcome)
            : Error ?? (Succeeded ? $"scope '{Scope}' 已加载" : $"scope '{Scope}' 加载失败");
    }
}
