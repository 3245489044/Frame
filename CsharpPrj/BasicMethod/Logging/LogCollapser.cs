
using System.Collections.Concurrent;

namespace Common.Diagnostics
{
    public class CollapserConfig
    {
        public bool Enabled { get; set; } = true;

        public int Threshold { get; set; } = 3;

        public int FlushTimeoutMs { get; set; } = 5000;

        public int MaxCollapsedLines { get; set; } = 5;

        public string SummaryFormat { get; set; } = "[折叠] {0} (x{1})";
    }

    public static class LogCollapser
    {
        /// <summary>折叠桶上限（有界）：键只来自 msgId 或正文前缀，长跑进程不得单调增长。</summary>
        public const int MaxStates = 512;

        private static readonly ConcurrentDictionary<string, CollapseState> _states = new();
        private static readonly object _flushLock = new();
        private static CollapserConfig _config = new();
        private static System.Threading.Timer? _flushTimer;
        private static int _stateCount;

        private static volatile bool _timerStarted;

        public static CollapserConfig Config
        {
            get => _config;
            set => _config = value ?? new CollapserConfig();
        }

        /// <summary>
        /// 折叠一条已格式化日志。
        /// <paramref name="collapseKey"/> 非空 ⇒ 按该键分桶（显式折叠维度）；为空 ⇒ 沿用"去掉时间前缀后的整段正文"分桶，
        /// 与历史行为逐字一致。键只影响分桶，不影响打印正文。
        /// <para><b>折叠是纯显示层</b>：本类只决定"往控制台打几行"，从不通知上层丢弃；调用方（LogRepository）
        /// 仍在折叠前后逐条 <c>Record</c>，档案里每条实例的正文/参数完整保留。</para>
        /// <para><paramref name="summarySuffix"/>：仅在该桶汇总行追加的说明（如"同模板重复仅示首实例"），
        /// 用于提示汇总行不代表"各实例参数相同"。</para>
        /// </summary>
        public static bool Write(string message, string? collapseKey = null, string? summarySuffix = null)
        {
            if (!_config.Enabled)
            {
                Console.WriteLine(message);
                return true;
            }

            var key = collapseKey ?? NormalizeMessage(message);

            lock (_flushLock)
            {
                if (_states.TryGetValue(key, out var state))
                {
                    var count = state.Increment();

                    if (count < _config.Threshold)
                    {
                        Console.WriteLine(message);
                        return true;
                    }
                    else if (count == _config.Threshold)
                    {
                        // 汇总行内联 suffix（不额外占一行，避免"降噪反而多一行"）。
                        var summary = string.Format(_config.SummaryFormat, state.OriginalMessage, count) + state.SummarySuffix;
                        Console.WriteLine(summary);
                        return true;
                    }
                    else
                    {
                        return false;
                    }
                }
                else
                {
                    // 有界：新键入桶前若已满，先按时代的 Flush 语义汇总并清空（计数落盘，不静默丢）。
                    if (Volatile.Read(ref _stateCount) >= MaxStates)
                    {
                        FlushLocked();
                    }

                    var newState = new CollapseState(message, summarySuffix);
                    _states[key] = newState;
                    Interlocked.Increment(ref _stateCount);
                    Console.WriteLine(message);

                    EnsureTimerStarted();

                    return true;
                }
            }
        }

        public static void Flush()
        {
            lock (_flushLock)
            {
                FlushLocked();
            }
        }

        /// <summary>刷新汇总（调用方须已持 <see cref="_flushLock"/>）。</summary>
        private static void FlushLocked()
        {
            foreach (var kvp in _states)
            {
                var count = kvp.Value.Count;
                if (count > _config.Threshold)
                {
                    var summary = string.Format(_config.SummaryFormat, kvp.Value.OriginalMessage, count) + kvp.Value.SummarySuffix;
                    Console.WriteLine(summary);
                }
            }
            _states.Clear();
            Interlocked.Exchange(ref _stateCount, 0);
        }

        public static void Reset()
        {
            lock (_flushLock)
            {
                _states.Clear();
                Interlocked.Exchange(ref _stateCount, 0);
                _flushTimer?.Dispose();
                _flushTimer = null;
                _timerStarted = false;
            }
        }

        public static int ActiveCount => _states.Count;

        private static string NormalizeMessage(string message)
        {
            var idx = message.LastIndexOf("] ");
            if (idx >= 0 && idx < message.Length - 2)
            {
                return message[(idx + 2)..].Trim();
            }
            return message.Trim();
        }

        private static void EnsureTimerStarted()
        {
            if (_timerStarted) return;

            lock (_flushLock)
            {
                if (_timerStarted) return;
                _timerStarted = true;

                _flushTimer = new System.Threading.Timer(
                    _ => Flush(),
                    null,
                    _config.FlushTimeoutMs,
                    _config.FlushTimeoutMs);

            }
        }

        private class CollapseState
        {
            public string OriginalMessage { get; }

            /// <summary>汇总行尾部说明（可空）：提示该桶是"同模板不同参数"的归并，首实例参数不代表全部。</summary>
            public string SummarySuffix { get; }

            public int Count { get; private set; }

            public CollapseState(string originalMessage, string? summarySuffix = null)
            {
                OriginalMessage = originalMessage;
                SummarySuffix = summarySuffix ?? string.Empty;
                Count = 1;
            }

            public int Increment()
            {
                Count++;
                return Count;
            }
        }
    }
}
