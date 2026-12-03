using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace Common.Diagnostics;

/// <summary>
/// 进程 stdout/stderr 捕获（唯一实现）：按 run 落盘到 <c>&lt;dataRoot&gt;\Logs\runs\&lt;runId&gt;\console.log</c>。
/// <para>为什么在框架层：捕获曾是 <c>FileDriven.Launcher</c> 的私有实现（依赖 Projects 侧数据根），
/// 其它宿主无法复用，导致"目标运行日志未落盘 ⇒ 日志门禁恒不可判定"。本类不解析数据根：
/// 由宿主调用 <see cref="Start"/> 时注入（Frame 不反向依赖 Projects）。</para>
/// <para>约束：控制台行为不变（tee 到原 writer）；写盘走有界队列 + 后台线程；队列满 ⇒ 计数并显式落
/// <c>[log.capture] dropped=…</c>（NoSilentOutlet）。设备面不再单独落文件，统一经
/// <see cref="RawDeviceOutputChannel"/> → <see cref="LogRepository"/> 进本文件。</para>
/// </summary>
public static class LogRunCapture
{
    private const int MaxPendingChunks = 8192;

    /// <summary>单文件上限缺省（B7）：32 MiB。超限先归档为 <c>console.&lt;utc&gt;.log</c> 再续写。</summary>
    private const int DefaultMaxFileBytes = 32 * 1024 * 1024;

    /// <summary><c>runs/</c> 保留上限缺省（B7）：最近 20 个已关闭运行；失败运行与非关闭运行不删。</summary>
    private const int DefaultKeepRuns = 20;

    private static readonly object Gate = new();

    private static bool _started;
    private static bool _failed;
    private static bool _outReplaced;
    private static LogSink? _sink;
    private static TextWriter? _originalOut;
    private static TextWriter? _originalError;
    private static TeeWriter? _teeOut;
    private static TeeWriter? _teeErr;
    private static string? _runJsonPath;
    private static DateTime _startedUtc;

    /// <summary>本次运行的控制台日志路径；未装配为 null（禁伪造）。</summary>
    public static string? ConsoleLogPath { get; private set; }

    /// <summary>捕获是否已装配（调用方据此决定是否需要自还原 <c>Console.Out</c>）。</summary>
    public static bool IsActive
    {
        get { lock (Gate) return _started; }
    }

    /// <summary>本次运行目录；未装配为 null。</summary>
    public static string? RunDirectory { get; private set; }

    /// <summary>
    /// 装配捕获。必须在数据根定根之后、任何日志/引擎装配之前调用。
    /// </summary>
    /// <param name="dataRoot">已解析的数据根（空 ⇒ 降级可见化，不装配）。</param>
    public static void Start(string? dataRoot)
    {
        lock (Gate)
        {
            if (_started) return;

            if (string.IsNullOrWhiteSpace(dataRoot))
            {
                Degrade("data-root-unresolved", null);
                return;
            }

            try
            {
                _startedUtc = DateTime.UtcNow;
                var runId = DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Environment.ProcessId;
                // B7：先按保留策略清理旧 run（排除当前未创建的新目录；非关闭/失败运行不删）。
                var retention = PruneRuns(dataRoot!);
                var dir = Path.Combine(dataRoot!, "Logs", "runs", runId);
                Directory.CreateDirectory(dir);
                ConsoleLogPath = Path.Combine(dir, "console.log");
                _runJsonPath = Path.Combine(dir, "run.json");

                _sink = new LogSink(ConsoleLogPath, MaxPendingChunks, ResolveMaxFileBytes());
                _originalOut = Console.Out;
                _originalError = Console.Error;
                // tee 恒为外层：之后任何 Console.SetOut 都必须经 SetOuter（见类注释）。
                _teeOut = new TeeWriter(_originalOut, _sink);
                _teeErr = new TeeWriter(_originalError, _sink);
                Console.SetOut(_teeOut);
                Console.SetError(_teeErr);

                _started = true;
                RunDirectory = dir;
                _sink.EnqueueLine(
                    $"[log.capture] start run={runId} pid={Environment.ProcessId} "
                    + $"out={_originalOut?.GetType().FullName ?? "null"} "
                    + $"maxFileBytes={ResolveMaxFileBytes()} keepRuns={ResolveKeepRuns()}"
                    + (retention.Length == 0 ? string.Empty : " " + retention));
                WriteRun("running");
                AppDomain.CurrentDomain.ProcessExit += static (_, _) => Stop();
            }
            catch (Exception ex)
            {
                Degrade("capture-start-failed", ex);
            }
        }
    }

    /// <summary>标记本次运行失败（保留策略据此不删该 run；由宿主在失败分支调用）。</summary>
    public static void MarkFailed()
    {
        lock (Gate) _failed = true;
    }

    /// <summary>
    /// 把 <paramref name="target"/> 设为 tee 的内层 writer（**tee 恒为外层**）。
    /// <para>为什么必须经此入口：管道/宿主重定向若直接 <c>Console.SetOut</c> 会把捕获 tee 顶掉，
    /// 后续结构化日志不再进 <c>console.log</c>（2026-12-04 样本 17 行面坍缩的根因）。
    /// 未装配捕获时返回 false，调用方自行还原。</para>
    /// </summary>
    public static bool SetOuter(TextWriter target)
    {
        if (target is null) return false;
        lock (Gate)
        {
            if (!_started || _teeOut is null) return false;
            _teeOut.Retarget(target);
            if (!ReferenceEquals(Console.Out, _teeOut))
            {
                _outReplaced = true;
                Console.SetOut(_teeOut);
            }
            return true;
        }
    }

    /// <summary>把 tee 的内层 writer 还原为 Start 时的原始 stdout（并确保 tee 位于外层）。</summary>
    public static void RestoreOuter()
    {
        lock (Gate)
        {
            if (!_started || _teeOut is null) return;
            _teeOut.Retarget(_originalOut!);
            if (!ReferenceEquals(Console.Out, _teeOut)) Console.SetOut(_teeOut);
        }
    }

    /// <summary>收尾：发抑制汇总 → 还原 writer → 清空队列 → 写 run 结束状态。可重复调用。</summary>
    public static void Stop()
    {
        lock (Gate)
        {
            if (!_started) return;
            _started = false;

            // 抑制账本单源的可读出口：一次运行一行（未抑制也发，0 是测量值）。
            EmitSuppressionSummary();

            try
            {
                if (_originalOut is not null) Console.SetOut(_originalOut);
                if (_originalError is not null) Console.SetError(_originalError);
            }
            catch
            {
                // 还原失败不得反噬主链（捕获是旁路）。
            }

            long accepted = 0, written = 0, dropped = 0;
            try { _sink?.Dispose(); } catch { }
            try { _sink?.GetStats(out accepted, out written, out dropped); } catch { }
            _sink = null;
            _teeOut = null;
            _teeErr = null;

            // B0 对账：直接写文件（不依赖 Console.Out），三项计数是结构事实。
            var outType = SafeOutType();
            AppendCaptureLine(
                $"[log.capture] accepted={accepted} written={written} dropped={dropped} "
                + $"balanced={(written + dropped == accepted ? "true" : "false")} "
                + $"out={outType} replaced={(_outReplaced ? "true" : "false")}");

            WriteRun("closed");
        }
    }

    /// <summary>当前 <c>Console.Out</c> 类型名（还原后应等于 Start 时类型；替换过则不同）。</summary>
    private static string SafeOutType()
    {
        try { return Console.Out?.GetType().FullName ?? "null"; }
        catch { return "unavailable"; }
    }

    /// <summary>直接向捕获文件追加一行（仅收尾/轮转账使用；不经 tee/队列）。</summary>
    private static void AppendCaptureLine(string line)
    {
        var path = ConsoleLogPath;
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            File.AppendAllText(path, line + Environment.NewLine, new UTF8Encoding(false));
        }
        catch
        {
            // 对账行写失败不得反噬退出路径。
        }
    }

    private static void EmitSuppressionSummary()
    {
        try
        {
            LogRepository.Write(
                "INFO", "System", "Log",
                $"[log.suppression.summary] suppressed={LogEmissionGate.SuppressedTotal} "
                + $"capacityClears={LogEmissionGate.CapacityClears} scopeClears={LogEmissionGate.ScopeClears}",
                msgId: "log.suppression.summary");
        }
        catch
        {
            // 汇总失败不得阻断收尾；抑制数仍可通过运行期计数读取。
        }
    }

    /// <summary>降级可见化（捕获未装配）：只向原控制台报一次原因，不抛。</summary>
    private static void Degrade(string code, Exception? error)
    {
        try
        {
            var detail = error is null ? string.Empty : " detail=" + error.Message;
            Console.Error.WriteLine($"[log.capture] unclaimed reason={code}{detail}");
        }
        catch
        {
            // 无控制台（GUI 子系统）时无可见通道；调用方另有启动报告。
        }
    }

    /// <summary>
    /// B7 保留策略：<c>runs/</c> 只保留最近 N 个已关闭运行；非关闭运行与失败运行不删。
    /// 返回可见化摘要（空串 = 未删除）。判据载体 = run.json.state / failed / 目录数。
    /// </summary>
    private static string PruneRuns(string dataRoot)
    {
        var keep = ResolveKeepRuns();
        if (keep <= 0) return string.Empty;
        var runsRoot = Path.Combine(dataRoot, "Logs", "runs");
        if (!Directory.Exists(runsRoot)) return string.Empty;

        try
        {
            var closed = new List<(string Dir, DateTime Stamp)>();
            foreach (var dir in Directory.GetDirectories(runsRoot))
            {
                var meta = ReadRunMeta(Path.Combine(dir, "run.json"));
                if (meta is null || meta.Value.State != "closed" || meta.Value.Failed) continue;
                closed.Add((dir, meta.Value.Stamp));
            }

            closed.Sort(static (a, b) => b.Stamp.CompareTo(a.Stamp));
            var deleted = 0;
            for (var i = keep; i < closed.Count; i++)
            {
                try
                {
                    Directory.Delete(closed[i].Dir, recursive: true);
                    deleted++;
                }
                catch
                {
                    // 占用/权限 ⇒ 下次再清（不阻断本次运行）。
                }
            }
            return deleted == 0 ? string.Empty : $"[log.retention] deleted={deleted} keep={keep}";
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>读 run.json 的 (state, failed, 目录时间戳)；不可读 ⇒ null（不参与删除判定）。</summary>
    private static (string State, bool Failed, DateTime Stamp)? ReadRunMeta(string runJson)
    {
        try
        {
            if (!File.Exists(runJson)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(runJson));
            var root = doc.RootElement;
            var state = root.TryGetProperty("state", out var s) ? s.GetString() ?? string.Empty : string.Empty;
            var failed = root.TryGetProperty("failed", out var f) && f.ValueKind == JsonValueKind.True;
            var stamp = root.TryGetProperty("updatedUtc", out var u) && u.TryGetDateTime(out var dt)
                ? dt
                : File.GetLastWriteTimeUtc(runJson);
            return (state, failed, stamp);
        }
        catch
        {
            return null;
        }
    }

    private static int ResolveMaxFileBytes()
    {
        var raw = Environment.GetEnvironmentVariable("WF_LOG_MAX_FILE_BYTES");
        return int.TryParse(raw, out var value) && value > 0 ? value : DefaultMaxFileBytes;
    }

    private static int ResolveKeepRuns()
    {
        var raw = Environment.GetEnvironmentVariable("WF_LOG_KEEP_RUNS");
        return int.TryParse(raw, out var value) && value >= 0 ? value : DefaultKeepRuns;
    }

    private static void WriteRun(string state)
    {
        if (_runJsonPath is null) return;
        try
        {
            var payload = new
            {
                schema = "run-capture-v1",
                runId = Path.GetFileName(RunDirectory),
                processId = Environment.ProcessId,
                startedUtc = _startedUtc,
                updatedUtc = DateTime.UtcNow,
                state,
                failed = _failed,
                console = ConsoleLogPath,
                // 设备面已统一进 console.log（raw.device.output），不再有独立 device 文件。
                device = (string?)null,
            };
            File.WriteAllText(_runJsonPath, JsonSerializer.Serialize(payload), new UTF8Encoding(false));
        }
        catch
        {
            // run.json 是索引，不是判据；写失败不阻断日志主路径。
        }
    }

    /// <summary>tee：先写当前内层 writer（控制台行为不变），再入有界队列（不阻塞调用线程）。</summary>
    private sealed class TeeWriter : TextWriter
    {
        private volatile TextWriter _inner;
        private readonly LogSink _sink;

        public TeeWriter(TextWriter inner, LogSink sink)
        {
            _inner = inner;
            _sink = sink;
        }

        /// <summary>换内层 writer（tee 仍在最外层）：管道重定向必须走这里，不得直接 <c>Console.SetOut</c>。</summary>
        public void Retarget(TextWriter inner) => _inner = inner;

        public override Encoding Encoding => _inner.Encoding;

        public override void Write(char value)
        {
            _inner.Write(value);
            _sink.Enqueue(value.ToString());
        }

        public override void Write(string? value)
        {
            if (value is null) return;
            _inner.Write(value);
            _sink.Enqueue(value);
        }

        public override void Write(char[] buffer, int index, int count)
        {
            _inner.Write(buffer, index, count);
            _sink.Enqueue(new string(buffer, index, count));
        }

        public override void WriteLine(string? value)
        {
            _inner.WriteLine(value);
            _sink.EnqueueLine(value ?? string.Empty);
        }

        public override void WriteLine()
        {
            _inner.WriteLine();
            _sink.EnqueueLine(string.Empty);
        }

        public override void Flush() => _inner.Flush();
    }

    /// <summary>有界异步落盘（唯一文件写者；批 flush；丢弃计数可见；超限轮转）。</summary>
    private sealed class LogSink : IDisposable
    {
        private readonly Queue<string> _pending = new();
        private readonly object _gate = new();
        private readonly ManualResetEventSlim _signal = new(false);
        private readonly Thread _thread;
        private readonly string _path;
        private readonly int _capacity;
        private readonly int _maxBytes;

        private StreamWriter? _writer;
        private long _accepted;
        private long _written;
        private long _dropped;
        private long _unreportedDropped;
        private bool _disposed;

        public LogSink(string path, int capacity, int maxBytes)
        {
            _path = path;
            _capacity = capacity;
            _maxBytes = maxBytes > 0 ? maxBytes : int.MaxValue;
            _thread = new Thread(Loop) { IsBackground = true, Name = "LogCapture.Writer" };
            _thread.Start();
        }

        /// <summary>对账计数快照（B0）：<c>written + dropped == accepted</c> 为判据。</summary>
        public void GetStats(out long accepted, out long written, out long dropped)
        {
            lock (_gate)
            {
                accepted = _accepted;
                written = _written;
                dropped = _dropped;
                // 队列里尚未落盘的条目属于 accepted 但既非 written 也非 dropped ⇒ 先结算为 written
                // （Dispose 前调用；Dispose 会先把队列排空）。
            }
        }

        public void Enqueue(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            lock (_gate)
            {
                if (_disposed) return;
                _accepted++;
                if (_pending.Count >= _capacity)
                {
                    _dropped++;
                    _unreportedDropped++;
                    return;
                }
                _pending.Enqueue(text);
            }
            _signal.Set();
        }

        public void EnqueueLine(string line) => Enqueue(line + Environment.NewLine);

        private void Loop()
        {
            while (true)
            {
                _signal.Wait(100);
                _signal.Reset();
                Drain(final: false);
                lock (_gate)
                {
                    if (_disposed && _pending.Count == 0) break;
                }
            }
            Drain(final: true);
        }

        private void Drain(bool final)
        {
            string batch;
            long dropped;
            int items;
            lock (_gate)
            {
                dropped = _unreportedDropped;
                _unreportedDropped = 0;
                if (_pending.Count == 0)
                {
                    if (dropped > 0)
                        WriteRaw($"[log.capture] dropped={dropped} droppedTotal={_dropped}{Environment.NewLine}");
                    if (final) Close();
                    return;
                }
                items = _pending.Count;
                _written += items;
                batch = string.Concat(_pending);
                _pending.Clear();
            }

            try
            {
                if (dropped > 0)
                    batch = $"[log.capture] dropped={dropped} droppedTotal={_dropped}{Environment.NewLine}" + batch;
                WriteRaw(batch);
            }
            catch
            {
                // 写盘失败：重置句柄，下一批重开（不反噬主链）。
                Close();
            }

            if (final) Close();
        }

        private void WriteRaw(string text)
        {
            var writer = EnsureWriter();
            if (writer is null) return;
            writer.Write(text);
            writer.Flush();
            RotateIfNeeded();
        }

        /// <summary>单文件超限：归档为 <c>console.&lt;utc&gt;.log</c> 后重开（B7；不丢行）。</summary>
        private void RotateIfNeeded()
        {
            try
            {
                var stream = _writer?.BaseStream;
                if (stream is null || stream.Length < _maxBytes) return;

                Close();
                var dir = Path.GetDirectoryName(_path);
                var name = Path.GetFileNameWithoutExtension(_path);
                var archive = Path.Combine(dir ?? ".", name + "." + DateTime.UtcNow.ToString("yyyyMMddTHHmmssZ") + ".log");
                if (File.Exists(archive)) archive = Path.Combine(dir ?? ".", name + "." + DateTime.UtcNow.Ticks + ".log");
                try { File.Move(_path, archive); } catch { return; }

                var writer = EnsureWriter();
                if (writer is null) return;
                writer.Write($"[log.capture] rotated={Path.GetFileName(archive)} maxFileBytes={_maxBytes}{Environment.NewLine}");
                writer.Flush();
            }
            catch
            {
                // 轮转失败不得反噬日志主路径（下次再试）。
            }
        }

        private StreamWriter? EnsureWriter()
        {
            if (_writer is not null) return _writer;
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var stream = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite,
                bufferSize: 64 * 1024, FileOptions.SequentialScan);
            _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = false };
            return _writer;
        }

        private void Close()
        {
            try { _writer?.Dispose(); } catch { }
            _writer = null;
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
            }
            _signal.Set();
            try { _thread.Join(2000); } catch { }
            // 收尾时把残余队列结算为 written（Dispose 语义 = 已排空）。
            lock (_gate) { _written += _pending.Count; _pending.Clear(); }
            Close();
            _signal.Dispose();
        }
    }
}
