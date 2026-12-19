using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using CallCenter.LlmGate.Api;
using CallCenter.LlmGate.Ledger;
using CallCenter.LlmGate.Model;

namespace CallCenter.LlmGate.Ports;

/// <summary>
/// 跨进程端口实现（BCL HttpClient）：窗口函数库在独立代理进程之外时使用。
/// 只调 /api/gate/*，不承担 HTTP 宿主职责。
/// </summary>
public sealed class LlmGateHttpPorts : ILlmGateControl, ILlmGateQuery, IDisposable
{
    private readonly HttpClient _http;

    public LlmGateHttpPorts(string baseUrl, TimeSpan? timeout = null)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            throw new ArgumentException("LlmGate URL 不能为空", nameof(baseUrl));
        }

        BaseUrl = baseUrl.TrimEnd('/');
        _http = new HttpClient
        {
            BaseAddress = new Uri(BaseUrl + "/"),
            Timeout = timeout ?? TimeSpan.FromSeconds(5),
        };
    }

    public string BaseUrl { get; }

    // ---- 控制面 ----

    public string Status() => GetText("api/gate/status");

    public string SetMode(string mode)
        => PostText("api/gate/mode", new { mode });

    public string Halt(string? reason)
        => PostText("api/gate/halt", new { reason });

    public string Resume() => PostText("api/gate/resume", new { });

    public bool TryApprove(string callId, out string message)
    {
        message = PostText("api/gate/approve", new { callId });
        return message.StartsWith("已放行", StringComparison.Ordinal);
    }

    public bool TryDeny(string callId, string? reason, out string message)
    {
        message = PostText("api/gate/deny", new { callId, reason });
        return message.StartsWith("已拒绝", StringComparison.Ordinal);
    }

    // ---- 配置面 ----

    public GateConfigView GetConfig()
        => GetJson<GateConfigView>("api/gate/config")
           ?? throw new InvalidOperationException("LlmGate 配置响应为空");

    public string SetConfig(GateConfigUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);
        return PostText("api/gate/config", ConfigPayload(update));
    }

    public IReadOnlyList<LlmApiView> ListApis()
        => GetJson<List<LlmApiView>>("api/gate/apis") ?? new List<LlmApiView>();

    public string UpsertApi(LlmApiConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return PostText("api/gate/apis/" + Uri.EscapeDataString(config.ApiId), config, HttpMethod.Put);
    }

    public string SetApiState(string apiId, string state)
    {
        var action = (state ?? string.Empty).Trim().ToLowerInvariant();
        return PostText("api/gate/apis/" + Uri.EscapeDataString(apiId) + "/" + Uri.EscapeDataString(action), new { });
    }

    public string RotateApiKey(string apiId, string apiKey)
        => PostText("api/gate/apis/" + Uri.EscapeDataString(apiId) + "/rotate-key", new { apiKey });

    public LlmApiStatsView? GetApiStats(string apiId)
    {
        try
        {
            return GetJson<LlmApiStatsView>("api/gate/apis/" + Uri.EscapeDataString(apiId) + "/stats");
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    // ---- 异步面（UI 函数库走这里：真 await，不占用调用线程）----

    public Task<string> StatusAsync() => GetTextAsync("api/gate/status");

    public Task<string> SetModeAsync(string mode) => PostTextAsync("api/gate/mode", new { mode });

    public Task<string> HaltAsync(string? reason) => PostTextAsync("api/gate/halt", new { reason });

    public Task<string> ResumeAsync() => PostTextAsync("api/gate/resume", new { });

    public async Task<GateAck> TryApproveAsync(string callId)
    {
        var message = await PostTextAsync("api/gate/approve", new { callId }).ConfigureAwait(false);
        return new GateAck(message.StartsWith("已放行", StringComparison.Ordinal), message);
    }

    public async Task<GateAck> TryDenyAsync(string callId, string? reason)
    {
        var message = await PostTextAsync("api/gate/deny", new { callId, reason }).ConfigureAwait(false);
        return new GateAck(message.StartsWith("已拒绝", StringComparison.Ordinal), message);
    }

    public async Task<GateConfigView> GetConfigAsync()
        => await GetJsonAsync<GateConfigView>("api/gate/config").ConfigureAwait(false)
           ?? throw new InvalidOperationException("LlmGate 配置响应为空");

    public Task<string> SetConfigAsync(GateConfigUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);
        return PostTextAsync("api/gate/config", ConfigPayload(update));
    }

    public async Task<GateStats> SnapshotStatsAsync()
        => await GetJsonAsync<GateStats>("api/gate/stats").ConfigureAwait(false)
           ?? throw new InvalidOperationException("LlmGate 统计响应为空");

    public async Task<IReadOnlyList<LlmCallSpan>> SnapshotCallsAsync(string? filter, int take)
        => await GetJsonAsync<List<LlmCallSpan>>(CallsUrl(filter, take)).ConfigureAwait(false)
           ?? new List<LlmCallSpan>();

    public async Task<IReadOnlyList<PendingView>> SnapshotPendingAsync()
        => await GetJsonAsync<List<PendingView>>("api/gate/pending").ConfigureAwait(false)
           ?? new List<PendingView>();

    public Task<LlmCallSpan?> FindAsync(string callId)
        => string.IsNullOrWhiteSpace(callId) ? Task.FromResult<LlmCallSpan?>(null) : FindAsyncCore(callId);

    private async Task<LlmCallSpan?> FindAsyncCore(string callId)
    {
        try
        {
            return await GetJsonAsync<LlmCallSpan>("api/gate/detail?callId=" + Uri.EscapeDataString(callId))
                .ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    private string PostText(string path, object payload, HttpMethod method)
    {
        using var req = new HttpRequestMessage(method, path)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
        };
        using var resp = _http.SendAsync(req).GetAwaiter().GetResult();
        var text = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}: {text}", null, resp.StatusCode);
        return text;
    }

    private static object ConfigPayload(GateConfigUpdate update)
        => new
        {
            upstream = update.Upstream,
            apiKey = update.ApiKey,
            clearApiKey = update.ClearApiKey,
            upstreamProvider = update.UpstreamProvider,
        };

    private static string CallsUrl(string? filter, int take)
    {
        var url = $"api/gate/calls?take={(take <= 0 ? 200 : take)}";
        if (!string.IsNullOrWhiteSpace(filter))
        {
            url += "&filter=" + Uri.EscapeDataString(filter);
        }

        return url;
    }

    // ---- 读面 ----

    public GateStats SnapshotStats()
        => GetJson<GateStats>("api/gate/stats")
           ?? throw new InvalidOperationException("LlmGate 统计响应为空");

    public IReadOnlyList<LlmCallSpan> SnapshotCalls(string? filter, int take)
        => GetJson<List<LlmCallSpan>>(CallsUrl(filter, take)) ?? new List<LlmCallSpan>();

    public IReadOnlyList<PendingView> SnapshotPending()
        => GetJson<List<PendingView>>("api/gate/pending") ?? new List<PendingView>();

    public LlmCallSpan? Find(string callId)
    {
        if (string.IsNullOrWhiteSpace(callId))
        {
            return null;
        }

        try
        {
            return GetJson<LlmCallSpan>("api/gate/detail?callId=" + Uri.EscapeDataString(callId));
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public void Dispose() => _http.Dispose();

    // ---- 传输 ----

    // 同步版仅供端口接口的同步面（进程内/工具脚本）使用；UI 函数库一律走下面的异步版。
    private string GetText(string relative)
    {
        using var response = _http.GetAsync(relative).ConfigureAwait(false).GetAwaiter().GetResult();
        var body = response.Content.ReadAsStringAsync().ConfigureAwait(false).GetAwaiter().GetResult();
        EnsureSuccess(response, body);
        return body;
    }

    private string PostText(string relative, object payload)
    {
        var json = JsonSerializer.Serialize(payload, GateJson.Options);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = _http.PostAsync(relative, content).ConfigureAwait(false).GetAwaiter().GetResult();
        var body = response.Content.ReadAsStringAsync().ConfigureAwait(false).GetAwaiter().GetResult();
        EnsureSuccess(response, body);
        return body;
    }

    private T? GetJson<T>(string relative)
    {
        var text = GetText(relative);
        return string.IsNullOrWhiteSpace(text)
            ? default
            : JsonSerializer.Deserialize<T>(text, GateJson.Options);
    }

    /// <summary>真异步读取：不关线程、不 GetResult，网络往返期间调用线程（UI）可继续泵消息。</summary>
    private async Task<string> GetTextAsync(string relative)
    {
        using var response = await _http.GetAsync(relative).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        EnsureSuccess(response, body);
        return body;
    }

    private async Task<string> PostTextAsync(string relative, object payload)
    {
        var json = JsonSerializer.Serialize(payload, GateJson.Options);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync(relative, content).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        EnsureSuccess(response, body);
        return body;
    }

    private async Task<T?> GetJsonAsync<T>(string relative)
    {
        var text = await GetTextAsync(relative).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(text)
            ? default
            : JsonSerializer.Deserialize<T>(text, GateJson.Options);
    }

    private static void EnsureSuccess(HttpResponseMessage response, string body)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        throw new HttpRequestException(
            $"LlmGate 控制端点返回 {(int)response.StatusCode}: {body}",
            inner: null,
            statusCode: response.StatusCode);
    }
}
