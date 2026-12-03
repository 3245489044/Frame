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

    private static readonly object Gate = new();

    private static bool _started;
    private static LogSink? _sink;
    private static TextWriter? _originalOut;
    private static TextWriter? _originalError;
    private static string? _runJsonPath;
    private static DateTime _startedUtc;

    /// <summary>本次运行的控制台日志路径；未装配为 null（禁伪造）。</summary>
    public static string? ConsoleLogPath { get; private set; }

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
                var dir = Path.Combine(dataRoot!, "Logs", "runs", runId);
                Directory.CreateDirectory(dir);
                ConsoleLogPath = Path.Combine(dir, "console.log");
                _runJsonPath = Path.Combine(dir, "run.json");

                _sink = new LogSink(ConsoleLogPath, MaxPendingChunks);
                _originalOut = Console.Out;
                _originalError = Console.Error;
                Console.SetOut(new TeeWriter(_originalOut, _sink));
                Console.SetError(new TeeWriter(_originalError, _sink));

                _started = true;
                RunDirectory = dir;
                WriteRun("running");
                AppDomain.CurrentDomain.ProcessExit += static (_, _) => Stop();
            }
            catch (Exception ex)
            {
                Degrade("capture-start-failed", ex);
            }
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

            try { _sink?.Dispose(); } catch { }
            _sink = null;

            WriteRun("closed");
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

    /// <summary>tee：先写原 writer（控制台行为不变），再入有界队列（不阻塞调用线程）。</summary>
    private sealed class TeeWriter : TextWriter
    {
        private readonly TextWriter _inner;
        private readonly LogSink _sink;

        public TeeWriter(TextWriter inner, LogSink sink)
        {
            _inner = inner;
            _sink = sink;
        }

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

    /// <summary>有界异步落盘（唯一文件写者；批 flush；丢弃计数可见）。</summary>
    private sealed class LogSink : IDisposable
    {
        private readonly Queue<string> _pending = new();
        private readonly object _gate = new();
        private readonly ManualResetEventSlim _signal = new(false);
        private readonly Thread _thread;
        private readonly string _path;
        private readonly int _capacity;

        private StreamWriter? _writer;
        private long _dropped;
        private long _unreportedDropped;
        private bool _disposed;

        public LogSink(string path, int capacity)
        {
            _path = path;
            _capacity = capacity;
            _thread = new Thread(Loop) { IsBackground = true, Name = "LogCapture.Writer" };
            _thread.Start();
        }

        public void Enqueue(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            lock (_gate)
            {
                if (_disposed) return;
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
            Close();
            _signal.Dispose();
        }
    }
}
