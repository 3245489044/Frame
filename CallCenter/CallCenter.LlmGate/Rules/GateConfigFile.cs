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

    /// <summary>真实上游 key（字面量）；空 = 不注入（保持客户端 Authorization 透传）。</summary>
    public string? UpstreamApiKey { get; set; }

    /// <summary>定价映射用的 provider（如 DeepSeek）；缺省按 upstream 主机推断。</summary>
    public string? UpstreamProvider { get; set; }

    public int MaxHop { get; set; } = 8;
    public int LoopRepeat { get; set; } = 6;
    public int LoopWindowSec { get; set; } = 60;
    public int CallsPerMinute { get; set; } = 60;
    public decimal SessionCostUsd { get; set; } = 1.00m;
    public decimal TaskCostUsd { get; set; } = 0.50m;
    public decimal DailyCostUsd { get; set; } = 10.00m;
    public long DailyTokens { get; set; } = 5_000_000;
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

    /// <summary>
    /// 局部写盘（读改写保留未知键）：只更新非空字段；<paramref name="clearApiKey"/> 显式移除 key。
    /// 写入采用「临时文件 + 同卷替换」，避免半截文件被热加载。
    /// </summary>
    public static GateConfigFile SavePartial(
        string path, string? upstream = null, string? apiKey = null, bool clearApiKey = false,
        string? upstreamProvider = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("配置路径不能为空", nameof(path));
        }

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

        if (!string.IsNullOrWhiteSpace(upstream))
        {
            node["upstream"] = upstream.Trim();
        }

        if (!string.IsNullOrWhiteSpace(upstreamProvider))
        {
            node["upstreamProvider"] = upstreamProvider.Trim();
        }

        if (clearApiKey)
        {
            node.Remove("upstreamApiKey");
        }
        else if (!string.IsNullOrWhiteSpace(apiKey))
        {
            node["upstreamApiKey"] = apiKey;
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
            UpstreamApiKey = UpstreamApiKey,
            UpstreamProvider = UpstreamProvider,
            MaxHop = MaxHop,
            LoopRepeat = LoopRepeat,
            LoopWindowSec = LoopWindowSec,
            CallsPerMinute = CallsPerMinute,
            SessionCostUsd = SessionCostUsd,
            TaskCostUsd = TaskCostUsd,
            DailyCostUsd = DailyCostUsd,
            DailyTokens = DailyTokens,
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
