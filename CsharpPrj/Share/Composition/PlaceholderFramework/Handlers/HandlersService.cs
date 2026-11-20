
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text.Json;
using Graphkey.Core;
using SkeletonFlow;
using Common.Diagnostics;
using Modules.DiagnosticContext;
using Common.PlaceholderFramework.Core;
using Common.PlaceholderFramework.Handlers;
using Modules.Parsing.Abstractions;
using Modules.Parsing.Parsing;

namespace Common.PlaceholderFramework.Integrated.Handlers
{

    public interface IPlaceholderHandler
    {
        string Name { get; }

        bool CanHandle(Graphkey.Core.Placeholder placeholder);

        void Handle(Graphkey.Core.Placeholder placeholder, string resolvedValue,
                    SkeletonContext context, string batchId);
    }


    public class LogPlaceholderHandlerBase : IPlaceholderHandler
    {
        public string Name { get; }

        public string ModuleName { get; }

        public string KeyPrefix { get; }

        public string LogMessagesFileName { get; }

        private static readonly ConcurrentDictionary<string, LogMessageLoader> _loaders = new();

        public static LogPlaceholderHandlerBase Create(string name, string moduleName, string keyPrefix, string logMessagesFileName)
        {
            return new LogPlaceholderHandlerBase(name, moduleName, keyPrefix, logMessagesFileName);
        }

        private LogPlaceholderHandlerBase(string name, string moduleName, string keyPrefix, string logMessagesFileName)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            ModuleName = moduleName ?? throw new ArgumentNullException(nameof(moduleName));
            KeyPrefix = keyPrefix ?? throw new ArgumentNullException(nameof(keyPrefix));
            LogMessagesFileName = logMessagesFileName ?? throw new ArgumentNullException(nameof(logMessagesFileName));
        }

        public static void Reset(string keyPrefix)
        {
            _loaders.TryRemove(keyPrefix, out _);
        }

        public static void Initialize(string jsonFilePath, string keyPrefix)
        {
            var loader = _loaders.GetOrAdd(keyPrefix, _ => new LogMessageLoader());
            loader.Initialize(jsonFilePath, errorMsg =>
            {
                LogRepository.Write(new LogEntry
                {
                    Level = "ERROR",
                    Category = LogCategory.System,
                    Module = "LogPlaceholderHandlerBase",
                    Message = errorMsg
                });
            });
        }

        // 定义缺失负缓存：同一 (keyPrefix|msgId) 只上报一次；后续 Log 直接短路（不再每次查表重报 30+ 行）。
        private static readonly ConcurrentDictionary<string, byte> _missingDefinitions = new();

        // LOG-6 载荷预算：单条日志文本上限（超限截断并显式标注原文长度；禁整段模型输出内联）。
        private const int MaxMessageChars = 2048;

        private static string CapPayload(string msgId, string message)
        {
            if (string.IsNullOrEmpty(message) || message.Length <= MaxMessageChars) return message;
            return message.Substring(0, MaxMessageChars)
                + $"…[truncated msgId={msgId} originalChars={message.Length}]";
        }

        private static bool TryResolveMessage(
            string msgId, string moduleName, string keyPrefix,
            [MaybeNullWhen(false)] out LogMessageDef msgDef, out bool missingDefinition)
        {
            missingDefinition = false;
            if (!_loaders.TryGetValue(keyPrefix, out var loader))
            {
                var callerInfo = GetCallerInfo();
                PlaceholderFramework.Diagnostics.PlaceholderFrameworkDiagnosticContext.Record("placeholder.log.loader_not_initialized", new { keyPrefix, moduleName, msgId });
                LogRepository.Write("WARN", "System", moduleName,
                    $"日志加载器未初始化: keyPrefix='{keyPrefix}'. 请确保 framework.config.json 的 logging.modules 中已配置此 keyPrefix 和对应的 JSON 路径.{callerInfo}",
                    msgId: null, collapseKey: $"{LogContractViolations.Marker}|loader-not-initialized|{keyPrefix}");
                msgDef = null;
                return false;
            }
            if (!loader.TryGetMessage(msgId, out msgDef))
            {
                missingDefinition = true;

                // 模板缺失是**契约违例**（该条业务消息零输出，比字段未绑定更严重）：
                // 先登记（累计计数），再把首次一条打成 WARN + 稳定判红锚；重复只计数不再刷屏。
                // 级别 = WARN（2026-11-15 D9）：契约欠账不是运行错误，不得占用 [ERROR] 通道稀释真错误；
                // 判红锚 = Marker（[log-contract.violation]），grep 口径不变。
                // 定位行本身仍需负缓存：模板缺失后业务事件不再追加采样行。
                var occurrences = LogContractViolations.Register(
                    LogContractViolationKind.TemplateMissing, msgId, keyPrefix, null, null, GetCallerInfo);

                if (!_missingDefinitions.TryAdd($"{keyPrefix}|{msgId}", 0))
                    return false;

                var jsonFile = loader.JsonFilePath ?? "(未知)";
                PlaceholderFramework.Diagnostics.PlaceholderFrameworkDiagnosticContext.Record("placeholder.log.message_not_found", new { msgId, keyPrefix });
                LogRepository.Write("WARN", "System", moduleName,
                    $"[{LogContractViolations.Marker}] code=template-missing msgId='{msgId}', keyPrefix='{keyPrefix}', "
                    + $"应添加到文件 '{jsonFile}' 的 messages 节点中（模板缺失整条业务消息不渲染）。"
                    + $"累计={LogContractViolations.Total} 次 / {LogContractViolations.Count} 键（每键一次，后续只计数；本键 {occurrences} 次）."
                    + GetCallerInfo(),
                    // 折叠桶按**违例类别 + keyPrefix**（不含 msgId）：同类未登记键在控制台折叠为
                    // 首条 + (xN)，避免每个新键各刷一行；首条正文已带 msgId，档案仍逐条保留（Record 不受折叠影响），
                    // 补模板所需的首采样不丢（权威: «axioms:AX.NoSilentOutlet»）。
                    msgId: null, collapseKey: $"{LogContractViolations.Marker}|template-missing|{keyPrefix}");
                return false;
            }
            return true;
        }

        /// <summary>
        /// 发射许可（成本前置的唯一入口）：级别/类别未通过即在**参数构造之前**短路。
        /// <para>返回 false 时已计入 <see cref="LogRepository.FilteredCount"/>，
        /// 供区分「没发生」与「发生了但按策略不打」。</para>
        /// <para>模板缺失路径不走参数渲染（只落定位 WARN），因此无需为它再开旁路。</para>
        /// </summary>
        private static bool IsEmissionAllowed(string level, string category)
        {
            if (!LogRepository.Enabled) return false;
            if (LogFilterLoader.ShouldPrint(level, category)) return true;
            LogRepository.NoteFiltered();
            return false;
        }

        /// <summary>
        /// 发射前置判定（只读、无副作用）：供调用方在**构造昂贵载荷之前**短路（如整张执行结果矩阵）。
        /// <para>与 <see cref="Log"/> 内部的 <see cref="IsEmissionAllowed(string, string)"/> 同源同判据，
        /// 保证「前置判定说会打」⇔「真正 Write 时不被打掉」，不会出现"让你见 Debug 日志但 Debug 被静音"。</para>
        /// <para>模板缺失/加载器未初始化时返回 true：那是降级路径，是否放行由该路径自己的前置过滤决定。</para>
        /// </summary>
        public static bool ShouldEmit(string msgId, string keyPrefix)
        {
            if (!LogRepository.Enabled) return false;
            if (!_loaders.TryGetValue(keyPrefix, out var loader)) return true;
            if (!loader.TryGetMessage(msgId, out var msgDef)) return true;
            return LogFilterLoader.ShouldPrint(msgDef.Level, msgDef.Category);
        }

        /// <summary>
        /// 模板缺失时的唯一发射形态：**只保留定位行**（<see cref="TryResolveMessage"/> 中那条带 msgId / keyPrefix / 发射点的 WARN）。
        /// <para>不再追加「[未登记模板] 采样行」：一次缺失只应产生一条可定位记录；参数采样在模板登记后由正常模板路径恢复
        /// （登记前不渲染参数，避免每 id 一次反射与双写）。</para>
        /// </summary>
        public static bool Log(string msgId, string moduleName, string keyPrefix, object? parameters = null)
        {
            if (!TryResolveMessage(msgId, moduleName, keyPrefix, out var msgDef, out var missingDefinition))
            {
                if (!missingDefinition) return false;

                // 定位行已由 TryResolveMessage 落过一次（WARN + 发射点）；此处不追加采样行，避免一次缺失两条。
                return true;
            }

            // ★ 成本前置（基础层）：级别阈值/类别过滤在**参数转换与模板拼接之前**判定。
            //   被滤掉的调用零反射、零格式化；返回 true 表示「已按策略处理」，避免调用方再走一次降级序列化。
            if (!IsEmissionAllowed(msgDef.Level, msgDef.Category)) return true;

            // 陷阱：给**已有** template 增删占位符 = 让所有历史日志对该判据失效。
            // 门禁按「模板 → 行」匹配（如 Check-SurfaceRenderChain.ps1 的 fieldRegex / Check-SurfaceLogTemplates.ps1），
            // 改模板后旧存档里同 msgId 的行不再匹配新模板，判据会静默退化为 UNDETERMINED（或被读成"没发生"）。
            // 需要新增可观测字段时，请**新开一个 msgId**（如 *.summary），不要改已发布的 template。
            var paramDict = StringUtils.ConvertParameters(parameters);
            // 模板是运行期数据、与二进制无 schema 绑定：缺键占位符绝不允许原样落盘（见 LogTemplateBinder），
            // 缺值一律归一为 LogAbsent.Token（0 是测量值，不归一）。
            var binding = LogTemplateBinder.Bind(msgDef.Template, paramDict, msgDef.CarriedFields);
            ReportBindingMismatch(msgId, moduleName, keyPrefix, binding);
            var message = CapPayload(msgId, binding.Message);
            LogRepository.Write(msgDef.Level, msgDef.Category, moduleName, message, msgId);
            return true;
        }

        /// <summary>
        /// 模板占位符 ≠ 调用点参数名时的唯一告警出口（ERR-09）。
        /// <para>未绑定 = 模板要、载荷没给：该条日志的字段值不可信 ⇒ 契约违例，首次即打 WARN 并登记。</para>
        /// <para>未引用 = 载荷给了、模板没写占位符：字段在**绑定期**即被丢弃（调用方以为写进去了）⇒ 同样是契约违例，
        /// 不再降级为 INFO。唯一合法例外是模板在消息定义里用 <c>carried</c> 逐字段显式声明
        /// （「恒定随行但故意不渲染」）；未声明的多余字段一律登记，不存在豁免表。</para>
        /// </summary>
        private static void ReportBindingMismatch(string msgId, string moduleName, string keyPrefix, LogTemplateBinding binding)
        {
            if (!binding.HasMismatch) return;

            var unbound = binding.Unbound.Count == 0 ? LogAbsent.Token : string.Join(",", binding.Unbound);
            var unused = binding.Unused.Count == 0 ? LogAbsent.Token : string.Join(",", binding.Unused);

            PlaceholderFramework.Diagnostics.PlaceholderFrameworkDiagnosticContext.Record(
                "placeholder.log.template_binding_mismatch",
                new { msgId, keyPrefix, unbound = binding.Unbound, unused = binding.Unused });

            // 两本账各自计数（未绑定 / 未引用是两种处置），但**一次绑定错配只落一条正文**：
            // 同一 msgId 的两个列表在两条 WARN 里重复打印，且累计串随每次登记增长（R-08）。
            var unboundOccurrences = binding.Unbound.Count > 0
                ? LogContractViolations.Register(
                    LogContractViolationKind.PlaceholderUnbound, msgId, keyPrefix,
                    binding.Unbound, binding.Unused, GetCallerInfo)
                : 0;
            var unusedOccurrences = binding.Unused.Count > 0
                ? LogContractViolations.Register(
                    LogContractViolationKind.PayloadUnused, msgId, keyPrefix,
                    binding.Unbound, binding.Unused, GetCallerInfo)
                : 0;

            if (unboundOccurrences != 1 && unusedOccurrences != 1) return;

            var code = binding.Unbound.Count > 0
                ? (binding.Unused.Count > 0 ? "placeholder-unbound+payload-unused" : "placeholder-unbound")
                : "payload-unused";
            var detail = binding.Unbound.Count > 0
                ? $"未绑定占位符已渲染为 '{{name{LogTemplateBinder.UnboundSuffix}}}'（保留字段名，不静默成空串/0）；"
                : string.Empty;
            if (binding.Unused.Count > 0)
                detail += "多余字段在绑定期即被丢弃（正文里不存在）；";

            LogRepository.Write("WARN", "System", moduleName,
                $"[{LogContractViolations.Marker}] code={code} msgId='{msgId}', keyPrefix='{keyPrefix}', "
                + $"模板要求但未提供=[{unbound}], 提供但模板未引用=[{unused}]. "
                + detail
                + "修法：模板补占位符，或在消息定义的 carried 节点显式声明「恒定随行但故意不渲染」。"
                + $"累计={LogContractViolations.Total} 次 / {LogContractViolations.Count} 键（每键一次，后续只计数）.{GetCallerInfo()}",
                // 同上：占位符/载荷错配按类别折叠（不含 msgId），控制台只留首条 + (xN)；
                // 两本账（Unbound / Unused）各自计数不变，档案逐条保留。
                msgId: null, collapseKey: $"{LogContractViolations.Marker}|binding|{keyPrefix}");
        }

        public static bool Log(string msgId, string moduleName, string keyPrefix, string message)
        {
            if (!TryResolveMessage(msgId, moduleName, keyPrefix, out var msgDef, out var missingDefinition))
            {
                if (!missingDefinition) return false;

                // 同上：模板缺失只保留定位行（原文采样在模板登记后由正常路径落地）。
                return true;
            }

            if (!IsEmissionAllowed(msgDef.Level, msgDef.Category)) return true;

            LogRepository.Write(msgDef.Level, msgDef.Category, moduleName, CapPayload(msgId, message), msgId);
            return true;
        }

        /// <summary>
        /// 未登记模板的**唯一**一次栈回溯（由 <see cref="TryResolveMessage"/> 调用）：
        /// 返回 <c>类型.方法() [程序集] in 文件:行</c>；无 PDB 时退化为 <c>类型.方法() [程序集]</c>。
        /// </summary>
        private static string GetCallerInfo() => GetCallerInfoCore();

        private static string GetCallerInfoCore()
        {
            try
            {
                var stackTrace = new System.Diagnostics.StackTrace(true);
                for (int i = 0; i < stackTrace.FrameCount; i++)
                {
                    var frame = stackTrace.GetFrame(i);
                    var method = frame?.GetMethod();
                    if (method?.ReflectedType == null) continue;

                    var type = method.ReflectedType;
                    var ns = type.Namespace ?? "";

                    var frameworkTypes = new HashSet<string>
                    {
                        "LogPlaceholderHandlerBase",
                        "LogPlaceholderHandler",
                        "PlaceholderLogHelper",
                        "LogEntryCollector"
                    };
                    if (ns.StartsWith("Common.PlaceholderFramework") ||
                        frameworkTypes.Contains(type.Name))
                        continue;

                    // 跳过门面/包装层（XxxLog.Log、ModuleLogChannel.LogWithFallback 等）：
                    // 它们的 file:line 对所有 id 都是同一行，对"首个发射点"定位没有信息量。
                    var isPassThrough = (type.Name.EndsWith("Log", StringComparison.Ordinal)
                                         || type.Name.EndsWith("Logger", StringComparison.Ordinal)
                                         || type.Name.EndsWith("Channel", StringComparison.Ordinal))
                                        && method.Name.StartsWith("Log", StringComparison.Ordinal);
                    if (isPassThrough) continue;

                    var assemblyName = type.Assembly.GetName().Name;
                    var callerInfo = $" | {type.FullName}.{method.Name}() [{assemblyName}]";

                    var fileName = frame.GetFileName();
                    var lineNumber = frame.GetFileLineNumber();
                    if (!string.IsNullOrEmpty(fileName))
                        callerInfo += $" in {fileName}:line {lineNumber}";

                    return callerInfo;
                }
            }
            catch { }

            return "";
        }

        public bool CanHandle(Graphkey.Core.Placeholder placeholder)
            => placeholder.Key?.StartsWith(KeyPrefix) == true;

        public void Handle(Graphkey.Core.Placeholder placeholder, string resolvedValue,
                           SkeletonContext context, string batchId)
        {
            var msgId = placeholder.Key.Substring(KeyPrefix.Length);

            // 模板缺失 / 加载器未初始化必须可观察：与 Log(msgId, params) 共用同一条定位 WARN，
            // 不得在此静默 return（否则占位符路径上的未登记 id 完全无痕）。
            if (!TryResolveMessage(msgId, ModuleName, KeyPrefix, out var msgDef, out _)) return;

            // ★ 成本前置：解析参数/模板之前先过级别与类别（否则每批占位符都要反序列化一次 payload）。
            if (!IsEmissionAllowed(msgDef.Level, msgDef.Category)) return;

            // 重复不再用「1s 静默丢弃」：丢弃等于丢计数，且与通道去重/折叠形成第二条策略。
            // 现在全部交给 LogRepository 统一折叠（保留"发生过 N 次"）与去重（只抑制打印、不抑制留档）。

            Dictionary<string, string>? parameters = null;
            if (!string.IsNullOrEmpty(resolvedValue))
            {
                try
                {
                    parameters = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(resolvedValue);
                }
                catch { }
            }

            var binding = LogTemplateBinder.Bind(msgDef.Template, parameters, msgDef.CarriedFields);
            ReportBindingMismatch(msgId, ModuleName, KeyPrefix, binding);

            LogRepository.Write(msgDef.Level, msgDef.Category, ModuleName, binding.Message, msgId);
        }
    }

    public class LogPlaceholderHandler : IPlaceholderHandler
    {
        public string Name => "Log";

        public bool CanHandle(Graphkey.Core.Placeholder placeholder)
            => placeholder.Key?.StartsWith("log:") == true
               || placeholder.Key?.StartsWith("order:") == true
               || placeholder.Key?.StartsWith("debug:") == true;

        public void Handle(Graphkey.Core.Placeholder placeholder, string resolvedValue,
                           SkeletonContext context, string batchId)
        {
            var moduleName = context.GetModuleName();
            var level = ParseLevel(placeholder.Key);
            var message = FormatMessage(placeholder, resolvedValue);

            var category = ResolveLogCategory(placeholder.Key);
            LogRepository.Write(level, category.ToString(), moduleName, message);
        }

        private static string ParseLevel(string key)
        {
            if (key == null) return "Info";

            if (key.Contains("error", StringComparison.OrdinalIgnoreCase)
                || key.Contains("fail", StringComparison.OrdinalIgnoreCase))
                return "Error";

            if (key.Contains("warn", StringComparison.OrdinalIgnoreCase))
                return "Warn";

            if (key.Contains("debug", StringComparison.OrdinalIgnoreCase))
                return "Debug";

            return "Info";
        }

        private static string FormatMessage(Graphkey.Core.Placeholder placeholder, string resolvedValue)
        {
            var kind = placeholder.Kind.ToString();
            var key = placeholder.Key ?? "unknown";
            return $"[Placeholder:{kind}] {key} = {resolvedValue}";
        }

        private static LogCategory ResolveLogCategory(string key)
        {
            if (string.IsNullOrEmpty(key))
                return LogCategory.System;

            var categoryPart = key;
            if (key.StartsWith("log:")) categoryPart = key.Substring(4);
            else if (key.StartsWith("order:")) categoryPart = key.Substring(6);
            else if (key.StartsWith("debug:")) categoryPart = key.Substring(6);

            var colonIdx = categoryPart.IndexOf(':');
            if (colonIdx > 0)
                categoryPart = categoryPart[..colonIdx];

            return CategoryResolver.Instance.Resolve(categoryPart);
        }
    }



    public class AuditPlaceholderHandler : IPlaceholderHandler
    {
        public string Name => "Audit";

        public bool CanHandle(Graphkey.Core.Placeholder placeholder)
            => placeholder.Key?.StartsWith("audit:") == true
               || placeholder.Key?.StartsWith("trace:") == true;

        public void Handle(Graphkey.Core.Placeholder placeholder, string resolvedValue,
                           SkeletonContext context, string batchId)
        {
            var moduleName = context.GetModuleName();

            var auditEntry = new AuditEntry
            {
                Action = placeholder.Key,
                Data = resolvedValue,
                Source = placeholder.Kind.ToString(),
                SourceModule = moduleName,
                NodeId = placeholder.NodeId,
                NodeIndex = placeholder.NodeIndex,
                Timestamp = DateTime.UtcNow,
                BatchId = batchId
            };

            if (!context.TryGetData<List<AuditEntry>>(out var auditTrail, "__AuditTrail") || auditTrail == null)
            {
                auditTrail = new List<AuditEntry>();
            }
            auditTrail.Add(auditEntry);
            context.SetData(auditTrail, "__AuditTrail");

            PlaceholderFramework.Diagnostics.PlaceholderFrameworkDiagnosticContext.Record("placeholder.audit.entry", new { action = auditEntry.Action, data = auditEntry.Data, batchId });
        }
    }

    public class AuditEntry
    {
        public string Action { get; set; }
        public string Data { get; set; }
        public string Source { get; set; }
        public string SourceModule { get; set; }
        public string NodeId { get; set; }
        public int? NodeIndex { get; set; }
        public DateTime Timestamp { get; set; }
        public string BatchId { get; set; }

        public override string ToString()
            => $"[{Timestamp:yyyy-MM-dd HH:mm:ss}] {Action} | {Data} | Source={Source}";
    }


    public class ConfigPlaceholderHandler : IPlaceholderHandler, IDisposable
    {
        public string Name => "Config";

        private JsonDocument? _configDoc;
        private readonly string _configPath;
        private readonly object _loadLock = new();
        private bool _initialized;

        public ConfigPlaceholderHandler(string? configPath = null)
        {
            _configPath = configPath ?? "test_parameters.json";
        }

        public void Reload()
        {
            lock (_loadLock)
            {
                _configDoc?.Dispose();
                _configDoc = null;
                _initialized = false;
            }
        }

        public bool CanHandle(Graphkey.Core.Placeholder placeholder)
            => placeholder.Key?.StartsWith("config:") == true
               || placeholder.Key?.StartsWith("setting:") == true
               || placeholder.Key?.StartsWith("appsettings:") == true;

        public void Handle(Graphkey.Core.Placeholder placeholder, string resolvedValue,
                           SkeletonContext context, string batchId)
        {
            var configPath = ExtractConfigPath(placeholder.Key);
            if (string.IsNullOrEmpty(configPath))
                return;

            var moduleName = context.GetModuleName();

            var value = !string.IsNullOrEmpty(resolvedValue)
                ? resolvedValue
                : GetValue(configPath);

            if (value == null)
                return;

            var configKey = $"__Config_{configPath.Replace(".", "_")}";
            context.SetData(value, configKey);

            PlaceholderFramework.Diagnostics.PlaceholderFrameworkDiagnosticContext.Record("placeholder.config.resolved", new { moduleName, configPath, value, batchId });
        }

        public string? GetString(string configPath, string? defaultValue = null)
        {
            var element = NavigateTo(configPath);
            return element?.GetString() ?? defaultValue;
        }

        public int GetInt(string configPath, int defaultValue = 0)
        {
            var element = NavigateTo(configPath);
            return element?.GetInt32() ?? defaultValue;
        }

        public double GetDouble(string configPath, double defaultValue = 0.0)
        {
            var element = NavigateTo(configPath);
            return element?.GetDouble() ?? defaultValue;
        }

        public bool GetBool(string configPath, bool defaultValue = false)
        {
            var element = NavigateTo(configPath);
            return element?.GetBoolean() ?? defaultValue;
        }

        public double[]? GetDoubleArray(string configPath)
        {
            var element = NavigateTo(configPath);
            if (element == null) return null;
            var list = new List<double>();
            foreach (var item in element.Value.EnumerateArray())
                list.Add(item.GetDouble());
            return list.ToArray();
        }

        public string[]? GetStringArray(string configPath)
        {
            var element = NavigateTo(configPath);
            if (element == null) return null;
            var list = new List<string>();
            foreach (var item in element.Value.EnumerateArray())
                list.Add(item.GetString() ?? string.Empty);
            return list.ToArray();
        }

        public bool Exists(string configPath)
        {
            return NavigateTo(configPath) != null;
        }

        private static string ExtractConfigPath(string key)
        {
            if (key == null) return string.Empty;

            if (key.StartsWith("config:"))
                return key.Substring(7);
            if (key.StartsWith("setting:"))
                return key.Substring(8);
            if (key.StartsWith("appsettings:"))
                return key.Substring(12);

            return key;
        }

        private string? GetValue(string configPath)
        {
            var element = NavigateTo(configPath);
            if (element == null) return null;

            return element.Value.ValueKind switch
            {
                JsonValueKind.String => element.Value.GetString(),
                JsonValueKind.Number => element.Value.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.Array => element.Value.GetRawText(),
                JsonValueKind.Object => element.Value.GetRawText(),
                _ => element.Value.GetRawText()
            };
        }

        private JsonElement? NavigateTo(string configPath)
        {
            EnsureLoaded();
            if (_configDoc == null || string.IsNullOrEmpty(configPath))
                return null;

            return ConfigInjector.NavigateTo(_configDoc.RootElement, configPath);
        }

        private void EnsureLoaded()
        {
            if (_initialized) return;

            lock (_loadLock)
            {
                if (_initialized) return;

                try
                {
                    var paths = new[]
                    {
                        _configPath,
                        Path.Combine(Directory.GetCurrentDirectory(), _configPath),
                        Path.Combine(AppDomain.CurrentDomain.BaseDirectory, _configPath),
                        Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", _configPath),
                        Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", _configPath)
                    };

                    foreach (var path in paths)
                    {
                        var fullPath = Path.GetFullPath(path);
                        if (File.Exists(fullPath))
                        {
                            var json = File.ReadAllText(fullPath);
                            _configDoc = JsonDocument.Parse(json);
                            _initialized = true;
                            return;
                        }
                    }

                    PlaceholderFramework.Diagnostics.PlaceholderFrameworkDiagnosticContext.Record("placeholder.config.file_not_found", new { configPath = _configPath });
                    _configDoc = JsonDocument.Parse("{}");
                    _initialized = true;
                }
                catch (Exception ex)
                {
                    PlaceholderFramework.Diagnostics.PlaceholderFrameworkDiagnosticContext.Record("placeholder.config.load_failed", new { configPath = _configPath, error = ex.Message });
                    _configDoc = JsonDocument.Parse("{}");
                    _initialized = true;
                }
            }
        }

        public void Dispose()
        {
            _configDoc?.Dispose();
        }
    }


    public class MonitorPlaceholderHandler : IPlaceholderHandler
    {
        public string Name => "Monitor";

        public bool CanHandle(Graphkey.Core.Placeholder placeholder)
            => placeholder.Key?.StartsWith("monitor:") == true
               || placeholder.Key?.StartsWith("metric:") == true
               || placeholder.Key?.StartsWith("alert:") == true;

        public void Handle(Graphkey.Core.Placeholder placeholder, string resolvedValue,
                           SkeletonContext context, string batchId)
        {
            var moduleName = context.GetModuleName();

            if (!context.TryGetData<Dictionary<string, object>>(out var metrics, "__MonitorMetrics") || metrics == null)
            {
                metrics = new Dictionary<string, object>();
            }
            metrics[placeholder.Key] = resolvedValue;
            context.SetData(metrics, "__MonitorMetrics");

            if (double.TryParse(resolvedValue, out var numericValue))
            {
                EvaluateAlertRules(placeholder.Key, numericValue, context, batchId);
            }

            PlaceholderFramework.Diagnostics.PlaceholderFrameworkDiagnosticContext.Record("placeholder.monitor.metric", new { moduleName, key = placeholder.Key, value = resolvedValue, batchId });
        }

        private static void EvaluateAlertRules(string key, double value,
                                                SkeletonContext context, string batchId)
        {
            if (!context.TryGetData<Dictionary<string, double>>(out var thresholds, "__AlertThresholds") || thresholds == null)
                return;

            if (thresholds.TryGetValue(key, out var threshold) && value > threshold)
            {
                if (!context.TryGetData<List<string>>(out var alerts, "__Alerts") || alerts == null)
                {
                    alerts = new List<string>();
                }
                alerts.Add($"[ALERT] {key} = {value} (threshold: {threshold}) | Batch={batchId}");
                context.SetData(alerts, "__Alerts");

                PlaceholderFramework.Diagnostics.PlaceholderFrameworkDiagnosticContext.Record("placeholder.monitor.alert", new { key, value, threshold });
            }
        }
    }


    public class PerformancePlaceholderHandler : IPlaceholderHandler
    {
        public string Name => "Performance";

        public bool CanHandle(Graphkey.Core.Placeholder placeholder)
            => placeholder.Key?.StartsWith("perf:") == true
               || placeholder.Key?.StartsWith("timing:") == true
               || placeholder.Key?.StartsWith("duration:") == true;

        public void Handle(Graphkey.Core.Placeholder placeholder, string resolvedValue,
                           SkeletonContext context, string batchId)
        {
            var moduleName = context.GetModuleName();

            if (double.TryParse(resolvedValue, out var duration))
            {
                if (!context.TryGetData<List<PerformanceRecord>>(out var perfData, "__PerformanceData") || perfData == null)
                {
                    perfData = new List<PerformanceRecord>();
                }
                perfData.Add(new PerformanceRecord
                {
                    Key = placeholder.Key,
                    Duration = duration,
                    Module = moduleName,
                    Kind = placeholder.Kind.ToString(),
                    Timestamp = DateTime.UtcNow,
                    BatchId = batchId
                });
                context.SetData(perfData, "__PerformanceData");

                if (!context.TryGetData<PerformanceStats>(out var stats, "__PerformanceStats") || stats == null)
                {
                    stats = new PerformanceStats();
                }
                stats.Record(placeholder.Key, duration);
                context.SetData(stats, "__PerformanceStats");
            }

            PlaceholderFramework.Diagnostics.PlaceholderFrameworkDiagnosticContext.Record("placeholder.perf.metric", new { key = placeholder.Key, durationMs = resolvedValue, moduleName });
        }
    }

    public class PerformanceRecord
    {
        public string Key { get; set; }
        public double Duration { get; set; }
        public string Module { get; set; }
        public string Kind { get; set; }
        public DateTime Timestamp { get; set; }
        public string BatchId { get; set; }
    }

    public class PerformanceStats
    {
        private readonly ConcurrentDictionary<string, List<double>> _records = new();

        public void Record(string key, double duration)
        {
            _records.AddOrUpdate(
                key,
                _ => new List<double> { duration },
                (_, list) =>
                {
                    lock (list)
                    {
                        list.Add(duration);
                    }
                    return list;
                });
        }

        public double GetAverage(string key)
            => _records.TryGetValue(key, out var list) && list.Count > 0
                ? list.Average() : 0;

        public double GetMax(string key)
            => _records.TryGetValue(key, out var list) && list.Count > 0
                ? list.Max() : 0;

        public double GetMin(string key)
            => _records.TryGetValue(key, out var list) && list.Count > 0
                ? list.Min() : 0;

        public int GetCount(string key)
            => _records.TryGetValue(key, out var list) ? list.Count : 0;

        public string GetSummary()
        {
            var sb = new System.Text.StringBuilder();
            foreach (var kvp in _records)
            {
                var list = kvp.Value;
                lock (list)
                {
                    sb.AppendLine($"{kvp.Key}: count={list.Count}, avg={list.Average():F2}ms, " +
                                  $"min={list.Min():F2}ms, max={list.Max():F2}ms");
                }
            }
            return sb.ToString();
        }
    }


    public class HandlersService
    {
        private readonly List<IPlaceholderHandler> _handlers = new();
        private readonly object _lock = new();

        public IReadOnlyList<IPlaceholderHandler> Handlers
        {
            get { lock (_lock) return _handlers.ToList(); }
        }

        public void Register(IPlaceholderHandler handler)
        {
            if (handler == null)
                throw new ArgumentNullException(nameof(handler));

            lock (_lock)
            {
                var existing = _handlers.FirstOrDefault(h =>
                    string.Equals(h.Name, handler.Name, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                    _handlers.Remove(existing);

                _handlers.Add(handler);
            }
        }

        public void RegisterRange(IEnumerable<IPlaceholderHandler> handlers)
        {
            foreach (var handler in handlers)
                Register(handler);
        }

        public IPlaceholderHandler? FindHandler(Graphkey.Core.Placeholder placeholder)
        {
            lock (_lock)
            {
                return _handlers.FirstOrDefault(h => h.CanHandle(placeholder));
            }
        }

        public IPlaceholderHandler? FindByName(string name)
        {
            lock (_lock)
            {
                return _handlers.FirstOrDefault(h =>
                    string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase));
            }
        }

        public bool Remove(string name)
        {
            lock (_lock)
            {
                var handler = _handlers.FirstOrDefault(h =>
                    string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase));
                if (handler != null)
                    return _handlers.Remove(handler);
                return false;
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                _handlers.Clear();
            }
        }

        public int Count
        {
            get { lock (_lock) return _handlers.Count; }
        }

        public void RegisterDefaults()
        {
            RegisterRange(new IPlaceholderHandler[]
            {
                new LogPlaceholderHandler(),
                new AuditPlaceholderHandler(),
                new MonitorPlaceholderHandler(),
                new PerformancePlaceholderHandler()
            });
        }



        public HandlerCommandRouter RegisterToCommandRouter(ICommandRouter router)
        {
            if (router == null)
                throw new ArgumentNullException(nameof(router));

            var handlerRouter = new HandlerCommandRouter(router);

            lock (_lock)
            {
                foreach (var handler in _handlers)
                {
                    var structureHandler = new PlaceholderHandlerAdapter(handler);
                    handlerRouter.RegisterHandler(structureHandler);
                }
            }

            return handlerRouter;
        }

        private class PlaceholderHandlerAdapter : Core.IStructureHandler
        {
            private readonly IPlaceholderHandler _handler;

            public string Name => _handler.Name;

            public PlaceholderHandlerAdapter(IPlaceholderHandler handler)
            {
                _handler = handler ?? throw new ArgumentNullException(nameof(handler));
            }

            public bool CanHandle(object doc)
            {
                if (doc is Graphkey.Core.Placeholder placeholder)
                    return _handler.CanHandle(placeholder);

                if (doc is string key)
                {
                    var testPlaceholder = Graphkey.Core.Placeholder.From(key);
                    return _handler.CanHandle(testPlaceholder);
                }

                return false;
            }

            public void Process(object doc, TConfig.ErrorCollector errors,
                Modules.Pipeline.PipelineContext context)
            {
                if (doc is Graphkey.Core.Placeholder placeholder)
                {
                    var resolvedValue = context?.GetItem<string>("resolvedValue") ?? string.Empty;
                    var batchId = context?.GetItem<string>("batchId") ?? Guid.NewGuid().ToString("N");

                    var skeletonCtx = new SkeletonFlow.SkeletonContext();
                    if (context?.SourceFile != null)
                        skeletonCtx.SetData(context.SourceFile, "__SourceFile");

                    _handler.Handle(placeholder, resolvedValue, skeletonCtx, batchId);
                }
                else if (doc is string key)
                {
                    var testPlaceholder = Graphkey.Core.Placeholder.From(key);
                    var resolvedValue = context?.GetItem<string>("resolvedValue") ?? key;
                    var batchId = context?.GetItem<string>("batchId") ?? Guid.NewGuid().ToString("N");
                    var skeletonCtx = new SkeletonFlow.SkeletonContext();

                    _handler.Handle(testPlaceholder, resolvedValue, skeletonCtx, batchId);
                }
                else
                {
                    errors.Add("INVALID_INPUT",
                        $"Cannot process input of type '{doc?.GetType().Name}'. Expected Placeholder or string.",
                        TConfig.ErrorLevel.Error);
                }
            }
        }
    }
}
