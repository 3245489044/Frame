using System.Text.Json.Serialization;
using CallCenter.LlmGate.Model;

namespace CallCenter.LlmGate.Api;

/// <summary>多 API 注册表的可变声明形态（配置文件/管理面写入使用；不直接用于并发路由）。</summary>
public sealed class LlmApiConfig
{
    public string ApiId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string ProviderFamily { get; set; } = "custom";
    public string Protocol { get; set; } = "openai-chat";
    public string BaseUrl { get; set; } = string.Empty;
    public string? PathPrefix { get; set; }
    public string DefaultModel { get; set; } = "deepseek-chat";
    public Dictionary<string, string> Models { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Capabilities { get; set; } = new() { "chat", "stream", "tools", "json" };
    public List<string> AllowedCallKinds { get; set; } = new() { "*" };
    public string State { get; set; } = "enabled";
    public int Priority { get; set; } = 100;
    public int Weight { get; set; } = 1;
    public int TimeoutSec { get; set; }
    public int Rpm { get; set; }
    public long Tpm { get; set; }

    /// <summary>deprecated：仅解析兼容与观测，不参与拒绝。</summary>
    public long DailyTokens { get; set; }

    /// <summary>deprecated：仅解析兼容与观测，不参与拒绝。</summary>
    public decimal? DailyCostUsd { get; set; }

    /// <summary>每次使用累计 token 上限；0 = 关闭。</summary>
    public long UseTokens { get; set; }

    /// <summary>每次使用累计成本上限（USD）；null = 关闭。</summary>
    public decimal? UseCostUsd { get; set; }

    /// <summary>兼容别名（仅解析旧覆盖层 JSON）。</summary>
    public long? TaskTokens { get; set; }

    /// <summary>兼容别名（仅解析旧覆盖层 JSON）。</summary>
    public decimal? TaskCostUsd { get; set; }

    public int MaxConcurrency { get; set; }
    public int FailureThreshold { get; set; } = 5;
    public int CooldownSec { get; set; } = 30;
    public string? SecretRef { get; set; }
    /// <summary>仅本地可写覆盖层/密钥管理写入；对外视图永不返回原文。</summary>
    public string? ApiKey { get; set; }

    public LlmApiConfig Clone()
    {
        return new LlmApiConfig
        {
            ApiId = ApiId,
            DisplayName = DisplayName,
            ProviderFamily = ProviderFamily,
            Protocol = Protocol,
            BaseUrl = BaseUrl,
            PathPrefix = PathPrefix,
            DefaultModel = DefaultModel,
            Models = new Dictionary<string, string>(Models, StringComparer.OrdinalIgnoreCase),
            Capabilities = new List<string>(Capabilities),
            AllowedCallKinds = new List<string>(AllowedCallKinds),
            State = State,
            Priority = Priority,
            Weight = Weight,
            TimeoutSec = TimeoutSec,
            Rpm = Rpm,
            Tpm = Tpm,
            DailyTokens = DailyTokens,
            DailyCostUsd = DailyCostUsd,
            UseTokens = UseTokens,
            UseCostUsd = UseCostUsd,
            TaskTokens = TaskTokens,
            TaskCostUsd = TaskCostUsd,
            MaxConcurrency = MaxConcurrency,
            FailureThreshold = FailureThreshold,
            CooldownSec = CooldownSec,
            SecretRef = SecretRef,
            ApiKey = ApiKey,
        };
    }
}

/// <summary>不可变 API 运行时描述（含解析后的密钥，仅 Gateway 内部持有）。</summary>
public sealed record LlmApiDescriptor(
    string ApiId,
    string DisplayName,
    string ProviderFamily,
    string Protocol,
    string BaseUrl,
    string? PathPrefix,
    string DefaultModel,
    IReadOnlyDictionary<string, string> Models,
    IReadOnlySet<string> Capabilities,
    IReadOnlySet<string> AllowedCallKinds,
    string State,
    int Priority,
    int Weight,
    int TimeoutSec,
    int Rpm,
    long Tpm,
    long DailyTokens,
    decimal? DailyCostUsd,
    long UseTokens,
    decimal? UseCostUsd,
    int MaxConcurrency,
    int FailureThreshold,
    int CooldownSec,
    string? SecretRef,
    string? ApiKey,
    string KeyId)
{
    public bool Enabled => string.Equals(State, "enabled", StringComparison.OrdinalIgnoreCase);
    public bool Draining => string.Equals(State, "draining", StringComparison.OrdinalIgnoreCase);
    public bool AcceptsNewRequests => Enabled;

    public bool AllowsCallKind(string? callKind)
    {
        if (AllowedCallKinds.Count == 0 || AllowedCallKinds.Contains("*")) return true;
        if (string.IsNullOrWhiteSpace(callKind)) return false;
        return AllowedCallKinds.Contains(callKind.Trim(), StringComparer.OrdinalIgnoreCase);
    }

    public string MapModel(string? requested, string? routeModel = null)
    {
        var logical = !string.IsNullOrWhiteSpace(routeModel)
            ? routeModel!.Trim()
            : (!string.IsNullOrWhiteSpace(requested) ? requested!.Trim() : string.Empty);
        if (logical.Length > 0 && Models.TryGetValue(logical, out var mapped) && !string.IsNullOrWhiteSpace(mapped))
            return mapped.Trim();
        return logical.Length > 0 ? logical : DefaultModel;
    }

    public LlmApiConfig ToConfig() => new()
    {
        ApiId = ApiId,
        DisplayName = DisplayName,
        ProviderFamily = ProviderFamily,
        Protocol = Protocol,
        BaseUrl = BaseUrl,
        PathPrefix = PathPrefix,
        DefaultModel = DefaultModel,
        Models = new Dictionary<string, string>(Models, StringComparer.OrdinalIgnoreCase),
        Capabilities = Capabilities.ToList(),
        AllowedCallKinds = AllowedCallKinds.ToList(),
        State = State,
        Priority = Priority,
        Weight = Weight,
        TimeoutSec = TimeoutSec,
        Rpm = Rpm,
        Tpm = Tpm,
        DailyTokens = DailyTokens,
        DailyCostUsd = DailyCostUsd,
        UseTokens = UseTokens,
        UseCostUsd = UseCostUsd,
        MaxConcurrency = MaxConcurrency,
        FailureThreshold = FailureThreshold,
        CooldownSec = CooldownSec,
        SecretRef = SecretRef,
    };
}

/// <summary>对外 API 视图：只暴露密钥指纹，不暴露原文。</summary>
public sealed record LlmApiView(
    string ApiId,
    string DisplayName,
    string ProviderFamily,
    string Protocol,
    string BaseUrl,
    string? PathPrefix,
    string DefaultModel,
    IReadOnlyDictionary<string, string> Models,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<string> AllowedCallKinds,
    string State,
    int Priority,
    int Weight,
    int TimeoutSec,
    int Rpm,
    long Tpm,
    long DailyTokens,
    decimal? DailyCostUsd,
    long UseTokens,
    decimal? UseCostUsd,
    int MaxConcurrency,
    int FailureThreshold,
    int CooldownSec,
    string? SecretRef,
    string? KeyFingerprint,
    string KeyId);

public sealed record LlmRouteCandidate(string ApiId, string? Model = null);

public sealed record LlmCallTarget(
    LlmApiDescriptor Api,
    string UpstreamModel,
    string LogicalRoute,
    string RouteSource);

public sealed record LlmRouteResolution(
    IReadOnlyList<LlmCallTarget> Targets,
    string? ErrorCode,
    string? ErrorMessage,
    string LogicalRoute,
    string RouteSource)
{
    public bool Ok => Targets.Count > 0 && string.IsNullOrWhiteSpace(ErrorCode);
}

public sealed record LlmGatewayRouting(
    string DefaultRoute,
    IReadOnlyDictionary<string, IReadOnlyList<LlmRouteCandidate>> Routes,
    IReadOnlyDictionary<string, string> CallKindDefaults,
    bool AllowExplicitApiHeader);

public sealed record LlmGatewaySnapshot(
    IReadOnlyDictionary<string, LlmApiDescriptor> Apis,
    LlmGatewayRouting Routing,
    long Revision,
    string? LoadError = null)
{
    public LlmApiDescriptor? TryGetApi(string? apiId)
        => !string.IsNullOrWhiteSpace(apiId) && Apis.TryGetValue(apiId!.Trim(), out var api) ? api : null;

    public IReadOnlyList<LlmApiDescriptor> ListApis()
        => Apis.Values.OrderByDescending(a => a.Priority).ThenBy(a => a.ApiId, StringComparer.OrdinalIgnoreCase).ToList();
}

public sealed record LlmApiStatsView(
    string ApiId,
    string State,
    int Calls,
    int Success,
    int Failure,
    int Denied,
    long? Tokens,
    decimal? Costs,
    long? LatencyMsAvg,
    long? LatencyMsP50,
    long? LatencyMsP95,
    bool CircuitOpen,
    string? CircuitReason,
    int ConsecutiveFailures,
    string? KeyFingerprint,
    string? RouteSource,
    string? LastError);

public static class LlmApiConfigViewExtensions
{
    public static LlmApiView ToView(this LlmApiDescriptor api)
        => new(
            api.ApiId,
            api.DisplayName,
            api.ProviderFamily,
            api.Protocol,
            api.BaseUrl,
            api.PathPrefix,
            api.DefaultModel,
            api.Models,
            api.Capabilities.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
            api.AllowedCallKinds.ToList(),
            api.State,
            api.Priority,
            api.Weight,
            api.TimeoutSec,
            api.Rpm,
            api.Tpm,
            api.DailyTokens,
            api.DailyCostUsd,
            api.UseTokens,
            api.UseCostUsd,
            api.MaxConcurrency,
            api.FailureThreshold,
            api.CooldownSec,
            api.SecretRef,
            GateSecrets.Fingerprint(api.ApiKey),
            api.KeyId);

    public static LlmApiView ToView(this LlmApiConfig api)
        => new(
            api.ApiId,
            api.DisplayName,
            api.ProviderFamily,
            api.Protocol,
            api.BaseUrl,
            api.PathPrefix,
            api.DefaultModel,
            api.Models,
            api.Capabilities.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
            api.AllowedCallKinds.ToList(),
            api.State,
            api.Priority,
            api.Weight,
            api.TimeoutSec,
            api.Rpm,
            api.Tpm,
            api.DailyTokens,
            api.DailyCostUsd,
            api.UseTokens > 0 ? api.UseTokens : (api.TaskTokens ?? 0),
            api.UseCostUsd ?? api.TaskCostUsd,
            api.MaxConcurrency,
            api.FailureThreshold,
            api.CooldownSec,
            api.SecretRef,
            GateSecrets.Fingerprint(api.ApiKey),
            api.ApiId + "#" + (GateSecrets.Fingerprint(api.ApiKey) ?? "none"));
}
