
using System.Collections.Concurrent;

namespace Common.Diagnostics
{
    public class CollapserConfig
    {
        public bool Enabled { get; set; } = true;

        public int Threshold { get; set; } = 3;

        public int FlushTimeoutMs { get; set; } = 5000;

        public int MaxCollapsedLines { get; set; } = 5;

        /// <summary>
        /// 启动期同一键出现次数超过该值（即 &gt;2）时补一条 WARN：启动期同 id 反复出现是「重复装配/重复预热」
        /// 的症状，不能只当成正常去重静默展示。0 = 关闭该提示。
        /// </summary>
        public int StartupDuplicateWarnThreshold { get; set; } = 2;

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

        /// <summary>
        /// 启动期窗口：默认关闭（仅显式 <see cref="MarkStartupBegin"/> 的宿主开启），期间同键 &gt;2 次补 WARN
        /// （重复装配/预热可见）。默认关闭 ⇒ 其它长驻宿主的重复杂志不会被误标为「启动期」。
        /// </summary>
        private static volatile bool _startupWindowOpen;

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
        /// <para><b>一个桶只产出一条汇总行</b>：桶内前 <c>Threshold-1</c> 条按原量打印，之后静默计数；
        /// 汇总行只在 Flush（计时器/进程退出/桶淘汰）时按<b>最终总数</b>打一次，并显式给出"已单列/未展开"的拆分，
        /// 因此不会再出现同一桶既有 (x3) 又有 (x4) 的两条互相矛盾的汇总。</para>
        /// </summary>
        public static bool Write(string message, string? collapseKey = null, string? summarySuffix = null,
            bool startupDuplicateWarn = true)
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
                        state.MarkPrinted();
                        return true;
                    }

                    // 启动期重复装配症状：同键超过告警阈值时补一条 WARN（每桶仅一次），不再只当正常去重。
                    var warnThreshold = _config.StartupDuplicateWarnThreshold;
                    if (startupDuplicateWarn && _startupWindowOpen && warnThreshold > 0
                        && count == warnThreshold + 1 && !state.Warned)
                    {
                        state.MarkWarned();
                        Console.WriteLine(
                            $"[WARN] [折叠] 启动期同一日志重复 {count} 次（疑似重复装配/重复预热，非正常去重）: {state.OriginalMessage}");
                    }

                    // 达到/超过阈值：实例不再逐条打印，由 Flush 的汇总行给出精确总数。
                    return false;
                }
                else
                {
                    // 有界：新键入桶前若已满，先按 Flush 语义汇总并清空（计数落盘，不静默丢）。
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
        /// <remarks>
        /// 每桶至多一条汇总行，且一定在"桶结束"时打出：读数即最终计数，不存在"先 (x3) 后 (x4)"。
        /// 未被抑制的桶（每条实例都已按原量打印）不再补汇总，清桶不丢任何行；
        /// 被抑制的桶把"已单列/未展开"写进同一条汇总行，不会静默清掉。
        /// </remarks>
        private static void FlushLocked()
        {
            foreach (var kvp in _states)
            {
                var state = kvp.Value;
                var suppressed = state.Count - state.Printed;
                if (suppressed <= 0)
                {
                    continue;
                }

                var summary = string.Format(_config.SummaryFormat, state.OriginalMessage, state.Count)
                              + state.SummarySuffix
                              + $"（已单列 {state.Printed} 条，未展开 {suppressed} 条）";
                Console.WriteLine(summary);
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
                _startupWindowOpen = false;
            }
        }

        /// <summary>启动期开始（宿主进程入口显式调用；默认不开 ⇒ 非该宿主零影响）。幂等。</summary>
        public static void MarkStartupBegin() => _startupWindowOpen = true;

        /// <summary>
        /// 启动期结束（装配完成 / 脚本开始执行 / 窗体首帧就绪）：关闭重复装配告警窗口，并立即汇总启动期折叠桶。
        /// 幂等：重复调用只做一次 Flush。
        /// </summary>
        public static void MarkStartupComplete()
        {
            if (!_startupWindowOpen) return;
            _startupWindowOpen = false;
            Flush();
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

            /// <summary>已按原量打到控制台的条数；<c>Count - Printed</c> = 被折叠抑制、只体现在汇总行里的条数。</summary>
            public int Printed { get; private set; }

            /// <summary>启动期重复装配 WARN 已发过（每桶仅一次）。</summary>
            public bool Warned { get; private set; }

            public CollapseState(string originalMessage, string? summarySuffix = null)
            {
                OriginalMessage = originalMessage;
                SummarySuffix = summarySuffix ?? string.Empty;
                Count = 1;
                Printed = 1;
            }

            public void MarkPrinted()
            {
                Printed++;
            }

            public void MarkWarned() => Warned = true;

            public int Increment()
            {
                Count++;
                return Count;
            }
        }
    }
}
