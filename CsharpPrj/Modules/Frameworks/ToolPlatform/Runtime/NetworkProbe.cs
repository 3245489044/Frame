using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.Frameworks.ToolPlatform;

public sealed record TcpEndpointProbeResult(string? Host, int? Port, bool Reachable, string? Error);

/// <summary>URL/TCP 端点可达性探测（结构化事实，不做业务语义判定）。</summary>
public static class NetworkEndpointProbe
{
    public static TcpEndpointProbeResult TestTcpReachable(string? url, int timeoutMs)
    {
        if (string.IsNullOrWhiteSpace(url))
            return new TcpEndpointProbeResult(null, null, false, "empty-url");

        var normalized = url.Trim();
        if (!Regex.IsMatch(normalized, @"^[a-zA-Z][a-zA-Z0-9+.-]*://"))
            normalized = "http://" + normalized;

        Uri uri;
        try
        {
            uri = new Uri(normalized);
        }
        catch (Exception ex)
        {
            return new TcpEndpointProbeResult(null, null, false, $"invalid-url: {ex.Message}");
        }

        var host = uri.Host;
        var port = uri.Port > 0
            ? uri.Port
            : string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase) ? 443 : 80;
        var client = new TcpClient();
        try
        {
            var task = client.ConnectAsync(host, port);
            var completed = task.Wait(timeoutMs);
            if (completed && client.Connected)
                return new TcpEndpointProbeResult(host, port, true, null);
            return new TcpEndpointProbeResult(host, port, false, completed ? "connect-failed" : $"timeout-{timeoutMs}ms");
        }
        catch (Exception ex)
        {
            var inner = ex;
            while (inner.InnerException is not null)
                inner = inner.InnerException!;
            return new TcpEndpointProbeResult(host, port, false, $"ECONNREFUSED/connect-failed: {inner.Message}");
        }
        finally
        {
            client.Dispose();
        }
    }
}

/// <summary>在 PATH 目录中按候选文件名查找可执行文件。</summary>
public static class ExecutablePathFinder
{
    public static string? FindOnPath(IEnumerable<string> names, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(names);
        var rawPath = path ?? Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(rawPath)) return null;
        foreach (var directory in rawPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var dir = directory.Trim().Trim('"');
            if (dir.Length == 0 || !Directory.Exists(dir)) continue;
            foreach (var name in names)
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                var candidate = Path.Combine(dir, name);
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }
}

public enum HttpJsonFetchFailure
{
    None = 0,
    Timeout = 1,
    Transport = 2,
    NonSuccessStatus = 3,
    NonJsonObject = 4,
}

public sealed record HttpJsonFetchResult(
    bool Ok,
    int StatusCode,
    JsonObject? Json,
    HttpJsonFetchFailure Failure,
    string? Error);

/// <summary>共享连接池的 HTTP GET → JSON 对象拉取器（无业务字段语义；失败分类供调用方映射）。</summary>
public static class HttpJsonFetcher
{
    private static readonly HttpClient SharedClient = CreateClient();

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public static async Task<HttpJsonFetchResult> GetObjectAsync(
        Uri uri,
        int timeoutMs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uri);
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(100, timeoutMs)));
            using var response = await SharedClient.GetAsync(uri, timeoutCts.Token).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            var body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            if (status != 200)
                return new HttpJsonFetchResult(false, status, null, HttpJsonFetchFailure.NonSuccessStatus, $"HTTP {status}");
            var root = JsonNode.Parse(body) as JsonObject;
            if (root is null)
                return new HttpJsonFetchResult(false, status, null, HttpJsonFetchFailure.NonJsonObject, "non-object-json");
            return new HttpJsonFetchResult(true, status, root, HttpJsonFetchFailure.None, null);
        }
        catch (OperationCanceledException)
        {
            return new HttpJsonFetchResult(false, 0, null, HttpJsonFetchFailure.Timeout, "timeout-or-canceled");
        }
        catch (Exception ex)
        {
            var inner = ex;
            while (inner.InnerException is not null) inner = inner.InnerException!;
            return new HttpJsonFetchResult(false, 0, null, HttpJsonFetchFailure.Transport, inner.Message);
        }
    }
}
