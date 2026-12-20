using CallCenter.LlmGate.Control;
using CallCenter.LlmGate.Ledger;
using CallCenter.LlmGate.Model;
using CallCenter.LlmGate.Rules;

namespace CallCenter.LlmGate.Api;

/// <summary>
/// 多 API 注册表（单一权威）：持有不可变 <see cref="LlmGatewaySnapshot"/>，负责路由解析与管理面写操作。
/// 管理写操作先校验再原子替换快照，并落本机覆盖层（Data 已 gitignore），支持下次启动重载。
/// </summary>
public sealed class LlmApiRegistry
{
    private readonly object _sync = new();
    private readonly GateOptions _legacyOptions;
    private readonly string? _repoRoot;
    private readonly string? _dataRoot;
    private LlmGatewaySnapshot _snapshot;
    private long _revision;

    public LlmApiRegistry(GateOptions options, string? dataRoot = null, string? repoRoot = null)
    {
        _legacyOptions = options ?? throw new ArgumentNullException(nameof(options));
        _dataRoot = dataRoot ?? options.DataRoot;
        _repoRoot = repoRoot ?? GateDataPaths.TryFindRepoRoot();
        _snapshot = LlmGatewayConfigLoader.Load(options, _repoRoot, _dataRoot, 1);
        _revision = 1;
    }

    public LlmGatewaySnapshot Snapshot => Volatile.Read(ref _snapshot);

    public LlmGatewaySnapshot Reload()
    {
        lock (_sync)
        {
            var snapshot = LlmGatewayConfigLoader.Load(_legacyOptions, _repoRoot, _dataRoot, ++_revision);
            Volatile.Write(ref _snapshot, snapshot);
            return snapshot;
        }
    }

    /// <summary>gate.json 热重载后同步 legacy API 的连接面（不改变其他 API）。</summary>
    public void UpdateLegacy(string? upstream, string? provider, string? apiKey)
    {
        lock (_sync)
        {
            var current = _snapshot;
            if (!current.Apis.TryGetValue("legacy", out var legacy)) return;
            var cfg = legacy.ToConfig();
            if (!string.IsNullOrWhiteSpace(upstream)) cfg.BaseUrl = upstream!.Trim();
            if (!string.IsNullOrWhiteSpace(provider)) cfg.ProviderFamily = provider!.Trim();
            if (apiKey is not null) cfg.ApiKey = apiKey;
            var rebuilt = LlmGatewayConfigLoader.Load(_legacyOptions, _repoRoot, _dataRoot, ++_revision);
            var apis = rebuilt.Apis.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            // 重叠：若 legacy 由 options 合成，优先使用热更新后的字段；其他 API 保持不变。
            apis["legacy"] = new LlmApiDescriptor(
                cfg.ApiId, cfg.DisplayName, cfg.ProviderFamily, cfg.Protocol, cfg.BaseUrl.TrimEnd('/'),
                cfg.PathPrefix, cfg.DefaultModel, cfg.Models, legacy.Capabilities, legacy.AllowedCallKinds,
                legacy.State, legacy.Priority, legacy.Weight, legacy.TimeoutSec, legacy.Rpm, legacy.Tpm,
                legacy.DailyTokens, legacy.DailyCostUsd, legacy.UseTokens, legacy.UseCostUsd,
                legacy.MaxConcurrency, legacy.FailureThreshold, legacy.CooldownSec, legacy.SecretRef,
                string.IsNullOrWhiteSpace(cfg.ApiKey) ? null : cfg.ApiKey,
                "legacy#" + (GateSecrets.Fingerprint(cfg.ApiKey) ?? "none"));
            Volatile.Write(ref _snapshot, rebuilt with { Apis = apis });
        }
    }

    public LlmRouteResolution Resolve(
        string? routeAlias,
        string? callKind,
        string? explicitApiId,
        string? requestedModel)
    {
        var snapshot = Snapshot;
        var kind = string.IsNullOrWhiteSpace(callKind) ? "framework.chat" : callKind!.Trim().ToLowerInvariant();

        if (!string.IsNullOrWhiteSpace(explicitApiId))
        {
            if (!snapshot.Routing.AllowExplicitApiHeader)
                return new LlmRouteResolution(Array.Empty<LlmCallTarget>(), "explicit_api_not_allowed",
                    "当前策略禁止显式指定 API（AllowExplicitApiHeader=false）", explicitApiId!.Trim(), "explicit");
            return ResolveExplicit(snapshot, explicitApiId!.Trim(), kind, requestedModel);
        }

        var alias = routeAlias?.Trim();
        var source = "explicit-route";
        if (string.IsNullOrWhiteSpace(alias)
            && snapshot.Routing.CallKindDefaults.TryGetValue(kind, out var byKind)
            && !string.IsNullOrWhiteSpace(byKind))
        {
            alias = byKind.Trim();
            source = "call-kind";
        }
        if (string.IsNullOrWhiteSpace(alias))
        {
            alias = snapshot.Routing.DefaultRoute;
            source = "default";
        }

        // 路由别名缺失时，允许直接以 ApiId 作为路由目标（受同样状态/调用类型约束）。
        if (!snapshot.Routing.Routes.TryGetValue(alias!, out var candidates))
        {
            if (snapshot.TryGetApi(alias) is not null)
                return ResolveExplicit(snapshot, alias!, kind, requestedModel, source);
            return new LlmRouteResolution(Array.Empty<LlmCallTarget>(), "route_not_found",
                $"未找到路由 '{alias}'", alias!, source);
        }

        var targets = new List<LlmCallTarget>();
        foreach (var candidate in candidates)
        {
            var api = snapshot.TryGetApi(candidate.ApiId);
            if (api is null) continue;
            if (!api.AcceptsNewRequests) continue;
            if (!string.Equals(api.Protocol, "openai-chat", StringComparison.OrdinalIgnoreCase)) continue;
            if (!api.AllowsCallKind(kind)) continue;
            var upstreamModel = api.MapModel(requestedModel, candidate.Model);
            targets.Add(new LlmCallTarget(api, upstreamModel, alias!, source));
        }

        if (targets.Count == 0)
        {
            return new LlmRouteResolution(Array.Empty<LlmCallTarget>(), "route_no_candidate",
                $"路由 '{alias}' 没有可用 API 候选（调用类型={kind}）", alias!, source);
        }

        return new LlmRouteResolution(targets, null, null, alias!, source);
    }

    private static LlmRouteResolution ResolveExplicit(
        LlmGatewaySnapshot snapshot, string apiId, string kind, string? requestedModel, string source = "explicit")
    {
        var api = snapshot.TryGetApi(apiId);
        if (api is null)
            return new LlmRouteResolution(Array.Empty<LlmCallTarget>(), "api_not_found",
                $"未找到 API '{apiId}'", apiId, source);
        if (!api.AcceptsNewRequests)
            return new LlmRouteResolution(Array.Empty<LlmCallTarget>(), "api_disabled",
                $"API '{apiId}' 当前状态={api.State}", apiId, source);
        if (!string.Equals(api.Protocol, "openai-chat", StringComparison.OrdinalIgnoreCase))
            return new LlmRouteResolution(Array.Empty<LlmCallTarget>(), "protocol_unsupported",
                $"API '{apiId}' 协议 {api.Protocol} 尚未接入适配器", apiId, source);
        if (!api.AllowsCallKind(kind))
            return new LlmRouteResolution(Array.Empty<LlmCallTarget>(), "api_call_kind_not_allowed",
                $"API '{apiId}' 不允许调用类型 '{kind}'", apiId, source);
        var model = api.MapModel(requestedModel, null);
        return new LlmRouteResolution(new[] { new LlmCallTarget(api, model, apiId, source) }, null, null, apiId, source);
    }

    // ================= 管理面写操作 =================

    public string UpdateRouting(
        string? defaultRoute,
        Dictionary<string, List<LlmRouteCandidate>>? routes,
        Dictionary<string, string>? callKindDefaults,
        bool? allowExplicitApiHeader)
    {
        lock (_sync)
        {
            var current = Snapshot;
            var newRoutes = routes is null
                ? current.Routing.Routes.ToDictionary(kv => kv.Key, kv => kv.Value.ToList(), StringComparer.OrdinalIgnoreCase)
                : routes.ToDictionary(kv => kv.Key, kv => kv.Value.ToList(), StringComparer.OrdinalIgnoreCase);
            foreach (var pair in newRoutes)
            {
                foreach (var candidate in pair.Value)
                {
                    if (current.TryGetApi(candidate.ApiId) is null)
                        return $"已拒绝：路由 '{pair.Key}' 引用了不存在的 API '{candidate.ApiId}'";
                }
            }

            var newDefault = !string.IsNullOrWhiteSpace(defaultRoute)
                ? defaultRoute!.Trim()
                : current.Routing.DefaultRoute;
            if (!newRoutes.ContainsKey(newDefault))
                return $"已拒绝：DefaultRoute '{newDefault}' 不在路由表中";
            var newCallKinds = callKindDefaults is null
                ? current.Routing.CallKindDefaults.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase)
                : callKindDefaults.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            foreach (var pair in newCallKinds)
            {
                if (!newRoutes.ContainsKey(pair.Value))
                    return $"已拒绝：CallKindDefaults.{pair.Key} 指向不存在的路由 '{pair.Value}'";
            }

            var routing = new LlmGatewayRouting(
                newDefault,
                newRoutes.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<LlmRouteCandidate>)kv.Value, StringComparer.OrdinalIgnoreCase),
                newCallKinds,
                allowExplicitApiHeader ?? current.Routing.AllowExplicitApiHeader);
            VarWrite(current with { Routing = routing, Revision = ++_revision });
            PersistOverride(current: null, current.Apis, routing);
            return $"路由表已更新 | default={newDefault} | routes={newRoutes.Count} | revision={_revision}";
        }
    }

    private void VarWrite(LlmGatewaySnapshot snapshot) => Volatile.Write(ref _snapshot, snapshot);

    public IReadOnlyList<LlmApiView> ListApiViews()
        => Snapshot.ListApis().Select(a => a.ToView()).ToList();

    public LlmApiView? GetApiView(string apiId)
        => Snapshot.TryGetApi(apiId)?.ToView();

    public string SetState(string apiId, string state)
    {
        var normalized = (state ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized is not ("enabled" or "disabled" or "draining"))
            return $"已拒绝：非法状态 '{state}'（可用 enabled/disabled/draining）";
        lock (_sync)
        {
            var current = Snapshot;
            var api = current.TryGetApi(apiId);
            if (api is null) return $"未找到 API：{apiId}";
            var updated = api with { State = normalized };
            var apis = current.Apis.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            apis[updated.ApiId] = updated;
            Volatile.Write(ref _snapshot, current with { Apis = apis, Revision = ++_revision });
            PersistOverride(current: null, apis, current.Routing);
            return $"API {apiId} 状态已切换：{normalized}";
        }
    }

    public string RotateKey(string apiId, string? apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey)) return "已拒绝：apiKey 不能为空";
        lock (_sync)
        {
            var current = Snapshot;
            var api = current.TryGetApi(apiId);
            if (api is null) return $"未找到 API：{apiId}";
            var key = apiKey!.Trim();
            var updated = api with
            {
                ApiKey = key,
                KeyId = api.ApiId + "#" + (GateSecrets.Fingerprint(key) ?? "none"),
            };
            var apis = current.Apis.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            apis[updated.ApiId] = updated;
            Volatile.Write(ref _snapshot, current with { Apis = apis, Revision = ++_revision });
            PersistOverride(current: null, apis, current.Routing);
            return $"API {apiId} 密钥已轮换 | fingerprint={GateSecrets.Fingerprint(key)}";
        }
    }

    public string UpsertApi(LlmApiConfig config)
    {
        if (config is null || string.IsNullOrWhiteSpace(config.ApiId))
            return "已拒绝：ApiId 不能为空";
        if (string.IsNullOrWhiteSpace(config.BaseUrl) || !GateCore.IsAbsoluteHttpUrl(config.BaseUrl))
            return $"已拒绝：BaseUrl 必须为绝对 http/https URL（收到 '{config.BaseUrl}'）";
        lock (_sync)
        {
            var current = Snapshot;
            var existing = current.TryGetApi(config.ApiId);
            var key = !string.IsNullOrWhiteSpace(config.ApiKey)
                ? config.ApiKey
                : (existing?.ApiKey ?? LlmGatewayConfigLoader.ResolveSecret(config.SecretRef, _dataRoot));
            var useTokens = config.UseTokens > 0 ? config.UseTokens : (config.TaskTokens ?? 0);
            var useCostUsd = config.UseCostUsd ?? config.TaskCostUsd;
            var descriptor = new LlmApiDescriptor(
                config.ApiId.Trim(),
                string.IsNullOrWhiteSpace(config.DisplayName) ? config.ApiId.Trim() : config.DisplayName.Trim(),
                string.IsNullOrWhiteSpace(config.ProviderFamily) ? "custom" : config.ProviderFamily.Trim(),
                string.IsNullOrWhiteSpace(config.Protocol) ? "openai-chat" : config.Protocol.Trim(),
                config.BaseUrl.Trim().TrimEnd('/'),
                config.PathPrefix,
                string.IsNullOrWhiteSpace(config.DefaultModel) ? "deepseek-chat" : config.DefaultModel.Trim(),
                new Dictionary<string, string>(config.Models ?? new(), StringComparer.OrdinalIgnoreCase),
                new HashSet<string>(config.Capabilities ?? new(), StringComparer.OrdinalIgnoreCase),
                new HashSet<string>(config.AllowedCallKinds ?? new(), StringComparer.OrdinalIgnoreCase),
                string.IsNullOrWhiteSpace(config.State) ? "enabled" : config.State.Trim().ToLowerInvariant(),
                config.Priority,
                Math.Max(1, config.Weight),
                Math.Max(0, config.TimeoutSec),
                Math.Max(0, config.Rpm),
                Math.Max(0, config.Tpm),
                Math.Max(0, config.DailyTokens),
                config.DailyCostUsd,
                Math.Max(0, useTokens),
                useCostUsd,
                Math.Max(0, config.MaxConcurrency),
                Math.Max(1, config.FailureThreshold),
                Math.Max(1, config.CooldownSec),
                config.SecretRef,
                string.IsNullOrWhiteSpace(key) ? null : key,
                config.ApiId.Trim() + "#" + (GateSecrets.Fingerprint(key) ?? "none"));
            var apis = current.Apis.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            apis[descriptor.ApiId] = descriptor;
            Volatile.Write(ref _snapshot, current with { Apis = apis, Revision = ++_revision });
            PersistOverride(current: null, apis, current.Routing);
            return $"API {descriptor.ApiId} 已保存 | keyFingerprint={GateSecrets.Fingerprint(key)}";
        }
    }

    private void PersistOverride(
        LlmGatewaySnapshot? current,
        IReadOnlyDictionary<string, LlmApiDescriptor> apis,
        LlmGatewayRouting routing)
    {
        try
        {
            var doc = LlmGatewayConfigLoader.LoadOverride(_dataRoot);
            foreach (var api in apis.Values)
            {
                // 只把管理面改过的/需要覆盖的 API 落盘；全部写入简化恢复，但 legacy 的 key 若来自 gate.json 不重复落盘。
                if (api.ApiId == "legacy" && string.Equals(api.ApiKey, _legacyOptions.UpstreamApiKey, StringComparison.Ordinal))
                    continue;
                var cfg = api.ToConfig();
                if (!string.IsNullOrWhiteSpace(api.ApiKey))
                {
                    // SecretRef 解析出的密钥不复制到覆盖层（保持唯一密钥源；轮换随 SecretRef 源生效）。
                    var resolvedSecret = !string.IsNullOrWhiteSpace(api.SecretRef)
                        ? LlmGatewayConfigLoader.ResolveSecret(api.SecretRef, _dataRoot)
                        : null;
                    cfg.ApiKey = !string.IsNullOrWhiteSpace(resolvedSecret)
                                 && string.Equals(resolvedSecret, api.ApiKey, StringComparison.Ordinal)
                        ? null
                        : api.ApiKey;
                }
                doc.Apis[api.ApiId] = cfg;
            }
            doc.Routers = routing.Routes.ToDictionary(
                kv => kv.Key,
                kv => kv.Value.ToList(),
                StringComparer.OrdinalIgnoreCase);
            doc.DefaultRoute = routing.DefaultRoute;
            doc.CallKindDefaults = routing.CallKindDefaults.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            doc.AllowExplicitApiHeader = routing.AllowExplicitApiHeader;
            LlmGatewayConfigLoader.SaveOverride(_dataRoot, doc);
        }
        catch
        {
            // 覆盖层写失败不破坏内存中的原子快照；管理面返回仍由调用方判断（后续可补可观测计数）。
        }
    }
}
