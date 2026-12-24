using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>租约记录中的通用 owner 字段；业务负载与 JSON 序列化由调用方负责。</summary>
public sealed record FileLeaseOwnerInfo(
    string? Token,
    int OwnerPid,
    string? OwnerStartedAtUtc,
    string? State,
    DateTimeOffset? UpdatedAtUtc = null);

/// <summary>基于记录文件的租约获取参数。</summary>
public sealed class FileLeaseRecordOptions
{
    public int GuardAttempts { get; init; } = 120;
    public int GuardDelayMs { get; init; } = 25;
    public int AcquireAttempts { get; init; } = 4;
    public bool UseGuard { get; init; } = true;
    public string? GuardPath { get; init; }
    public int OwnerStartTimeToleranceSeconds { get; init; } = 120;
    public int LeaseTtlSeconds { get; init; }
}

public enum FileLeaseAcquireOutcome
{
    Acquired,
    LiveOwner,
    Contention,
    GuardUnavailable,
}

public sealed record FileLeaseAcquireResult(
    FileLeaseAcquireOutcome Outcome,
    FileLease? Lease,
    string? ExistingContent,
    FileLeaseOwnerInfo? ExistingOwner,
    string? Error);

/// <summary>
/// 通用文件租约：进程内信号量 + 跨进程文件锁（持有型），以及基于 CreateNew 记录文件的租约（owner 存活/启动时间校验、
/// fencing token、guard 锁、竞争重试、交接与幂等释放）。不包含任何业务元数据或错误码映射。
/// </summary>
public sealed class FileLease : IDisposable
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> ProcessGates =
        new(StringComparer.OrdinalIgnoreCase);

    private FileStream? _heldStream;
    private SemaphoreSlim? _processGate;
    private Func<string, FileLeaseOwnerInfo?>? _parseOwner;
    private string? _content;
    private bool _useGuard = true;
    private int _guardAttempts = 120;
    private int _guardDelayMs = 25;
    private bool _handedOff;
    private bool _disposed;

    public string LockPath { get; }
    public string Token { get; }
    public string? Content => _content;
    public bool HandedOff => _handedOff;
    public bool IsRecordLease => _parseOwner is not null;

    private FileLease(string lockPath, string token)
    {
        LockPath = lockPath;
        Token = token;
    }

    /// <summary>
    /// 持有型锁：进程内按 <paramref name="resourceKey"/> 信号量串行 + 跨进程持有 <paramref name="lockPath"/> 文件。
    /// 超时抛 <see cref="IOException"/>，消息由调用方指定或使用通用文本。
    /// </summary>
    public static FileLease AcquireHeld(
        string resourceKey,
        string lockPath,
        int waitMs,
        string? timeoutMessage = null,
        int retryDelayMs = 25)
    {
        if (string.IsNullOrWhiteSpace(resourceKey))
            throw new ArgumentException("resourceKey required", nameof(resourceKey));
        if (string.IsNullOrWhiteSpace(lockPath))
            throw new ArgumentException("lockPath required", nameof(lockPath));

        var key = Path.GetFullPath(resourceKey);
        var gate = ProcessGates.GetOrAdd(key, static _ => new SemaphoreSlim(1, 1));
        var wait = Math.Max(0, waitMs);
        var deadline = Environment.TickCount64 + wait;
        var timeout = timeoutMessage ?? $"file-lease-timeout:{resourceKey}";
        if (!gate.Wait(wait))
            throw new IOException(timeout);

        try
        {
            var directory = Path.GetDirectoryName(lockPath);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory!);
            while (true)
            {
                try
                {
                    var stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    return new FileLease(lockPath, string.Empty)
                    {
                        _heldStream = stream,
                        _processGate = gate,
                    };
                }
                catch (IOException)
                {
                    if (Environment.TickCount64 >= deadline)
                        throw new IOException(timeout);
                    Thread.Sleep(Math.Max(1, retryDelayMs));
                }
            }
        }
        catch
        {
            gate.Release();
            throw;
        }
    }

    /// <summary>
    /// 以独占文件锁串行执行 <paramref name="body"/>；IO 异常按次数重试，最后一次异常继续抛出。
    /// 语义与既有本地文件锁循环一致（锁文件 OpenOrCreate + FileShare.None）。
    /// </summary>
    public static T RunExclusive<T>(
        string lockPath,
        int maxAttempts,
        int retryDelayMs,
        Func<T> body,
        Func<T>? onLockFailed = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(lockPath);
        ArgumentNullException.ThrowIfNull(body);

        var directory = Path.GetDirectoryName(lockPath);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory!);

        var attempts = Math.Max(0, maxAttempts);
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            FileStream? stream = null;
            try
            {
                stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                return body();
            }
            catch (IOException) when (attempt < attempts - 1)
            {
                Thread.Sleep(Math.Max(0, retryDelayMs));
            }
            finally
            {
                stream?.Dispose();
            }
        }

        if (onLockFailed is not null) return onLockFailed();
        throw new IOException($"file-lock-failed:{lockPath}");
    }

    /// <summary>
    /// 基于记录文件的租约获取：guard 互斥下读取既有记录、按 owner 存活判定回收死租约、CreateNew 写入新记录（fencing token）。
    /// </summary>
    public static FileLeaseAcquireResult AcquireRecord(
        string lockPath,
        FileLeaseRecordOptions options,
        Func<string, FileLeaseOwnerInfo?> parseOwner,
        Func<string, string> buildContent,
        Func<FileLeaseOwnerInfo, bool>? ownerAlive = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(lockPath);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(parseOwner);
        ArgumentNullException.ThrowIfNull(buildContent);

        var directory = Path.GetDirectoryName(lockPath);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory!);

        FileStream? guard = null;
        if (options.UseGuard)
        {
            var guardPath = options.GuardPath ?? (lockPath + ".guard");
            guard = TryOpenGuard(guardPath, options.GuardAttempts, options.GuardDelayMs);
            if (guard is null)
                return new FileLeaseAcquireResult(FileLeaseAcquireOutcome.GuardUnavailable, null, null, null, guardPath);
        }

        try
        {
            Func<FileLeaseOwnerInfo, bool> aliveCheck = ownerAlive ??
                (owner => IsProcessAlive(owner.OwnerPid, owner.OwnerStartedAtUtc, options.OwnerStartTimeToleranceSeconds));
            var attempts = Math.Max(1, options.AcquireAttempts);
            for (var attempt = 0; attempt < attempts; attempt++)
            {
                var existingRaw = AtomicFileStore.ReadTextOrNull(lockPath);
                if (existingRaw is not null)
                {
                    var owner = parseOwner(existingRaw);
                    if (owner is not null)
                    {
                        var alive = !IsExpired(owner.UpdatedAtUtc, options.LeaseTtlSeconds) && aliveCheck(owner);
                        if (alive)
                            return new FileLeaseAcquireResult(
                                FileLeaseAcquireOutcome.LiveOwner, null, existingRaw, owner, null);
                        AtomicFileStore.TryDelete(lockPath);
                    }
                }

                var token = Guid.NewGuid().ToString("N");
                var content = buildContent(token);
                if (AtomicFileStore.TryWriteNew(lockPath, content))
                {
                    var lease = new FileLease(lockPath, token)
                    {
                        _parseOwner = parseOwner,
                        _content = content,
                        _useGuard = options.UseGuard,
                        _guardAttempts = options.GuardAttempts,
                        _guardDelayMs = options.GuardDelayMs,
                    };
                    return new FileLeaseAcquireResult(FileLeaseAcquireOutcome.Acquired, lease, null, null, null);
                }
            }

            return new FileLeaseAcquireResult(FileLeaseAcquireOutcome.Contention, null, null, null, null);
        }
        finally
        {
            guard?.Dispose();
        }
    }

    /// <summary>按 fencing token 幂等释放记录租约；仅当文件当前 token 匹配时删除。失败交给 owner 存活回收。</summary>
    public static bool ReleaseOwned(
        string lockPath,
        string token,
        Func<string, FileLeaseOwnerInfo?> parseOwner,
        int guardAttempts = 120,
        int guardDelayMs = 25,
        bool useGuard = true)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        FileStream? guard = null;
        try
        {
            if (useGuard)
            {
                guard = TryOpenGuard(lockPath + ".guard", guardAttempts, guardDelayMs);
                if (guard is null) return false;
            }
            var raw = AtomicFileStore.ReadTextOrNull(lockPath);
            if (raw is null) return false;
            var owner = parseOwner(raw);
            if (owner is null || !string.Equals(owner.Token, token, StringComparison.Ordinal)) return false;
            return AtomicFileStore.TryDelete(lockPath);
        }
        catch
        {
            return false;
        }
        finally
        {
            guard?.Dispose();
        }
    }

    /// <summary>
    /// 交接租约：用调用方序列化后的新内容原子覆盖记录，并标记本句柄不再负责释放。
    /// 写失败仍视为已交接（锁交由后续 owner 存活回收），与既有语义一致。
    /// </summary>
    public bool TryHandOff(Func<string, string> serializeNext)
    {
        if (_handedOff || _disposed || string.IsNullOrWhiteSpace(LockPath) || _parseOwner is null ||
            serializeNext is null)
            return false;
        var ok = false;
        try
        {
            var next = serializeNext(_content ?? string.Empty);
            ok = AtomicFileStore.TryWriteAtomic(LockPath, next);
            if (ok) _content = next;
        }
        catch
        {
            // 交接写失败：锁文件仍指向当前进程，退出后可按 owner-dead 回收。
        }
        _handedOff = true;
        return ok;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        var held = Interlocked.Exchange(ref _heldStream, null);
        if (held is not null)
        {
            try { held.Dispose(); } catch { /* best-effort lock release */ }
        }
        var gate = Interlocked.Exchange(ref _processGate, null);
        gate?.Release();

        if (_parseOwner is not null && !_handedOff && !string.IsNullOrWhiteSpace(Token))
            ReleaseOwned(LockPath, Token, _parseOwner, _guardAttempts, _guardDelayMs, _useGuard);
    }

    /// <summary>基于 PID + 进程启动时间判断 owner 是否存活；启动时间偏差超过容差视为 PID 复用（已死）。</summary>
    public static bool IsProcessAlive(int pid, string? startedAtUtc, int toleranceSeconds = 120)
    {
        if (pid <= 0) return false;
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!string.IsNullOrWhiteSpace(startedAtUtc))
            {
                try
                {
                    var actual = process.StartTime.ToUniversalTime();
                    var recorded = DateTimeOffset.Parse(startedAtUtc!, CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind).UtcDateTime;
                    if (Math.Abs((actual - recorded).TotalSeconds) > toleranceSeconds) return false;
                }
                catch
                {
                    return true;
                }
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>TTL 过期判定：ttlSeconds &lt;= 0 或缺少更新时间时永不过期。</summary>
    public static bool IsExpired(DateTimeOffset? updatedAtUtc, int ttlSeconds)
        => ttlSeconds > 0 && updatedAtUtc is { } updated &&
           PlatformClock.NowUtc() - updated > TimeSpan.FromSeconds(ttlSeconds);

    public static string? CurrentProcessStartedAtUtc()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            return process.StartTime.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
        }
        catch
        {
            return null;
        }
    }

    private static FileStream? TryOpenGuard(string guardPath, int attempts, int delayMs)
    {
        var directory = Path.GetDirectoryName(guardPath);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory!);
        var maxAttempts = Math.Max(1, attempts);
        for (var i = 0; i < maxAttempts; i++)
        {
            try
            {
                return new FileStream(guardPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                if (i + 1 < maxAttempts)
                    Thread.Sleep(Math.Max(0, delayMs));
            }
        }
        return null;
    }
}
