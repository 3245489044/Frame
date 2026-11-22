
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace Common.Diagnostics
{
    public class CollapserConfig
    {
        public bool Enabled { get; set; } = true;

        public int Threshold { get; set; } = 3;

        public int FlushTimeoutMs { get; set; } = 5000;

        public int MaxCollapsedLines { get; set; } = 5;

        /// <summary>
        /// 启动期同键重复的 WARN 开关（**只在 Flush 打一次**，数字取最终计数；&gt;0 即开启）。
        /// 只陈述「同键打印 N 次」这一可复算事实，不据此断言「重复装配/重复预热」（键 = msgId + 正文）。
        /// 字段保留原名兼容既有配置；判定不再按该值做比较（触发下限由 <see cref="Threshold"/> 决定）。
        /// </summary>
        public int StartupDuplicateWarnThreshold { get; set; } = 2;

        public string SummaryFormat { get; set; } = "[折叠] {0} (x{1})";
    }

    public static class LogCollapser
    {
        /// <summary>折叠桶上限（有界）：键只来自显式维度 / msgId / 模块名 + 原始正文，长跑进程不得单调增长。</summary>
        public const int MaxStates = 512;

        private static readonly ConcurrentDictionary<string, CollapseState> _states = new();
        private static readonly object _flushLock = new();
        private static CollapserConfig _config = new();
        private static System.Threading.Timer? _flushTimer;
        private static int _stateCount;

        private static volatile bool _timerStarted;

        /// <summary>
        /// 启动期窗口：默认关闭（仅显式 <see cref="MarkStartupBegin"/> 的宿主开启），期间同键 &gt;2 次补 WARN
        /// （只陈述同键打印次数；同键 ≠ 重复装配）。默认关闭 ⇒ 其它长驻宿主的重复杂志不会被误标为「启动期」。
        /// </summary>
        private static volatile bool _startupWindowOpen;

        public static CollapserConfig Config
        {
            get => _config;
            set => _config = value ?? new CollapserConfig();
        }

        /// <summary>
        /// 折叠一条已格式化日志。
        /// <paramref name="collapseKey"/> 非空 ⇒ 按该键分桶（显式折叠维度）；为空 ⇒ 按 <c>msgId + 原始正文</c> 分桶，
        /// msgId 为空时退回 <c>module + 原始正文</c>。键只影响分桶，不影响打印正文。
        /// <para><b>桶键不得从格式化行尾部截取</b>：正文自带的调用点尾（<c>[程序集] in 文件:行</c>）会让同一调用点的
        /// 所有行共用一个桶，(xN) 于是既不属于某个 msgId 也不属于某个 code（F-02）。</para>
        /// <para><b>计数口径（唯一定义，别处不得另算一套）</b>：汇总行 <c>(xN)</c> 的 N = 本键的 <see cref="Write"/>
        /// 次数，且恒等式 <c>N = 已单列 + 未展开</c> 由状态机直接给出（不是事后差额）。被抑制实例由调用方
        /// 传入档案主键 <c>seq</c>，汇总行输出 <c>压制 Seq=…</c>，按该主键可在
        /// <see cref="LogRepository"/> 的档案里逐条查回正文与参数；**控制台镜像本身不含压制正文**。
        /// </para>
        /// <para><b>折叠是纯显示层</b>：本类只决定"往控制台打几行"，从不通知上层丢弃；调用方（LogRepository）
        /// 仍在折叠前后逐条 <c>Record</c>，档案里每条实例的正文/参数完整保留。</para>
        /// <para><paramref name="summarySuffix"/>：仅在该桶汇总行追加的说明（如"同模板重复仅示首实例"），
        /// 用于提示汇总行不代表"各实例参数相同"。</para>
        /// <para><b>一个桶只产出一条汇总行</b>：桶内前 <c>Threshold-1</c> 条按原量打印，之后静默计数；
        /// 汇总行只在 Flush（计时器/进程退出/桶淘汰）时按<b>最终总数</b>打一次，并显式给出"已单列/未展开"的拆分，
        /// 因此不会再出现同一桶既有 (x3) 又有 (x4) 的两条互相矛盾的汇总（2026-11-14 实证：曾出现 3 vs x6）。</para>
        /// </summary>
        /// <param name="message">已格式化正文。</param>
        /// <param name="collapseKey">显式折叠维度（null ⇒ 按 msgId + 正文分桶）。</param>
        /// <param name="summarySuffix">汇总行尾注（可空）。</param>
        /// <param name="startupDuplicateWarn">启动期是否补「同键打印 N 次」告警（只在 Flush 打一次，数字取最终计数）。</param>
        /// <param name="msgId">消息键（缺省分桶维度的一部分；同键不同正文不合并，不同 msgId 不合并）。</param>
        /// <param name="seq">该实例在档案里的主键（<see cref="LogRepository"/> 分配）；被折叠抑制的实例按此可逐条查回。</param>
        /// <param name="module">模块名（无 msgId 时的归因主体；与 <paramref name="body"/> 一起构成稳定桶键）。</param>
        /// <param name="body">**原始正文**（不含时间/级别/模块前缀）。桶键只由「身份 + 原始正文」推出，绝不从格式化行尾部截取。</param>
        public static bool Write(string message, string? collapseKey = null, string? summarySuffix = null,
            bool startupDuplicateWarn = true, string? msgId = null, long? seq = null,
            string? module = null, string? body = null)
        {
            if (!_config.Enabled)
            {
                Console.WriteLine(message);
                return true;
            }

            // 分桶键 = 显式键 ∨（消息身份 + 原始正文）。身份缺失时退回模块名：桶仍然可归因。
            // 旧实现从**格式化行尾部**取 "] " 之后的文本当键——正文若自带调用点尾（`[程序集] in 文件:行`），
            // 该调用点的所有行会共用一个桶，(xN) 既不是某个 msgId 的次数也不是某个 code 的次数（F-02）。
            var key = collapseKey ?? BuildBucketKey(msgId, module, body ?? message);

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

                    // 达到/超过阈值：实例不再逐条打印；记下它的档案主键，供 Flush 汇总行按 Seq 可查。
                    // ★ 这里**不再**发「启动期同键打印 N 次」的 WARN —— 该数字必然小于最终计数，
                    //   会让同键出现两个互相矛盾的计数值（2026-11-14 实证 3 vs 6）。告警统一在 Flush 打。
                    state.MarkSuppressed(seq);
                    state.WantStartupWarn |= startupDuplicateWarn && _startupWindowOpen;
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

                var seqs = state.DescribeSuppressedSeqs(_config.MaxCollapsedLines);
                var split = $"（N = 已单列 {state.Printed} 条 + 未展开 {suppressed} 条；档案 Seq={seqs}，按 Seq 可在档案中逐条查回，非文本行号）";
                if (state.SuppressedWithoutSeq > 0)
                {
                    // 不可查必须显式红，而不是静默省略（否则折叠账退化成"看起来自洽"）。
                    split += $"（缺失档案主键 {state.SuppressedWithoutSeq} 条：折叠账不可查）";
                }

                var stamp = $"[{DateTime.Now:HH:mm:ss.fff}]";
                if (state.WantStartupWarn && _config.StartupDuplicateWarnThreshold > 0)
                {
                    Console.WriteLine($"{stamp} [WARN] [折叠] 启动期同键打印 {state.Count} 次{split}: {state.OriginalMessage}");
                    continue;
                }

                var body = string.Format(_config.SummaryFormat, state.OriginalMessage, state.Count);
                if (body.StartsWith("[折叠] ", StringComparison.Ordinal)) body = body[5..];
                var summary = $"{stamp} [INFO] [折叠] " + body
                              + state.SummarySuffix
                              + split;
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
                Interlocked.Exchange(ref _suppressedTotal, 0);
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

        /// <summary>
        /// 累计被折叠（未展开到控制台）的条数。**唯一写者** = <see cref="CollapseState.MarkSuppressed"/>，
        /// 因此与 Flush 汇总行的「未展开 N 条」是同一笔账（不另算一套）。
        /// </summary>
        private static long _suppressedTotal;

        /// <summary>
        /// 取走并清零累计折叠条数（唯一出口用）。取数方按自己的节律发布，发布的数字恒等于本类实际丢弃的条数。
        /// </summary>
        public static long ConsumeSuppressed() => Interlocked.Exchange(ref _suppressedTotal, 0);

        /// <summary>
        /// 桶键 = 显式身份 + 原始正文；身份缺省时用模块名（禁从格式化行尾部截取）。
        /// <para>同一的事实身份 + 同一正文 ⇒ 同一桶（可复算）；身份或正文不同 ⇒ 不同桶（不混计）。</para>
        /// </summary>
        private static string BuildBucketKey(string? msgId, string? module, string body)
            => (msgId ?? ("module:" + (module ?? string.Empty))) + "|" + body;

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

            /// <summary>本桶是否在启动窗内发生过抑制（决定汇总行用 WARN 形态还是普通折叠形态）。</summary>
            public bool WantStartupWarn { get; set; }

            /// <summary>被抑制实例的档案主键（有界，最多 <see cref="CollapserConfig.MaxCollapsedLines"/> 个，其余只留首/末）。</summary>
            private readonly List<long> _suppressedSeqs = new(8);

            private long? _firstSuppressedSeq;
            private long? _lastSuppressedSeq;
            private int _suppressedWithoutSeq;

            /// <summary>被抑制且**无主键**的实例数：&gt;0 说明调用方没分配 Seq，等式的可查性不成立。</summary>
            public int SuppressedWithoutSeq => _suppressedWithoutSeq;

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

            /// <summary>记一条被折叠抑制的实例（其档案主键用于汇总行的可查引用）。</summary>
            public void MarkSuppressed(long? seq)
            {
                // 折叠账的唯一递增点：与该桶的 Count - Printed 恒等，也与汇总行的「未展开 N 条」同源。
                Interlocked.Increment(ref _suppressedTotal);

                if (seq is not { } value)
                {
                    _suppressedWithoutSeq++;
                    return;
                }

                _firstSuppressedSeq ??= value;
                _lastSuppressedSeq = value;
                if (_suppressedSeqs.Count < 8) _suppressedSeqs.Add(value);
            }

            /// <summary>
            /// 压制实例的主键清单：全部列出（≤MaxCollapsedLines 且已记录）或用 <c>首..末</c> 区间表示。
            /// 输出仅用于「档案可查」，不参与计数。
            /// </summary>
            public string DescribeSuppressedSeqs(int maxList)
            {
                if (_firstSuppressedSeq is not { } first || _lastSuppressedSeq is not { } last) return "(无主键)";
                if (_suppressedSeqs.Count == 0) return first == last ? first.ToString() : first + ".." + last;
                if (_suppressedSeqs.Count <= maxList) return string.Join(",", _suppressedSeqs);
                return first + ".." + last;
            }

            public int Increment()
            {
                Count++;
                return Count;
            }
        }
    }
}
