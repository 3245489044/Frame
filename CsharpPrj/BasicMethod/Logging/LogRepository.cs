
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
        private static long _filteredCount;

        /// <summary>累计 <see cref="Write(LogEntry)"/> 调用次数（= 生产侧发射次数）。</summary>
        public static long WriteCalls => Interlocked.Read(ref _writeCalls);

        /// <summary>累计实际入档（<see cref="Record"/>）次数。</summary>
        public static long RecordedCount => Interlocked.Read(ref _recordedCount);

        /// <summary>累计实际做过字符串格式化/拼接的次数（关闭级别应为 0 增长）。</summary>
        public static long FormattedCount => Interlocked.Read(ref _formattedCount);

        /// <summary>
        /// 累计被级别/类别前置判定挡下的发射次数（未格式化、未入档）。
        /// 用于区分「没发生」与「发生了但按策略不打」：该计数 &gt; 0 而控制台无对应行即属后者。
        /// </summary>
        public static long FilteredCount => Interlocked.Read(ref _filteredCount);

        /// <summary>记一次前置过滤（由模板日志发射点在参数构造前调用；只计数，不产生字符串）。</summary>
        public static void NoteFiltered() => Interlocked.Increment(ref _filteredCount);

        /// <summary>清零发射量计数器（每次削减验证运行前调用）。</summary>
        public static void ResetEmissionCounters()
        {
            Interlocked.Exchange(ref _writeCalls, 0);
            Interlocked.Exchange(ref _recordedCount, 0);
            Interlocked.Exchange(ref _formattedCount, 0);
            Interlocked.Exchange(ref _filteredCount, 0);
        }

        /// <summary>
        /// 判据键永不折叠白名单：B1–B14 依赖的键必须恒定按"自身键"落盘，
        /// 任何折叠规则都不得把它们吞成一条（否则判据会退化成不可判定）。
        /// </summary>
        private static readonly HashSet<string> _neverCollapseMsgIds = new(StringComparer.OrdinalIgnoreCase)
        {
            "surface.frame.composed",
            "surface.light.mismatch",
            "SurfaceThemeBinding_bound",
            "surface.light.pump_published",
            // 折叠账本身：它就是「压了多少」的唯一出口；再被折叠会让账目自我吞掉（读到的 suppressed 含它自己）。
            "surface.log.suppressed",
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

        /// <summary>诊断明细级（Debug/Trace）：默认不打印，开启时按 msgId 折叠+计数，避免排障时反被刷屏。</summary>
        private static bool IsHighFrequencyLevel(string? level)
            => string.Equals(level, "DEBUG", StringComparison.OrdinalIgnoreCase)
               || string.Equals(level, "TRACE", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// 汇总行tail说明：仅当折叠键就是 msgId（同模板归并）时追加 —— 提醒"首实例正文 ≠ 全部实例参数"。
        /// 缺省键（msgId + 逐字正文）不合并不同参数，不需要该提示，故返回 null。
        /// </summary>
        private static string? CollapseSummarySuffix(string? collapseKey, string? msgId)
            => msgId is not null && ReferenceEquals(collapseKey, msgId)
                ? "（同模板重复：仅示首实例正文，各实例参数见档案）"
                : null;

        public static void Write(string level, string category, string module, string message, string? msgId = null)
            => Write(level, category, module, message, msgId, null);

        /// <summary>
        /// 带**显式折叠维度**的发射：无 msgId 的系统级行（契约违例等）按稳定标识分桶，
        /// 不再让折叠器从正文尾部截取桶名（F-02）。
        /// </summary>
        /// <param name="collapseKey">稳定可归因的桶键（null ⇒ 按 msgId + 原始正文分桶）。</param>
        public static void Write(string level, string category, string module, string message, string? msgId,
            string? collapseKey)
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
            if (!string.IsNullOrEmpty(collapseKey))
            {
                // 显式折叠维度优先于缺省分桶（Write(LogEntry) 只在未设置时才推导缺省键）。
                entry.Extensions["CollapseKey"] = collapseKey;
            }
            Write(entry);
        }

        public static void Write(LogEntry entry)
        {
            if (!Enabled) return;
            Interlocked.Increment(ref _writeCalls);

            // 事实上下文（唯一 ambient 承载者）：所有日志出口（模板/占位符/直写）都自动继承，
            // 不需要每个 catch 手写 traceId。Extensions 是附加维度，不参与模板渲染。
            var ambient = TraceScope.Current;
            if (ambient is not null)
            {
                // 字典下标 + ??= 会「先读后写」：键不存在时读即抛 KeyNotFoundException。
                // 本处曾在 fact 作用域内首条日志（node 写入链）直接失败；TryAdd = 「缺才补」，等价且不抛。
                if (!string.IsNullOrEmpty(ambient.TraceId))
                    entry.Extensions.TryAdd("TraceId", ambient.TraceId);
                if (!string.IsNullOrEmpty(ambient.RunId))
                    entry.Extensions.TryAdd("RunId", ambient.RunId);
                if (!string.IsNullOrEmpty(ambient.RoundId))
                    entry.Extensions.TryAdd("RoundId", ambient.RoundId);
                if (!string.IsNullOrEmpty(ambient.FactKey))
                    entry.Extensions.TryAdd("FactKey", ambient.FactKey);
                if (!string.IsNullOrEmpty(ambient.Phase))
                    entry.Extensions.TryAdd("Phase", ambient.Phase);
                if (!string.IsNullOrEmpty(ambient.Subject))
                    entry.Extensions.TryAdd("Subject", ambient.Subject);
                if (ambient.CommandIndex is { } commandIndex)
                    entry.Extensions.TryAdd("CommandIndex", commandIndex);
            }

            // 先过滤、后格式化：关闭级别（如 minimum=Info 时的 Debug）在发射点就省掉拼接与字符串副本。
            var printable = LogFilterLoader.ShouldPrint(entry);

            // MsgId 是「模板 ↔ 输出行」的唯一关联键：控制台行必须带上它，否则"日志里看不到"无法区分
            // 「没发生」与「没记录」。灯下黑成本：每行 +「 [msgId]」（约 30 字符），远小于正文本体。
            var msgId = entry.Extensions.TryGetValue("MsgId", out var msgIdValue) ? msgIdValue as string : null;

            var formatted = string.Empty;
            if (printable)
            {
                Interlocked.Increment(ref _formattedCount);
                formatted = msgId is null
                    ? $"[{entry.Timestamp:HH:mm:ss.fff}] [{entry.Level}] [{entry.Module}] {entry.Message}"
                    : $"[{entry.Timestamp:HH:mm:ss.fff}] [{entry.Level}] [{entry.Module}] [{msgId}] {entry.Message}";
                formatted += CorrelationSuffix(entry.Extensions);
            }

            var suppressed = false;
            // 去重只影响「打印/广播」：Console 模式下不可打印条目既不打也不广播，去重键（含完整正文）纯属白付；
            // 非 Console 模式仍会广播未过滤条目，去重口径必须保持原样。
            if (printable || OutputMode != LogOutputMode.Console)
            {
                // 去重键必须覆盖被去重维度（msgId/level/module/message）：仅用正文会让不同事件同文案被误抑制
                // ——「打印几次」就不再等于「发生几次」，折叠计数（xN）也随之失去证明力。
                var dedupKey = $"{msgId}|{entry.Level}|{entry.Module}|{entry.Message}";
                var nowMs = Environment.TickCount64;
                suppressed = _writeDedupCache.TryGet(dedupKey, out var lastMs)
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
            }

            // 折叠账的唯一主键：在打印/折叠之前分配（Record 复用，不二次分配），
            // 这样汇总行的「未展开 S 条」可以按 Seq 在档案里逐条查回，折叠账与档案才满足可复算等式。
            if (entry.SequenceNumber == 0)
            {
                entry.SequenceNumber = Interlocked.Increment(ref _nextSequence);
            }

            // 过滤一次、两处共用：Console 打印与 LogWritten 广播必须同口径（否则终端与控制台内容漂移）。
            // CollapseKey：显式折叠维度（附加字段，不改正文）。无显式键 ⇒ 传 null：LogCollapser 按
            // **msgId + 正文**分桶（不同 msgId 不混桶；计数口径见 LogCollapser.Write 的 XML 注释）。
            var collapseKey = entry.Extensions.TryGetValue("CollapseKey", out var collapseValue)
                ? collapseValue as string
                : null;
            if (collapseKey is null && IsNeverCollapse(msgId, entry.Message))
            {
                // 判据键恒定"自身键"：每条一个独立桶 ⇒ 永不折叠（但仍然逐条入档、逐条广播）。
                collapseKey = "\u0000never-collapse:" + Interlocked.Increment(ref _neverCollapseSequence);
            }
            else if (collapseKey is null && msgId is not null && IsHighFrequencyLevel(entry.Level))
            {
                // Debug/Trace 属诊断明细：按 msgId 分桶（键集 = 词表规模，不随卡数/码数膨胀）。
                // 同一模板在同一周期内重复 ⇒ 首 N 条 + 「(xN)」，计数不丢；Info 及以上保持逐条可区分。
                //
                // ★ 折叠是【纯显示层】：只影响控制台/终端打几行，**档案（Record）逐条完整保留各自参数**。
                //   汇总行展示的是首实例正文，不代表 N 条参数相同（同模板不同卡正是常态），
                //   故汇总行尾附一句"参数差异见档案"，避免被读成"N 张卡值一致"。
                collapseKey = msgId;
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
                    LogCollapser.Write(LogConsolePayload.Format(formatted), collapseKey,
                        CollapseSummarySuffix(collapseKey, msgId), startupDuplicateWarn: !IsHighFrequencyLevel(entry.Level),
                        msgId: msgId, seq: entry.SequenceNumber, module: entry.Module, body: entry.Message);
                    // Console 模式同样广播：GUI 默认即 Console 模式，不广播则进程内订阅者（UI 终端）永收不到日志。
                    LogWritten?.Invoke(entry);
                }

                // Console 只决定「是否打印」，不决定「是否留档」：不入内存队列会让批次日志恒为空（DG-4.1）。
                Record(entry);
                return;
            }

            // 非 Console 模式（Database 等）也要把失败回显到控制台：级别串在入口已 ToUpperInvariant，
            // 此处必须用全称比较，否则 "Error"/"Warning" 永远匹配不上 = 失败被静默吞掉。
            // "WARN" 是同一级别的另一种拼写（LogCore / Wrappers / RawDeviceOutputChannel 等直写短名，
            // LogFilterLoader 也把 WARN 与 WARNING 同判为 3 级）；只认全称会让短名告警在非 Console 模式静默。
            if (entry.Level is "ERROR" or "WARNING" or "WARN" && printable && !suppressed)
            {
                LogCollapser.Write(LogConsolePayload.Format(formatted), collapseKey,
                    CollapseSummarySuffix(collapseKey, msgId), startupDuplicateWarn: !IsHighFrequencyLevel(entry.Level),
                    msgId: msgId, seq: entry.SequenceNumber, module: entry.Module, body: entry.Message);
            }

            Record(entry);

            if (!suppressed)
            {
                LogWritten?.Invoke(entry);
            }
        }

        /// <summary>控制台行尾的关联维度（仅当存在时追加，保持既有前缀结构可解析）。</summary>
        private static string CorrelationSuffix(Dictionary<string, object?> extensions)
        {
            var builder = new System.Text.StringBuilder();
            Append("trace", "TraceId");
            Append("run", "RunId");
            Append("round", "RoundId");
            Append("fact", "FactKey");
            Append("phase", "Phase");
            Append("subject", "Subject");
            Append("cmd", "CommandIndex");
            return builder.ToString();

            void Append(string label, string key)
            {
                if (!extensions.TryGetValue(key, out var value) || value is null) return;
                var text = value.ToString();
                if (string.IsNullOrWhiteSpace(text)) return;
                builder.Append(" | ").Append(label).Append('=').Append(text);
            }
        }

        /// <summary>入队 + 建索引 + 有界裁剪（唯一写入路径；两种输出模式共用）。</summary>

        private static void Record(LogEntry entry)
        {
            Interlocked.Increment(ref _recordedCount);
            // Seq 已在打印前分配（折叠账按它引用压制实例）；此处只在未分配时补，保持单写者（Interlocked 递增）。
            if (entry.SequenceNumber == 0)
            {
                entry.SequenceNumber = Interlocked.Increment(ref _nextSequence);
            }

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
