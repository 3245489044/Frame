
using System.Collections.Generic;
using System.IO;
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

        /// <summary>是否为"原始设备输出"行（可辨识即可，不做内容解析）。</summary>
        public static bool IsDeviceOutput(string line, out string level)
        {
            level = "INFO";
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
            return true;
        }

        /// <summary>把一条裸设备行转投进统一通道（时间/级别/模块/msgId/去重/折叠/档案全部由通道补齐）。</summary>
        public static void Ingest(string line, string level)
        {
            // 转投期间本线程的所有 Console 写出必须直通（否则通道自己格式化出来的行会被再判一次）。
            _ingesting = true;
            try
            {
                LogRepository.Write(level, Category, ModuleName, "[原始设备输出] " + line, MsgId);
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
