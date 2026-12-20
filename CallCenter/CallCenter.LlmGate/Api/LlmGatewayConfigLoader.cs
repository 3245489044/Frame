using System.Globalization;
using System.Text.Json;
using CallCenter.LlmGate.Ledger;
using CallCenter.LlmGate.Model;
using CallCenter.LlmGate.Rules;

namespace CallCenter.LlmGate.Api;

/// <summary>
/// 多 API 配置装载：非敏感声明面 <c>Config/llm/apis.ushar</c> + <c>routing.ushar</c>，
/// 叠加本机可写覆盖层 <c>Data/llm-gate/apis.override.json</c>，并解析 SecretRef 到运行时密钥。
/// legacy API 由既有 gate.json（GateOptions.Upstream/UpstreamProvider/UpstreamApiKey）合成，保证兼容。
/// </summary>
public static class LlmGatewayConfigLoader
{
    public sealed record OverrideDocument
    {
        public Dictionary<string, LlmApiConfig> Apis { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<LlmRouteCandidate>> Routers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public string? DefaultRoute { get; set; }
        public Dictionary<string, string> CallKindDefaults { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public bool? AllowExplicitApiHeader { get; set; }
    }

    private static readonly JsonSerializerOptions JsonRead = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions JsonWrite = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public static string ResolveApisPath(string? repoRoot)
        => !string.IsNullOrWhiteSpace(repoRoot)
            ? Path.Combine(repoRoot!, "Config", "llm", "apis.ushar")
            : Path.Combine(AppContext.BaseDirectory, "Config", "llm", "apis.ushar");

    public static string ResolveRoutingPath(string? repoRoot)
    {
        if (!string.IsNullOrWhiteSpace(repoRoot))
        {
            var root = Path.Combine(repoRoot!, "Config", "llm", "routing.ushar");
            if (File.Exists(root)) return root;
            return Path.Combine(repoRoot!, "Projects", "Plug", "Agent", "Config", "llm", "routing.ushar");
        }

        return Path.Combine(AppContext.BaseDirectory, "Config", "llm", "routing.ushar");
    }

    public static string ResolveOverridePath(string? dataRoot)
        => Path.Combine(GateDataPaths.ResolveCallDirectory(dataRoot), "apis.override.json");

    public static string ResolveSecretsPath(string? dataRoot)
        => Path.Combine(GateDataPaths.ResolveCallDirectory(dataRoot), "secrets.local.json");

    public static LlmGatewaySnapshot Load(GateOptions legacyOptions, string? repoRoot, string? dataRoot, long revision = 0)
    {
        var apis = new Dictionary<string, LlmApiDescriptor>(StringComparer.OrdinalIgnoreCase);
        var routes = new Dictionary<string, List<LlmRouteCandidate>>(StringComparer.OrdinalIgnoreCase);
        var callKindDefaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var defaultRoute = "chat.default";
        var allowExplicitApiHeader = false;
        var warnings = new List<string>();

        // legacy API：由现有 gate options 合成，始终可用；若覆盖层显式修改 legacy 则覆盖。
        AddLegacy(apis, legacyOptions);

        var apisPath = ResolveApisPath(repoRoot);
        if (File.Exists(apisPath))
        {
            try
            {
                var entries = ParseUshar(apisPath);
                var configs = ParseApis(entries);
                foreach (var cfg in configs.Values)
                {
                    var resolved = BuildDescriptor(cfg, dataRoot);
                    apis[resolved.ApiId] = resolved;
                }
            }
            catch (Exception ex)
            {
                warnings.Add("apis_load_failed:" + ex.Message);
            }
        }
        else
        {
            warnings.Add("apis_config_missing:" + apisPath);
        }

        var routingPath = ResolveRoutingPath(repoRoot);
        if (File.Exists(routingPath))
        {
            try
            {
                var entries = ParseUshar(routingPath);
                ParseRouting(entries, routes, callKindDefaults, ref defaultRoute, ref allowExplicitApiHeader);
            }
            catch (Exception ex)
            {
                warnings.Add("routing_load_failed:" + ex.Message);
            }
        }

        // 覆盖层（管理面写入/密钥轮换）
        var overridePath = ResolveOverridePath(dataRoot);
        if (File.Exists(overridePath))
        {
            try
            {
                var doc = JsonSerializer.Deserialize<OverrideDocument>(File.ReadAllText(overridePath), JsonRead)
                          ?? new OverrideDocument();
                foreach (var pair in doc.Apis)
                {
                    if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value is null) continue;
                    var cfg = pair.Value;
                    cfg.ApiId = string.IsNullOrWhiteSpace(cfg.ApiId) ? pair.Key : cfg.ApiId;
                    apis[cfg.ApiId] = BuildDescriptor(cfg, dataRoot);
                }

                foreach (var pair in doc.Routers)
                {
                    if (pair.Value is not null) routes[pair.Key] = pair.Value.ToList();
                }

                if (!string.IsNullOrWhiteSpace(doc.DefaultRoute)) defaultRoute = doc.DefaultRoute!.Trim();
                foreach (var pair in doc.CallKindDefaults)
                    callKindDefaults[pair.Key] = pair.Value;
                if (doc.AllowExplicitApiHeader.HasValue) allowExplicitApiHeader = doc.AllowExplicitApiHeader.Value;
            }
            catch (Exception ex)
            {
                warnings.Add("override_load_failed:" + ex.Message);
            }
        }

        // 缺省路由：保持旧行为（不传路由 → legacy API）。
        if (!routes.ContainsKey("chat.default"))
            routes["chat.default"] = new List<LlmRouteCandidate> { new("legacy") };
        if (!routes.ContainsKey("distill.default") && apis.ContainsKey("distill-dedicated"))
            routes["distill.default"] = new List<LlmRouteCandidate> { new("distill-dedicated", "distill-default") };
        if (string.IsNullOrWhiteSpace(defaultRoute) || !routes.ContainsKey(defaultRoute))
            defaultRoute = "chat.default";
        if (!callKindDefaults.ContainsKey("offline.distill") && routes.ContainsKey("distill.default"))
            callKindDefaults["offline.distill"] = "distill.default";

        var routing = new LlmGatewayRouting(
            defaultRoute.Trim(),
            routes.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<LlmRouteCandidate>)kv.Value.ToList(), StringComparer.OrdinalIgnoreCase),
            callKindDefaults.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase),
            allowExplicitApiHeader);

        return new LlmGatewaySnapshot(
            apis.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase),
            routing,
            revision,
            warnings.Count == 0 ? null : string.Join("; ", warnings));
    }

    public static OverrideDocument LoadOverride(string? dataRoot)
    {
        var path = ResolveOverridePath(dataRoot);
        if (!File.Exists(path)) return new OverrideDocument();
        try
        {
            return JsonSerializer.Deserialize<OverrideDocument>(File.ReadAllText(path), JsonRead) ?? new OverrideDocument();
        }
        catch
        {
            return new OverrideDocument();
        }
    }

    public static void SaveOverride(string? dataRoot, OverrideDocument doc)
    {
        var path = ResolveOverridePath(dataRoot);
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(doc, JsonWrite));
        File.Move(tmp, path, overwrite: true);
    }

    private static void AddLegacy(Dictionary<string, LlmApiDescriptor> apis, GateOptions options)
    {
        var api = new LlmApiConfig
        {
            ApiId = "legacy",
            DisplayName = "Legacy Gateway Upstream",
            ProviderFamily = string.IsNullOrWhiteSpace(options.UpstreamProvider) ? InferProvider(options.Upstream) : options.UpstreamProvider!,
            Protocol = "openai-chat",
            BaseUrl = options.Upstream,
            DefaultModel = "deepseek-chat",
            Models = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            State = "enabled",
            Priority = 100,
            TimeoutSec = options.UpstreamTimeoutSec,
            ApiKey = options.UpstreamApiKey,
        };
        apis[api.ApiId] = BuildDescriptor(api, dataRoot: null, overrideKey: options.UpstreamApiKey);
    }

    private static string InferProvider(string? upstream)
    {
        if (Uri.TryCreate(upstream, UriKind.Absolute, out var uri))
        {
            if (uri.Host.Contains("deepseek", StringComparison.OrdinalIgnoreCase)) return "DeepSeek";
            if (uri.Host.Contains("openai", StringComparison.OrdinalIgnoreCase)) return "OpenAI";
            if (uri.Host.Contains("anthropic", StringComparison.OrdinalIgnoreCase)) return "Anthropic";
        }
        return "custom";
    }

    private static LlmApiDescriptor BuildDescriptor(LlmApiConfig cfg, string? dataRoot, string? overrideKey = null)
    {
        var key = overrideKey;
        if (string.IsNullOrWhiteSpace(key)) key = cfg.ApiKey;
        if (string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(cfg.SecretRef))
            key = ResolveSecret(cfg.SecretRef, dataRoot);

        var apiId = cfg.ApiId.Trim();
        var models = new Dictionary<string, string>(cfg.Models ?? new(), StringComparer.OrdinalIgnoreCase);
        var caps = new HashSet<string>(cfg.Capabilities ?? new(), StringComparer.OrdinalIgnoreCase);
        var allowed = new HashSet<string>(cfg.AllowedCallKinds ?? new(), StringComparer.OrdinalIgnoreCase);
        var keyId = apiId + "#" + (GateSecrets.Fingerprint(key) ?? "none");
        var useTokens = cfg.UseTokens > 0 ? cfg.UseTokens : (cfg.TaskTokens ?? 0);
        var useCostUsd = cfg.UseCostUsd ?? cfg.TaskCostUsd;
        return new LlmApiDescriptor(
            apiId,
            string.IsNullOrWhiteSpace(cfg.DisplayName) ? apiId : cfg.DisplayName.Trim(),
            string.IsNullOrWhiteSpace(cfg.ProviderFamily) ? "custom" : cfg.ProviderFamily.Trim(),
            string.IsNullOrWhiteSpace(cfg.Protocol) ? "openai-chat" : cfg.Protocol.Trim(),
            cfg.BaseUrl?.Trim().TrimEnd('/') ?? string.Empty,
            string.IsNullOrWhiteSpace(cfg.PathPrefix) ? null : cfg.PathPrefix.Trim(),
            string.IsNullOrWhiteSpace(cfg.DefaultModel) ? "deepseek-chat" : cfg.DefaultModel.Trim(),
            models,
            caps,
            allowed,
            string.IsNullOrWhiteSpace(cfg.State) ? "enabled" : cfg.State.Trim().ToLowerInvariant(),
            cfg.Priority,
            Math.Max(1, cfg.Weight),
            Math.Max(0, cfg.TimeoutSec),
            Math.Max(0, cfg.Rpm),
            Math.Max(0, cfg.Tpm),
            Math.Max(0, cfg.DailyTokens),
            cfg.DailyCostUsd,
            Math.Max(0, useTokens),
            useCostUsd,
            Math.Max(0, cfg.MaxConcurrency),
            Math.Max(1, cfg.FailureThreshold),
            Math.Max(1, cfg.CooldownSec),
            cfg.SecretRef,
            string.IsNullOrWhiteSpace(key) ? null : key,
            keyId);
    }

    public static string? ResolveSecret(string? secretRef, string? dataRoot)
    {
        if (string.IsNullOrWhiteSpace(secretRef)) return null;
        var r = secretRef.Trim();
        if (r.StartsWith("env:", StringComparison.OrdinalIgnoreCase))
            return Environment.GetEnvironmentVariable(r["env:".Length..].Trim());
        if (r.StartsWith("secret://", StringComparison.OrdinalIgnoreCase))
            r = r["secret://".Length..];
        var path = ResolveSecretsPath(dataRoot);
        if (File.Exists(path))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("secrets", out var secrets)
                    && secrets.ValueKind == JsonValueKind.Object
                    && secrets.TryGetProperty(r, out var entry)
                    && entry.ValueKind == JsonValueKind.Object
                    && entry.TryGetProperty("apiKey", out var key)
                    && key.ValueKind == JsonValueKind.String)
                {
                    return key.GetString();
                }
            }
            catch
            {
                // 密钥文件损坏时继续尝试环境变量；不静默把空 key 当成有效鉴权。
            }
        }

        var envName = "LLM_SECRET_" + new string(r.Select(c => char.IsLetterOrDigit(c) ? char.ToUpperInvariant(c) : '_').ToArray());
        return Environment.GetEnvironmentVariable(envName);
    }

    /// <summary>读取 ushar 风格的 <c>Key = Value</c> 行（忽略注释与 [Config] 头）。</summary>
    public static Dictionary<string, string> ParseUshar(string path)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith('[')) continue;
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
                value = value[1..^1];
            if (key.Length > 0) result[key] = value;
        }
        return result;
    }

    public static Dictionary<string, LlmApiConfig> ParseApis(Dictionary<string, string> entries)
    {
        var result = new Dictionary<string, LlmApiConfig>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in entries)
        {
            if (!pair.Key.StartsWith("Apis.", StringComparison.OrdinalIgnoreCase)) continue;
            var rest = pair.Key["Apis.".Length..];
            var dot = rest.IndexOf('.');
            if (dot <= 0) continue;
            var apiId = rest[..dot].Trim();
            var field = rest[(dot + 1)..].Trim();
            if (apiId.Length == 0 || field.Length == 0) continue;
            if (!result.TryGetValue(apiId, out var cfg))
            {
                cfg = new LlmApiConfig { ApiId = apiId };
                result[apiId] = cfg;
            }

            var value = pair.Value?.Trim() ?? string.Empty;
            if (field.StartsWith("Models.", StringComparison.OrdinalIgnoreCase))
            {
                var logical = field["Models.".Length..].Trim();
                if (logical.Length > 0) cfg.Models[logical] = value;
                continue;
            }

            switch (field.ToLowerInvariant())
            {
                case "displayname": cfg.DisplayName = value; break;
                case "providerfamily": cfg.ProviderFamily = value; break;
                case "protocol": cfg.Protocol = value; break;
                case "baseurl": cfg.BaseUrl = value; break;
                case "pathprefix": cfg.PathPrefix = value; break;
                case "defaultmodel": cfg.DefaultModel = value; break;
                case "state": cfg.State = value; break;
                case "enabled": cfg.State = IsTrue(value) ? "enabled" : "disabled"; break;
                case "priority": cfg.Priority = ParseInt(value, cfg.Priority); break;
                case "weight": cfg.Weight = ParseInt(value, cfg.Weight); break;
                case "timeoutsec": cfg.TimeoutSec = ParseInt(value, cfg.TimeoutSec); break;
                case "rpm": cfg.Rpm = ParseInt(value, cfg.Rpm); break;
                case "tpm": cfg.Tpm = ParseLong(value, cfg.Tpm); break;
                case "dailytokens": cfg.DailyTokens = ParseLong(value, cfg.DailyTokens); break;
                case "dailycostusd": cfg.DailyCostUsd = ParseDecimal(value); break;
                case "usetokens": cfg.UseTokens = ParseLong(value, cfg.UseTokens); break;
                case "usecostusd": cfg.UseCostUsd = ParseDecimal(value); break;
                case "tasktokens": if (cfg.UseTokens == 0) cfg.UseTokens = ParseLong(value, 0); break;
                case "taskcostusd": if (cfg.UseCostUsd is null) cfg.UseCostUsd = ParseDecimal(value); break;
                case "maxconcurrency": cfg.MaxConcurrency = ParseInt(value, cfg.MaxConcurrency); break;
                case "failurethreshold": cfg.FailureThreshold = ParseInt(value, cfg.FailureThreshold); break;
                case "cooldownsec": cfg.CooldownSec = ParseInt(value, cfg.CooldownSec); break;
                case "secretref": cfg.SecretRef = value; break;
                case "capabilities": cfg.Capabilities = SplitList(value); break;
                case "allowedcallkinds": cfg.AllowedCallKinds = SplitList(value); break;
            }
        }
        return result;
    }

    public static void ParseRouting(
        Dictionary<string, string> entries,
        Dictionary<string, List<LlmRouteCandidate>> routes,
        Dictionary<string, string> callKindDefaults,
        ref string defaultRoute,
        ref bool allowExplicitApiHeader)
    {
        foreach (var pair in entries)
        {
            var key = pair.Key;
            var value = pair.Value?.Trim() ?? string.Empty;
            if (key.StartsWith("Routes.", StringComparison.OrdinalIgnoreCase))
            {
                var alias = key["Routes.".Length..].Trim();
                if (alias.Length == 0) continue;
                routes[alias] = ParseCandidates(value);
            }
            else if (key.StartsWith("CallKindDefaults.", StringComparison.OrdinalIgnoreCase))
            {
                var callKind = key["CallKindDefaults.".Length..].Trim();
                if (callKind.Length > 0 && value.Length > 0) callKindDefaults[callKind] = value;
            }
            else if (key.Equals("DefaultRoute", StringComparison.OrdinalIgnoreCase) && value.Length > 0)
            {
                defaultRoute = value;
            }
            else if (key.Equals("AllowExplicitApiHeader", StringComparison.OrdinalIgnoreCase))
            {
                allowExplicitApiHeader = IsTrue(value);
            }
        }
    }

    public static List<LlmRouteCandidate> ParseCandidates(string value)
    {
        var result = new List<LlmRouteCandidate>();
        foreach (var part in SplitList(value, ';', '|'))
        {
            if (string.IsNullOrWhiteSpace(part)) continue;
            var seg = part.Trim();
            var idx = seg.IndexOf(':');
            if (idx > 0)
            {
                var apiId = seg[..idx].Trim();
                var model = seg[(idx + 1)..].Trim();
                if (apiId.Length > 0) result.Add(new LlmRouteCandidate(apiId, model.Length == 0 ? null : model));
            }
            else
            {
                result.Add(new LlmRouteCandidate(seg));
            }
        }
        return result;
    }

    private static List<string> SplitList(string value, params char[] extra)
    {
        var separators = new List<char> { ',', ' ', '\t' };
        if (extra is not null) separators.AddRange(extra);
        return value.Split(separators.ToArray(), StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => s.Length > 0)
            .ToList();
    }

    private static bool IsTrue(string? value)
        => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
           || string.Equals(value, "1", StringComparison.OrdinalIgnoreCase)
           || string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase)
           || string.Equals(value, "on", StringComparison.OrdinalIgnoreCase);

    private static int ParseInt(string? value, int fallback)
        => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : fallback;

    private static long ParseLong(string? value, long fallback)
        => long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : fallback;

    private static decimal? ParseDecimal(string? value)
        => decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var n) ? n : null;
}
