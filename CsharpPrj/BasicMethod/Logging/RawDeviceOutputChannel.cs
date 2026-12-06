
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Common.Diagnostics
{
    /// <summary>
    /// 原始设备输出的通道化入口。
    /// <para>引擎/图形层（<c>[D3D11]</c>、<c>[EngineStartup]</c>）直接 <see cref="Console.WriteLine(string)"/>，
    /// 那些行没有时间/级别/模块/msgId，不经过 <see cref="LogRepository"/> ⇒ 不参与过滤、去重/折叠与档案，
    /// 控制台上与通道行混排、无法按模块检索。</para>
    /// <para><b>机制</b>：通道初始化时接管 <see cref="Console.Out"/>，只对"以设备前缀开头"的整行做转投
    /// （标注 <c>[原始设备输出]</c> + 模块/msgId/级别），其余写出逐字透传，不改变任何 CLI/脚本输出语义。
    /// 因此引擎侧无需逐发射点改代码：新增同类行只要前缀命中就自动纳管，漏网的行仍原样可见（不会消失）。</para>
    /// </summary>
    public static class RawDeviceOutputChannel
    {
        /// <summary>通道内的模板 id（未登记模板门禁可见；类别固定 System，受统一过滤管辖）。</summary>
        public const string MsgId = "raw.device.output";

        public const string ModuleName = "Engine.Device";

        public const string Category = "System";

        /// <summary>设备前缀：引擎侧现有全部裸输出形态（新增前缀在此登记，不散落到发射点）。</summary>
        private static readonly string[] DevicePrefixes = { "[D3D11]", "[EngineStartup]" };

        /// <summary>判定为异常的正文标记（只影响级别，不影响是否纳管）。</summary>
        private static readonly string[] WarningMarkers =
            { "fail", "error", "unavailable", "lost", "removed", "timeout" };

        /// <summary>能力明细标记（启动期一次性信息）：默认降 Debug；设备创建/丢失仍按 INFO/WARN 可见。</summary>
        private static readonly string[] CapabilityMarkers =
            { "feature level", "capabilit", "adapter", "driver", "vendor", "shader model" };

        private static readonly object InstallLock = new();

        private static TextWriter? _inner;

        private static DeviceOutputWriter? _installed;

        [ThreadStatic]
        private static bool _ingesting;

        /// <summary>接管 <see cref="Console.Out"/>（幂等；重复调用不叠加包装）。</summary>
        public static void Install()
        {
            lock (InstallLock)
            {
                var current = Console.Out;
                if (current == null || current is DeviceOutputWriter) return;

                _inner = current;
                _installed = new DeviceOutputWriter(current);
                Console.SetOut(_installed);
            }
        }

        /// <summary>撤销接管（仅当 <see cref="Console.Out"/> 仍是本类装的包装器；被上层替换过则不动）。</summary>
        public static void Uninstall()
        {
            lock (InstallLock)
            {
                if (_installed != null && ReferenceEquals(Console.Out, _installed) && _inner != null)
                {
                    Console.SetOut(_inner);
                }
                _installed = null;
                _inner = null;
            }
        }

        /// <summary>正文里的分阶段标记（结构事实；<c>stage=</c> 是设备面唯一的分组维度）。</summary>
        public const string StageMarker = "stage=";

        /// <summary>是否为"原始设备输出"行（可辨识即可，不做内容解析）。</summary>
        public static bool IsDeviceOutput(string line, out string level)
            => Parse(line, out level, out _);

        /// <summary>
        /// 设备行解析的**唯一实现**：前缀判定 + 级别标记 + 阶段。
        /// <para>为什么单源：过去前缀判定与 <c>stage=</c> 解析分散在通道与 D3D11 诊断两侧，
        /// 同一行被解析两次；口径一改就会出现「级别按 A 判、分组按 B 判」（2026-12-03 分析 D1）。</para>
        /// </summary>
        public static bool Parse(string line, out string level, out string stage)
        {
            level = "INFO";
            stage = "other";
            if (string.IsNullOrEmpty(line)) return false;

            var start = 0;
            while (start < line.Length && char.IsWhiteSpace(line[start])) start++;

            var matched = false;
            foreach (var prefix in DevicePrefixes)
            {
                if (string.CompareOrdinal(line, start, prefix, 0, prefix.Length) == 0)
                {
                    matched = true;
                    break;
                }
            }
            if (!matched) return false;

            foreach (var marker in WarningMarkers)
            {
                if (line.IndexOf(marker, System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    level = "WARN";
                    break;
                }
            }

            // 能力明细（驱动/适配器/特性级别）属启动期一次性信息：默认 Debug，不占 Info 面。
            if (level == "INFO")
            {
                foreach (var marker in CapabilityMarkers)
                {
                    if (line.IndexOf(marker, System.StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        level = "DEBUG";
                        break;
                    }
                }
            }

            stage = StageOf(line);
            return true;
        }

        /// <summary>
        /// 一批裸设备行的发射（G1）：按 <c>stage=</c> 结构分组，接入**声明层聚合原语**
        /// （<see cref="LogAggregatePolicy"/>；契约唯一来源 = 词表 <c>raw.device.output.aggregate</c>）。
        /// <para><c>state=io</c> 是该族唯一权威汇总：不聚合、每次直发（禁被窗口吞掉）。
        /// 未声明契约 ⇒ 直发（零回归，不静默丢行）。</para>
        /// </summary>
        public static void EmitBatch(IReadOnlyList<string> lines, string moduleName = "Engine.Device")
        {
            if (lines is null || lines.Count == 0) return;

            var order = new List<string>();
            var groups = new Dictionary<string, Group>(StringComparer.Ordinal);
            foreach (var line in lines)
            {
                if (string.IsNullOrEmpty(line)) continue;
                // 单次解析：级别与阶段出自同一份判定（D1）。
                if (!Parse(line, out var level, out var stage)) continue;
                if (!groups.TryGetValue(stage, out var group))
                {
                    group = new Group();
                    groups[stage] = group;
                    order.Add(stage);
                }

                group.Count++;
                if (group.Samples.Count < 3) group.Samples.Add(line);
                group.States.Add(StateOf(line));

                // 组级别初值 = null：首条即其级别，之后按最大值合并。
                if (group.Level is null || LogLevels.Rank(level) > LogLevels.Rank(group.Level)) group.Level = level;
            }

            var hasContract = LogAggregatePolicy.TryGetContract(MsgId, out var contract);

            foreach (var stage in order)
            {
                var group = groups[stage];
                var text = group.Samples[0];

                // state=io：族唯一权威汇总，直发（禁聚合）。
                if (stage == "io" || !hasContract || contract is null)
                {
                    if (group.Count > 1)
                        text += $" | device.batch count={group.Count} samples={group.Samples.Count} stage={stage}";
                    EmitOne(group.Level ?? "INFO", moduleName, "[原始设备输出] " + text);
                    continue;
                }

                var state = group.States.Count == 1 ? group.States.First() : "mixed";
                var key = MsgId + "|" + stage + "|" + state;
                var fields = contract.Distinct;
                var values = new string[fields.Count];
                for (var i = 0; i < fields.Count; i++) values[i] = FieldValue(fields[i], stage, state);

                LogAggregatePolicy.Accept(
                    contract, key, fields, values, "[原始设备输出] " + text,
                    aggregated => EmitOne(group.Level ?? "INFO", moduleName, aggregated),
                    WriteArtifact);
            }
        }

        /// <summary>按声明字段名取结构值（只认 stage/state；其余字段按 absent，不伪造）。</summary>
        private static string FieldValue(string field, string stage, string state)
        {
            if (string.Equals(field, "stage", StringComparison.OrdinalIgnoreCase)) return stage;
            if (string.Equals(field, "state", StringComparison.OrdinalIgnoreCase)) return state;
            return "absent";
        }

        /// <summary>从设备行取 <c>state=</c> token（无 ⇒ absent；不读执行者叙述）。</summary>
        private static string StateOf(string line)
        {
            const string marker = "state=";
            var index = line.IndexOf(marker, StringComparison.Ordinal);
            if (index < 0) return "absent";
            var start = index + marker.Length;
            var end = start;
            while (end < line.Length && !char.IsWhiteSpace(line[end])) end++;
            return end > start ? line.Substring(start, end - start) : "absent";
        }

        /// <summary>唯一发射点（聚合与非聚合共用；异常不外抛）。</summary>
        private static void EmitOne(string level, string moduleName, string text)
        {
            try
            {
                LogRepository.Write(level, Category, moduleName, text, MsgId);
            }
            catch
            {
                // 观测失败不得影响调用方。
            }
        }

        /// <summary>聚合明细外置（run 目录）；不可用 ⇒ null（聚合行显式 artifactRef=unavailable）。</summary>
        private static LogAggregateArtifact? WriteArtifact(IReadOnlyList<string> details)
        {
            var dir = LogRunCapture.RunDirectory;
            if (string.IsNullOrEmpty(dir)) return null;
            try
            {
                Directory.CreateDirectory(dir);
                var payload = string.Join(Environment.NewLine, details);
                var path = Path.Combine(dir!, "device-detail.log");
                File.AppendAllText(path, payload + Environment.NewLine, new UTF8Encoding(false));
                var bytes = Encoding.UTF8.GetByteCount(payload);
                string fingerprint;
                using (var sha = System.Security.Cryptography.SHA256.Create())
                {
                    fingerprint = Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(payload)));
                }
                return new LogAggregateArtifact(Path.GetFileName(path), bytes, details.Count, fingerprint);
            }
            catch
            {
                return null;
            }
        }

        private sealed class Group
        {
            public int Count;
            public string? Level;
            public readonly List<string> Samples = new(3);
            public readonly HashSet<string> States = new(StringComparer.Ordinal);
        }

        private static string StageOf(string line)
        {
            var index = line.IndexOf(StageMarker, StringComparison.Ordinal);
            if (index < 0) return "other";
            var start = index + StageMarker.Length;
            var end = start;
            while (end < line.Length && !char.IsWhiteSpace(line[end])) end++;
            return end > start ? line.Substring(start, end - start) : "other";
        }

        /// <summary>把一条裸设备行转投进统一通道（时间/级别/模块/msgId/去重/折叠/档案全部由通道补齐）。</summary>
        public static void Ingest(string line, string level)
        {
            // 转投期间本线程的所有 Console 写出必须直通（否则通道自己格式化出来的行会被再判一次）。
            var aggregatable = string.Equals(level, "INFO", System.StringComparison.OrdinalIgnoreCase)
                               && string.Equals(StageOf(line), "pre-entry", System.StringComparison.Ordinal);
            _ingesting = true;
            try
            {
                // 启动装配（pre-entry）是高频同形行：接入按 stage 的聚合契约，窗口末只发 1 行；
                // 告警/错误与其它设备阶段保持即时直发，避免延迟可见或改变故障语义。
                if (aggregatable)
                {
                    EmitBatch(new[] { line }, ModuleName);
                }
                else
                {
                    LogRepository.Write(level, Category, ModuleName, "[原始设备输出] " + line, MsgId);
                }
            }
            finally
            {
                _ingesting = false;
            }
        }

        /// <summary>
        /// 只改写"整行"写出：<see cref="TextWriter.WriteLine(string)"/> 及其它类型的
        /// <c>WriteLine</c> 重载（基类会把参数转成 string 再调用本重载）。
        /// <c>Write</c> 系列逐字透传（不缓冲），保证 CLI 的"无换行提示"等行为完全不变。
        /// </summary>
        private sealed class DeviceOutputWriter : TextWriter
        {
            private readonly TextWriter _inner;

            public DeviceOutputWriter(TextWriter inner)
            {
                _inner = inner;
            }

            public override Encoding Encoding => _inner.Encoding;

            public override void Write(char value) => _inner.Write(value);

            public override void Write(string? value) => _inner.Write(value);

            public override void Write(char[] buffer, int index, int count) => _inner.Write(buffer, index, count);

            public override void WriteLine()
            {
                _inner.WriteLine();
            }

            public override void WriteLine(string? value)
            {
                if (!_ingesting && value != null && IsDeviceOutput(value, out var level))
                {
                    Ingest(value, level);
                    return;
                }
                _inner.WriteLine(value);
            }

            public override void Flush() => _inner.Flush();
        }
    }
}
