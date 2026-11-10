
using System.Collections.Concurrent;
using Modules.Compute.Formula;

namespace Common.Diagnostics
{

    public enum LogOutputMode
    {
        Database = 0,

        Console = 1
    }

    public static class LogRepository
    {
        public static int MaxEntries { get; set; } = 10000;

        public static bool Enabled { get; set; } = true;

        public static LogOutputMode OutputMode { get; set; } = LogOutputMode.Console;

        public static event Action<LogEntry>? LogWritten;

        private static readonly ConcurrentQueue<LogEntry> _logs = new();

        private static readonly ConcurrentDictionary<LogCategory, List<LogEntry>> _categoryIndex = new();

        private static readonly ConcurrentDictionary<string, List<LogEntry>> _levelIndex = new();

        private static readonly ConcurrentDictionary<string, List<LogEntry>> _moduleIndex = new();

        private static readonly object _trimLock = new();

        private static long _nextSequence = 0;

        /// <summary>去重窗口容量（有界；长跑进程不得单调增长）。</summary>
        public const int DedupCapacity = 4096;

        /// <summary>去重窗口条目数（诊断用）。</summary>
        public static int DedupCacheCount => _writeDedupCache.Count;

        private static readonly BoundedCache<string, long> _writeDedupCache = new(DedupCapacity);

        // ---- 发射量计数器（削减验收口径）----
        // 日志本身不能当"日志变少了"的证据，故用进程内计数：Write 调用次数 / 实际 Record 次数 / 实际格式化次数。
        private static long _writeCalls;
        private static long _recordedCount;
        private static long _formattedCount;

        /// <summary>累计 <see cref="Write(LogEntry)"/> 调用次数（= 生产侧发射次数）。</summary>
        public static long WriteCalls => Interlocked.Read(ref _writeCalls);

        /// <summary>累计实际入档（<see cref="Record"/>）次数。</summary>
        public static long RecordedCount => Interlocked.Read(ref _recordedCount);

        /// <summary>累计实际做过字符串格式化/拼接的次数（关闭级别应为 0 增长）。</summary>
        public static long FormattedCount => Interlocked.Read(ref _formattedCount);

        /// <summary>清零发射量计数器（每次削减验证运行前调用）。</summary>
        public static void ResetEmissionCounters()
        {
            Interlocked.Exchange(ref _writeCalls, 0);
            Interlocked.Exchange(ref _recordedCount, 0);
            Interlocked.Exchange(ref _formattedCount, 0);
        }

        /// <summary>
        /// 判据键永不折叠白名单：B1–B14 依赖的键必须恒定按"自身键"落盘，
        /// 任何折叠规则都不得把它们吞成一条（否则判据会退化成不可判定）。
        /// </summary>
        private static readonly HashSet<string> _neverCollapseMsgIds = new(StringComparer.OrdinalIgnoreCase)
        {
            "surface.frame.composed",
            "surface.light.mismatch",
            "SurfaceThemeBinding_theme_pushed",
            "SurfaceThemeBinding_glass_injected",
            "SurfaceThemeBinding_bound",
            "surface.light.pump_published",
        };

        /// <summary>无 msgId 的判据行按正文标记兜底保护（引擎启动阶段标记）。</summary>
        private static readonly string[] _neverCollapseMarkers = { "stage=present", "stage=first-frame", "Engine_Start" };

        private static long _neverCollapseSequence;

        private static bool IsNeverCollapse(string? msgId, string message)
        {
            if (!string.IsNullOrEmpty(msgId) && _neverCollapseMsgIds.Contains(msgId)) return true;
            foreach (var marker in _neverCollapseMarkers)
            {
                if (message.Contains(marker, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        public static void Write(string level, string category, string module, string message, string? msgId = null)
        {
            LogCategory parsedCategory;
            if (!Enum.TryParse<LogCategory>(category, ignoreCase: true, out parsedCategory))
            {
                if (LoggingSetup.ResolveEnumName != null)
                {
                    parsedCategory = LoggingSetup.ResolveEnumName(category);
                }
                else
                {
                    parsedCategory = LogCategory.System;
                }
            }

            // 条目创建经工厂端口（默认 DefaultEntryFactory；批次打标适配器由上层注入，DG-4.1 单源）。
            var entry = LoggingSetup.EntryFactory.CreateEntry(
                (level?.ToUpperInvariant()) ?? "INFO", parsedCategory, module, message,
                exception: null, callerFile: null, callerLine: 0, callerMember: null);
            entry.CategoryString = category;
            if (!string.IsNullOrEmpty(msgId))
            {
                // 只作折叠/判据识别的附加维度，不参与正文渲染。
                entry.Extensions["MsgId"] = msgId;
            }
            Write(entry);
        }

        public static void Write(LogEntry entry)
        {
            if (!Enabled) return;
            Interlocked.Increment(ref _writeCalls);

            // 先过滤、后格式化：关闭级别（如 minimum=Info 时的 Debug）在发射点就省掉拼接与字符串副本。
            var printable = LogFilterLoader.ShouldPrint(entry);

            var formatted = string.Empty;
            if (printable)
            {
                Interlocked.Increment(ref _formattedCount);
                formatted = $"[{entry.Timestamp:HH:mm:ss.fff}] [{entry.Level}] [{entry.Module}] {entry.Message}";
            }

            // 去重键必须覆盖被去重维度（level/module/message）：仅用正文会让不同模块同文案被误抑制。
            var dedupKey = $"{entry.Level}|{entry.Module}|{entry.Message}";
            var nowMs = Environment.TickCount64;
            var suppressed = _writeDedupCache.TryGet(dedupKey, out var lastMs)
                             && (nowMs - lastMs) < 100;

            // E-01：去重只抑制「打印/广播」，不抑制留档（重复本身必须可审计）。
            if (suppressed)
            {
                entry.Extensions["SuppressedDuplicate"] = true;
            }
            else
            {
                _writeDedupCache.Set(dedupKey, nowMs);
            }

            // 过滤一次、两处共用：Console 打印与 LogWritten 广播必须同口径（否则终端与控制台内容漂移）。
            // CollapseKey：显式折叠维度（附加字段，不改正文）。无显式键 ⇒ 传 null ⇒ LogCollapser 走历史正文分桶。
            var msgId = entry.Extensions.TryGetValue("MsgId", out var msgIdValue) ? msgIdValue as string : null;
            var collapseKey = entry.Extensions.TryGetValue("CollapseKey", out var collapseValue)
                ? collapseValue as string
                : null;
            if (collapseKey is null && IsNeverCollapse(msgId, entry.Message))
            {
                // 判据键恒定"自身键"：每条一个独立桶 ⇒ 永不折叠（但仍然逐条入档、逐条广播）。
                collapseKey = "\u0000never-collapse:" + Interlocked.Increment(ref _neverCollapseSequence);
            }

            if (collapseKey is not null)
            {
                // Console 折叠与留档同源：入档条目也带同一个键，归档可复现折叠结果。
                entry.Extensions["CollapseKey"] = collapseKey;
            }

            if (OutputMode == LogOutputMode.Console)
            {
                if (printable && !suppressed)
                {
                    LogCollapser.Write(LogConsolePayload.Format(formatted), collapseKey);
                    // Console 模式同样广播：GUI 默认即 Console 模式，不广播则进程内订阅者（UI 终端）永收不到日志。
                    LogWritten?.Invoke(entry);
                }

                // Console 只决定「是否打印」，不决定「是否留档」：不入内存队列会让批次日志恒为空（DG-4.1）。
                Record(entry);
                return;
            }

            if (entry.Level is "Error" or "Warning" && printable && !suppressed)
            {
                LogCollapser.Write(LogConsolePayload.Format(formatted), collapseKey);
            }

            Record(entry);

            if (!suppressed)
            {
                LogWritten?.Invoke(entry);
            }
        }

        /// <summary>入队 + 建索引 + 有界裁剪（唯一写入路径；两种输出模式共用）。</summary>
        private static void Record(LogEntry entry)
        {
            Interlocked.Increment(ref _recordedCount);
            entry.SequenceNumber = Interlocked.Increment(ref _nextSequence);

            _logs.Enqueue(entry);

            AddToIndex(_categoryIndex, entry.Category, entry);

            AddToIndex(_levelIndex, entry.Level, entry);

            if (!string.IsNullOrEmpty(entry.Module))
            {
                AddToIndex(_moduleIndex, entry.Module, entry);
            }

            if (_logs.Count > MaxEntries)
            {
                TrimExcess();
            }
        }

        public static IEnumerable<LogEntry> GetByCategory(LogCategory category)
        {
            return _categoryIndex
                .Where(kvp => category.HasFlag(kvp.Key))
                .SelectMany(kvp => kvp.Value)
                .OrderBy(e => e.Timestamp);
        }

        public static IEnumerable<LogEntry> GetByLevel(string level)
        {
            return _levelIndex.TryGetValue(level, out var list)
                ? list.OrderBy(e => e.Timestamp)
                : Enumerable.Empty<LogEntry>();
        }

        public static IEnumerable<LogEntry> GetByModule(string module)
        {
            return _moduleIndex.TryGetValue(module, out var list)
                ? list.OrderBy(e => e.Timestamp)
                : Enumerable.Empty<LogEntry>();
        }

        /// <summary>
        /// 仓库查询（唯一筛选轴声明）：<paramref name="category"/> 按枚举判定（<see cref="LogCategory"/>）；
        /// <see cref="LogEntry.CategoryString"/> 仅用于展示与打印过滤（<c>LogFilterLoader</c>），不参与本查询。
        /// </summary>
        public static IEnumerable<LogEntry> Query(LogCategory? category = null, string? level = null, string? module = null)
        {
            IEnumerable<LogEntry> result = _logs;

            if (category.HasValue && category.Value != LogCategory.None)
            {
                result = result.Where(e => category.Value.HasFlag(e.Category));
            }

            if (!string.IsNullOrEmpty(level))
            {
                result = result.Where(e => e.Level == level);
            }

            if (!string.IsNullOrEmpty(module))
            {
                result = result.Where(e => e.Module == module);
            }

            return result.OrderBy(e => e.Timestamp);
        }

        public static IEnumerable<LogEntry> Query(Func<LogEntry, bool> predicate)
        {
            return _logs.Where(predicate).OrderBy(e => e.Timestamp);
        }

        public static IEnumerable<LogEntry> GetAll()
        {
            return _logs.OrderBy(e => e.Timestamp);
        }

        public static IEnumerable<LogEntry> GetNewerThan(long sequenceNumber)
        {
            return _logs.Where(e => e.SequenceNumber > sequenceNumber)
                        .OrderBy(e => e.SequenceNumber);
        }

        public static long GetMaxSequence()
        {
            return Interlocked.Read(ref _nextSequence);
        }

        public static int Count => _logs.Count;

        public static void Reset()
        {
            LogCollapser.Flush();
            _logs.Clear();
            _categoryIndex.Clear();
            _levelIndex.Clear();
            _moduleIndex.Clear();
            _writeDedupCache.Clear();
            Interlocked.Exchange(ref _nextSequence, 0);
        }

        private static void AddToIndex<T>(ConcurrentDictionary<T, List<LogEntry>> index, T key, LogEntry entry) where T : notnull
        {
            index.AddOrUpdate(
                key,
                _ => new List<LogEntry> { entry },
                (_, list) =>
                {
                    lock (list)
                    {
                        list.Add(entry);
                    }
                    return list;
                });
        }

        private static void TrimExcess()
        {
            lock (_trimLock)
            {
                var removeCount = Math.Max(1, MaxEntries / 10);
                for (int i = 0; i < removeCount; i++)
                {
                    _logs.TryDequeue(out _);
                }
                RebuildIndex();
            }
        }

        private static void RebuildIndex()
        {
            _categoryIndex.Clear();
            _levelIndex.Clear();
            _moduleIndex.Clear();

            foreach (var entry in _logs)
            {
                AddToIndex(_categoryIndex, entry.Category, entry);
                AddToIndex(_levelIndex, entry.Level, entry);
                if (!string.IsNullOrEmpty(entry.Module))
                {
                    AddToIndex(_moduleIndex, entry.Module, entry);
                }
            }
        }
    }
}
