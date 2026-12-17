using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace CallCenter.LlmGate.Rules;

/// <summary>
/// gate.json 声明（阈值单源；UI 只切 mode，其余改动落本文件）。
/// <para>真实上游 key 只允许落可写覆盖层（<c>Data\llm-gate\gate.json</c>），不得进入仓库跟踪的默认文件。</para>
/// </summary>
public sealed class GateConfigFile
{
    public string Mode { get; set; } = "enforce";
    public string Listen { get; set; } = "http://127.0.0.1:8790";
    public string Upstream { get; set; } = "https://api.deepseek.com";

    /// <summary>真实上游 key（**遗留标量**，仅读兼容）：迁移后写入 <see cref="ApiKeys"/>，本字段不再落盘。</summary>
    public string? UpstreamApiKey { get; set; }

    /// <summary>多 key 列表（唯一持有面）；生效项由 <see cref="ActiveApiKeyId"/> 单点裁决。</summary>
    public List<GateApiKeyEntry> ApiKeys { get; set; } = new();

    /// <summary>生效 key 的 id（空 ⇒ 不注入 key，按客户端 Authorization 透传）。</summary>
    public string? ActiveApiKeyId { get; set; }

    public const string LegacyKeyId = "legacy";

    /// <summary>定价映射用的 provider（如 DeepSeek）；缺省按 upstream 主机推断。</summary>
    public string? UpstreamProvider { get; set; }

    public int MaxHop { get; set; } = 8;
    public int LoopRepeat { get; set; } = 6;
    public int LoopWindowSec { get; set; } = 60;
    public int CallsPerMinute { get; set; } = 60;
    public decimal SessionCostUsd { get; set; } = 4.00m;
    public decimal TaskCostUsd { get; set; } = 1.00m;
    public decimal DailyCostUsd { get; set; } = 10.00m;
    public long DailyTokens { get; set; } = 6_000_000;
    public long TaskTokens { get; set; } = 2_000_000;
    public decimal HoldCostUsd { get; set; } = 0.02m;
    public bool HoldUnknownModel { get; set; } = true;

    public int HoldTimeoutMs { get; set; } = 300_000;
    public int MaxPending { get; set; } = 32;
    public int RingSize { get; set; } = 2000;
    public int UpstreamTimeoutSec { get; set; } = 120;
    public bool StoreBody { get; set; }
    public int PreviewChars { get; set; } = 200;

    public string? PricingPath { get; set; }
    public string? DataRoot { get; set; }

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
    };

    /// <summary>读取配置；缺件返回默认值（不静默失败：调用方应把路径打到状态栏）。坏件抛异常。</summary>
    public static GateConfigFile Load(string path)
    {
        if (!File.Exists(path))
        {
            return new GateConfigFile();
        }

        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<GateConfigFile>(json, ReadOptions) ?? new GateConfigFile();
    }

    /// <summary>遗留标量迁移为条目（唯一迁移点）：仅在列表为空且标量非空时执行，随后清空标量。</summary>
    public void MigrateLegacyKey()
    {
        if (ApiKeys.Count > 0 || string.IsNullOrWhiteSpace(UpstreamApiKey))
        {
            return;
        }

        ApiKeys.Add(new GateApiKeyEntry
        {
            Id = LegacyKeyId,
            Provider = UpstreamProvider,
            Upstream = Upstream,
            Key = UpstreamApiKey!,
        });
        ActiveApiKeyId = LegacyKeyId;
        UpstreamApiKey = null;
    }

    /// <summary>生效 key 条目（唯一裁决点：列表非空看 ActiveApiKeyId；空列表回退遗留标量；无 ⇒ null）。</summary>
    public GateApiKeyEntry? ActiveKeyEntry()
    {
        if (ApiKeys.Count > 0)
        {
            return string.IsNullOrWhiteSpace(ActiveApiKeyId)
                ? null
                : ApiKeys.FirstOrDefault(k => string.Equals(k.Id, ActiveApiKeyId, StringComparison.Ordinal));
        }

        return string.IsNullOrWhiteSpace(UpstreamApiKey)
            ? null
            : new GateApiKeyEntry
            {
                Id = LegacyKeyId,
                Provider = UpstreamProvider,
                Upstream = Upstream,
                Key = UpstreamApiKey!,
            };
    }

    /// <summary>当前生效 key 原文（空 ⇒ 透传）。</summary>
    public string? EffectiveApiKey => ActiveKeyEntry()?.Key;

    /// <summary>
    /// 写入 key：同 (provider, upstream) 已存在 ⇒ 更新该条；否则新增一条（多 key 并存）并置为生效。
    /// provider/upstream 缺省取声明的全局值。
    /// </summary>
    public GateApiKeyEntry SetKey(string key, string? provider, string? upstream)
    {
        var p = string.IsNullOrWhiteSpace(provider) ? UpstreamProvider : provider.Trim();
        var u = string.IsNullOrWhiteSpace(upstream) ? Upstream : upstream.Trim();

        var entry = ApiKeys.FirstOrDefault(k =>
            string.Equals(k.Provider ?? string.Empty, p ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            && string.Equals(k.Upstream ?? string.Empty, u ?? string.Empty, StringComparison.OrdinalIgnoreCase));

        if (entry is null)
        {
            entry = new GateApiKeyEntry { Id = NextKeyId(), Provider = p, Upstream = u };
            ApiKeys.Add(entry);
        }

        entry.Key = key;
        ActiveApiKeyId = entry.Id;
        return entry;
    }

    /// <summary>删除指定 key；删的是生效项 ⇒ 生效位清空（不自动改选，避免隐式换凭证）。</summary>
    public bool RemoveKey(string id)
    {
        var removed = ApiKeys.RemoveAll(k => string.Equals(k.Id, id, StringComparison.Ordinal)) > 0;
        if (string.Equals(ActiveApiKeyId, id, StringComparison.Ordinal))
        {
            ActiveApiKeyId = null;
        }

        return removed;
    }

    /// <summary>显式改选生效 key（id 不存在 ⇒ 拒绝，不改状态）。</summary>
    public bool SetActiveKey(string id)
    {
        if (!ApiKeys.Any(k => string.Equals(k.Id, id, StringComparison.Ordinal)))
        {
            return false;
        }

        ActiveApiKeyId = id;
        return true;
    }

    private string NextKeyId()
    {
        var i = ApiKeys.Count + 1;
        while (ApiKeys.Any(k => string.Equals(k.Id, $"key-{i}", StringComparison.Ordinal)))
        {
            i++;
        }

        return $"key-{i}";
    }

    /// <summary>
    /// 局部写盘（读改写保留未知键）：更新 upstream/provider，key 操作落到 <see cref="ApiKeys"/>（唯一持有面）。
    /// <paramref name="clearApiKey"/> = 删除生效条目；<paramref name="apiKey"/> = 写入/更新生效条目。
    /// 写入采用「临时文件 + 同卷替换」，避免半截文件被热加载。
    /// </summary>
    public static GateConfigFile SavePartial(
        string path, string? upstream = null, string? apiKey = null, bool clearApiKey = false,
        string? upstreamProvider = null)
    {
        var state = Load(path);
        state.MigrateLegacyKey();
        if (!string.IsNullOrWhiteSpace(upstream))
        {
            state.Upstream = upstream.Trim();
        }

        if (!string.IsNullOrWhiteSpace(upstreamProvider))
        {
            state.UpstreamProvider = upstreamProvider.Trim();
        }

        if (clearApiKey)
        {
            var active = state.ActiveKeyEntry();
            if (active is not null)
            {
                state.RemoveKey(active.Id);
            }
        }
        else if (!string.IsNullOrWhiteSpace(apiKey))
        {
            state.SetKey(apiKey, state.UpstreamProvider, state.Upstream);
        }

        return SaveState(path, state);
    }

    /// <summary>
    /// 整份声明写盘（唯一写原语）：保留未知键；key 只写 <c>apiKeys</c> + <c>activeApiKeyId</c>，
    /// 遗留标量 <c>upstreamApiKey</c> 一律移除（迁移为条目，避免同一事实两个写面）。
    /// </summary>
    public static GateConfigFile SaveState(string path, GateConfigFile state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("配置路径不能为空", nameof(path));
        }

        state.MigrateLegacyKey();

        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        JsonObject node;
        if (File.Exists(path))
        {
            var text = File.ReadAllText(path);
            node = string.IsNullOrWhiteSpace(text)
                ? new JsonObject()
                : JsonNode.Parse(text) as JsonObject ?? new JsonObject();
        }
        else
        {
            node = new JsonObject();
        }

        node["upstream"] = state.Upstream;
        if (string.IsNullOrWhiteSpace(state.UpstreamProvider))
        {
            node.Remove("upstreamProvider");
        }
        else
        {
            node["upstreamProvider"] = state.UpstreamProvider;
        }

        node.Remove("upstreamApiKey");

        if (state.ApiKeys.Count == 0)
        {
            node.Remove("apiKeys");
        }
        else
        {
            var arr = new JsonArray();
            foreach (var key in state.ApiKeys)
            {
                var item = new JsonObject
                {
                    ["id"] = key.Id,
                    ["key"] = key.Key,
                };
                if (!string.IsNullOrWhiteSpace(key.Provider))
                {
                    item["provider"] = key.Provider;
                }

                if (!string.IsNullOrWhiteSpace(key.Upstream))
                {
                    item["upstream"] = key.Upstream;
                }

                arr.Add(item);
            }

            node["apiKeys"] = arr;
        }

        if (string.IsNullOrWhiteSpace(state.ActiveApiKeyId))
        {
            node.Remove("activeApiKeyId");
        }
        else
        {
            node["activeApiKeyId"] = state.ActiveApiKeyId;
        }

        var tmp = path + ".tmp";
        File.WriteAllText(tmp, node.ToJsonString(WriteOptions));
        File.Move(tmp, path, overwrite: true);
        return Load(path);
    }

    public GateOptions ToOptions(string configPath, string? modeOverride = null, string? listenOverride = null,
        string? upstreamOverride = null, string? dataRootOverride = null)
        => new()
        {
            Mode = modeOverride ?? Mode,
            Listen = NormalizeListen(listenOverride ?? Listen),
            Upstream = upstreamOverride ?? Upstream,
            UpstreamApiKey = EffectiveApiKey,
            UpstreamProvider = UpstreamProvider,
            MaxHop = MaxHop,
            LoopRepeat = LoopRepeat,
            LoopWindowSec = LoopWindowSec,
            CallsPerMinute = CallsPerMinute,
            SessionCostUsd = SessionCostUsd,
            TaskCostUsd = TaskCostUsd,
            DailyCostUsd = DailyCostUsd,
            DailyTokens = DailyTokens,
            TaskTokens = TaskTokens,
            HoldCostUsd = HoldCostUsd,
            HoldUnknownModel = HoldUnknownModel,
            HoldTimeoutMs = HoldTimeoutMs,
            MaxPending = MaxPending,
            RingSize = RingSize,
            UpstreamTimeoutSec = UpstreamTimeoutSec,
            StoreBody = StoreBody,
            PreviewChars = PreviewChars,
            DataRoot = dataRootOverride ?? DataRoot,
            ConfigPath = configPath,
        };

    private static string NormalizeListen(string listen)
        => listen.EndsWith('/') ? listen.TrimEnd('/') : listen;
}

/// <summary>多 key 条目（gate.json <c>apiKeys[]</c> 元素）：key 原文 + 归属 provider/upstream，id 为稳定标识。</summary>
public sealed class GateApiKeyEntry
{
    public string Id { get; set; } = string.Empty;
    public string? Provider { get; set; }
    public string? Upstream { get; set; }
    public string Key { get; set; } = string.Empty;
}
