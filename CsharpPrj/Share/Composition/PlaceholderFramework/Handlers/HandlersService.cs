
using System.Collections.Concurrent;
using System.Collections.Generic;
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

            // 启动 fail-fast（可配置降级）：strict 档下“坏条目”不得逐条跳过活到生产。
            // 复用既有 WF_LOG_CONTRACT_STRICT（单一开关，避免第二套环境变量）。
            if (LogContractSelfCheck.StrictEnabled && loader.LastLoad is { HasRejected: true } load)
            {
                var first = load.Rejected[0];
                throw new InvalidOperationException(
                    $"[LogMessageLoader] 词表存在被拒绝条目，strict 模式拒绝启动: file='{jsonFilePath}', "
                    + $"accepted={load.Accepted}, rejected={load.Rejected.Count}, "
                    + $"first='{first.MsgId}:{first.Reason}'");
            }
        }

        // 定义缺失负缓存：同一 (keyPrefix|msgId) 只上报一次；后续 Log 直接短路（不再每次查表重报 30+ 行）。
        private static readonly ConcurrentDictionary<string, byte> _missingDefinitions = new();

        /// <summary>
        /// 元日志出口档：ledger（默认）= 只登记 + 启动/退出汇总；inline = 保留逐键 WARN（排障对照）。
        /// 可用环境变量 <c>WF_LOG_META_MODE=inline</c> 临时翻回旧行为。
        /// </summary>
        public static string MetaLogMode
        {
            get
            {
                var value = Environment.GetEnvironmentVariable("WF_LOG_META_MODE");
                return string.Equals(value, "inline", StringComparison.OrdinalIgnoreCase) ? "inline" : "ledger";
            }
        }

        /// <summary>是否输出逐键元日志（仅 inline 档）。</summary>
        private static bool InlineMeta => string.Equals(MetaLogMode, "inline", StringComparison.OrdinalIgnoreCase);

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
            [MaybeNullWhen(false)] out LogMessageDef msgDef, out bool missingDefinition,
            object? parameters = null)
        {
            missingDefinition = false;
            if (!_loaders.TryGetValue(keyPrefix, out var loader))
            {
                var callerInfo = GetCallerInfo();
                PlaceholderFramework.Diagnostics.PlaceholderFrameworkDiagnosticContext.Record("placeholder.log.loader_not_initialized", new { keyPrefix, moduleName, msgId });
                if (InlineMeta)
                {
                    LogRepository.Write("WARN", "System", moduleName,
                        $"日志加载器未初始化: keyPrefix='{keyPrefix}'. 请确保 framework.config.json 的 logging.modules 中已配置此 keyPrefix 和对应的 JSON 路径.{callerInfo}",
                        msgId: null, collapseKey: $"{LogContractViolations.Marker}|loader-not-initialized|{keyPrefix}");
                }
                msgDef = null;
                return false;
            }
            if (!loader.TryGetMessage(msgId, out msgDef))
            {
                missingDefinition = true;

                // 模板缺失是**契约违例**（该条业务消息零输出，比字段未绑定更严重）：
                // 登记时保留有界载荷样本，主体不再逐键 WARN（避免“模板坏了”成为最大噪声源）。
                var occurrences = LogContractViolations.Register(
                    LogContractViolationKind.TemplateMissing, msgId, keyPrefix, null, null,
                    GetCallerInfo, BuildPayloadSample(parameters));

                if (!_missingDefinitions.TryAdd($"{keyPrefix}|{msgId}", 0))
                    return false;

                PlaceholderFramework.Diagnostics.PlaceholderFrameworkDiagnosticContext.Record("placeholder.log.message_not_found", new { msgId, keyPrefix });

                // 模板缺失是整条业务消息零输出（比字段未绑定更严重）：**首次写 DEBUG 定位，末尾 summary 保留 WARN**，
                // 不再只在退出时汇总一行（否则「事件发生了但永远看不到」）。每键一次，后续只计数。
                LogRepository.Write("DEBUG", "System", moduleName,
                    ViolationHead("template-missing", msgId, keyPrefix)
                    + ViolationTail(occurrences),
                    msgId: null, collapseKey: $"{LogContractViolations.Marker}|template-missing|{keyPrefix}|{msgId}");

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
        /// 登记契约校验（**唯一拒绝出口**）：非法 role/level 组合首次出现时发一条可见 ERROR 并拒绝发射。
        /// <para>替代旧行为：<c>fact.detail + Info</c> 被静默降为 DEBUG，默认 <c>Minimum=INFO</c> 再把它过滤掉，
        /// 导致「登记了、也发生了，但永远不显形」。现在由登记方当场看到 ERROR 并修正声明。</para>
        /// </summary>
        /// <returns>true = 非法且已拒绝发射；false = 合法，可继续。</returns>
        private static bool RejectIllegalDefinition(
            LogMessageDef definition, string msgId, string moduleName, string keyPrefix)
        {
            if (LogLevelPolicy.ValidateDefinition(definition.Role, definition.Level, out var violation)) return false;

            // 唯一违例账本：role/level 冲突不再自持第二套负缓存（原 _definitionViolations 已删除）。
            var occurrences = LogContractViolations.Register(
                LogContractViolationKind.RoleLevelConflict, msgId, keyPrefix,
                unbound: null, unused: null, callSiteFactory: GetCallerInfo, detail: violation);

            if (occurrences == 1)
            {
                LogRepository.Write("ERROR", "System", moduleName,
                    ViolationHead("role-level-conflict", msgId, keyPrefix)
                    + $"violation={violation}, role={definition.Role}, level={definition.Level}, emitted=false",
                    msgId: null, collapseKey: $"{LogContractViolations.Marker}|role-level|{keyPrefix}");
            }

            return true;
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
            // 非法登记 ⇒ 放行进 Log：由 Log 发一条可见 ERROR 后拒绝（不能在这里静默返回 false）。
            if (!LogLevelPolicy.ValidateDefinition(msgDef.Role, msgDef.Level, out _)) return true;
            return LogFilterLoader.ShouldPrint(LogLevelPolicy.MaxLevel(msgDef), msgDef.Category);
        }

        /// <summary>
        /// 模板缺失时的唯一发射形态：**只保留定位行**（<see cref="TryResolveMessage"/> 中那条带 msgId / keyPrefix / 发射点的 WARN）。
        /// <para>不再追加「[未登记模板] 采样行」：一次缺失只应产生一条可定位记录；参数采样在模板登记后由正常模板路径恢复
        /// （登记前不渲染参数，避免每 id 一次反射与双写）。</para>
        /// </summary>
        public static bool Log(string msgId, string moduleName, string keyPrefix, object? parameters = null)
        {
            if (!TryResolveMessage(msgId, moduleName, keyPrefix, out var msgDef, out var missingDefinition, parameters))
            {
                if (!missingDefinition) return false;

                // 定位行已由 TryResolveMessage 落过一次（WARN + 发射点）；此处不追加采样行，避免一次缺失两条。
                return true;
            }

            // 登记即拒绝：非法 role/level 组合不得静默降级为不可见。
            if (RejectIllegalDefinition(msgDef, msgId, moduleName, keyPrefix)) return true;

            // ★ 成本前置（基础层）：级别阈值/类别过滤在**参数转换与模板拼接之前**判定。
            //   被滤掉的调用零反射、零格式化；返回 true 表示「已按策略处理」，避免调用方再走一次降级序列化。
            //   levelRules 可能把 Info 提升为 Warn/Error ⇒ 先用 MaxLevel 粗过滤，避免提前吞掉失败。
            if (!IsEmissionAllowed(LogLevelPolicy.MaxLevel(msgDef), msgDef.Category)) return true;

            // 陷阱：给**已有** template 增删占位符 = 让所有历史日志对该判据失效。
            // 门禁按「模板 → 行」匹配（如 Check-SurfaceRenderChain.ps1 的 fieldRegex / Check-SurfaceLogTemplates.ps1），
            // 改模板后旧存档里同 msgId 的行不再匹配新模板，判据会静默退化为 UNDETERMINED（或被读成"没发生"）。
            // 需要新增可观测字段时，请**新开一个 msgId**（如 *.summary），不要改已发布的 template。
            var payload = LogPayloadBinder.Bind(parameters);

            // 变化驱动（O4）：**只有声明规则真的读 __changed 才注入**。
            // 过去对每条声明了 levelRules 的消息都注入并推进指纹——规则不读该字段时属白付，
            // 且让「同一事实」的指纹被无关消息推走（分析 R4）。
            // 形状驱动判定（单闸）：声明了 shapeFields 的键在这里一次性得到「发不发 / 是否变化 / 被压条数」。
            // 未声明 ⇒ NotApplicable，仍由 Route 内的 dedup 判定（存量键行为不变）。
            var decision = LogFactPolicy.Evaluate(msgDef, keyPrefix, msgId, payload.Raw);
            var level = LogLevelPolicy.Resolve(msgDef, WithChanged(msgDef, payload.Raw, decision));
            if (!IsEmissionAllowed(level, msgDef.Category)) return true;

            // 模板是运行期数据、与二进制无 schema 绑定：缺键占位符绝不允许原样落盘（见 LogTemplateBinder），
            // 缺值一律归一为 LogAbsent.Token（0 是测量值，不归一）。optional 字段缺值不构成违例。
            // null 值 = 载荷给了键但值为空：保留该键交给 LogTemplateBinder 渲染 absent，
            // 而不是丢键后落成 {name:unbound} 占位对象（真正未提供该键的分支不变）。
            var textParameters = payload.Text
                .ToDictionary(
                    static pair => pair.Key,
                    static pair => pair.Value!,
                    StringComparer.OrdinalIgnoreCase);
            var binding = LogTemplateBinder.Bind(
                msgDef.Template, textParameters, msgDef.CarriedFields, msgDef.OptionalPlaceholders);
            ValidateCountContract(msgDef, msgId, keyPrefix, payload.Raw);
            ReportBindingMismatch(msgId, moduleName, keyPrefix, binding, BuildPayloadSample(parameters));

            if (binding.Unbound.Count > 0 &&
                string.Equals(msgDef.UnboundPolicy, "suppress", StringComparison.OrdinalIgnoreCase))
            {
                // 显式声明 suppress 的消息：正文已不可信，保留 {x:unbound} 只会误导读者；
                // 载荷样本已进契约台账，信息不丢。
                return true;
            }

            var message = ArtifactAwareCap(msgDef, msgId, binding.Message);

            Route(msgDef, moduleName, keyPrefix, msgId, payload.Raw, level, message, decision);
            return true;
        }

        /// <summary>
        /// 发射路由（**三条发射路径的唯一实现**）：事实去重/聚合 → 台账 → 仓库。
        /// <para>为什么必须单源：<see cref="Log(string,string,string,object)"/>（模板+载荷）、
        /// <see cref="Log(string,string,string,string)"/>（预渲染文本）与
        /// <see cref="LogPlaceholderHandlerBase.Handle"/>（占位符解析）若各走一套，
        /// 「声明了 dedup/aggregate 的消息」只在其中一条路径生效（分析 P1）。</para>
        /// <para>聚合明细/样本/artifact 由 <see cref="LogAggregatePolicy"/> 承担；本方法不重复实现窗口。</para>
        /// </summary>
        private static void Route(
            LogMessageDef def, string moduleName, string keyPrefix, string msgId,
            IReadOnlyDictionary<string, object?>? raw, string level, string message, LogFactPolicy.EmissionDecision decision)
        {
            bool emit;
            long suppressed;
            if (decision.Applicable)
            {
                emit = decision.Emit;
                suppressed = decision.Suppressed;
            }
            else
            {
                emit = LogFactPolicy.ShouldEmit(def, keyPrefix, msgId, raw, out suppressed);
            }

            if (!emit) return;

            // 抑制量必须可见（NoSilentOutlet）：窗口限频压下的条数并入本行，不再 `out _` 丢弃（分析 P2）。
            if (suppressed > 0) message += " suppressed=" + suppressed.ToString(System.Globalization.CultureInfo.InvariantCulture);

            var category = def.Category ?? "System";

            if (def.Aggregate is not null)
            {
                LogFactPolicy.NoteAggregated(def, keyPrefix, msgId, raw);
                Common.PlaceholderFramework.Core.LogAggregatePolicy.Accept(
                    def, keyPrefix, msgId, raw, message,
                    text =>
                    {
                        LogFactPolicy.NoteEmitted(msgId, "(aggregate)");
                        LogRepository.Write(level, category, moduleName, text, msgId);
                    });
                return;
            }

            // 未声明 dedup 的消息不经 ShouldEmit 记账 ⇒ 在此补齐 Emitted，台账对每条发射都成立（分析 E4）。
            if (def.Dedup is null)
            {
                LogFactPolicy.NoteEmitted(msgId, LogValueText.SubjectOf(def.FactKeyFields, raw));
            }

            // 折叠键与事实键同源：声明了 dedup 的事实按 (msgId|subject) 分桶，不再靠可变正文。
            LogRepository.Write(
                level, category, moduleName, message, msgId,
                LogFactPolicy.CollapseKeyOf(def, keyPrefix, msgId, raw));
        }

        /// <summary>声明是否消费 <c>__changed</c>（唯一判定点为规则字段名）。</summary>
        private static bool NeedsChanged(LogMessageDef def)
        {
            foreach (var rule in def.LevelRules)
            {
                if (string.Equals(rule.Field, "__changed", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>按需注入 <c>__changed</c>（未消费 ⇒ 原样返回，零分配、零指纹推进）。</summary>
        private static IReadOnlyDictionary<string, object?>? WithChanged(
            LogMessageDef def, IReadOnlyDictionary<string, object?>? raw, LogFactPolicy.EmissionDecision decision)
        {
            if (!NeedsChanged(def)) return raw;

            var copy = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            if (raw is not null)
            {
                foreach (var pair in raw) copy[pair.Key] = pair.Value;
            }
            // 唯一写者：值来自 LogFactPolicy.Evaluate；未声明 shapeFields 的键按「恒变化」处理。
            copy["__changed"] = (decision.Applicable ? decision.Changed : true) ? "true" : "false";
            return copy;
        }

        /// <summary>
        /// 模板占位符 ≠ 调用点参数名时的唯一告警出口（ERR-09）。
        /// <para>未绑定 = 模板要、载荷没给：该条日志的字段值不可信 ⇒ 契约违例，首次即打 WARN 并登记。</para>
        /// <para>未引用 = 载荷给了、模板没写占位符：字段在**绑定期**即被丢弃（调用方以为写进去了）⇒ 同样是契约违例，
        /// 不再降级为 INFO。唯一合法例外是模板在消息定义里用 <c>carried</c> 逐字段显式声明
        /// （「恒定随行但故意不渲染」）；未声明的多余字段一律登记，不存在豁免表。</para>
        /// </summary>
        private static void ReportBindingMismatch(
            string msgId, string moduleName, string keyPrefix, LogTemplateBinding binding, string? payloadSample = null)
        {
            if (!binding.HasMismatch) return;

            var unbound = FormatBindingFieldNames(binding.Unbound);
            var unused = FormatBindingFieldNames(binding.Unused);

            PlaceholderFramework.Diagnostics.PlaceholderFrameworkDiagnosticContext.Record(
                "placeholder.log.template_binding_mismatch",
                new { msgId, keyPrefix, unbound = binding.Unbound, unused = binding.Unused });

            // 两本账各自计数（未绑定 / 未引用是两种处置），但**一次绑定错配只落一条正文**：
            // 同一 msgId 的两个列表在两条 WARN 里重复打印，且累计串随每次登记增长（R-08）。
            var unboundOccurrences = binding.Unbound.Count > 0
                ? LogContractViolations.Register(
                    LogContractViolationKind.PlaceholderUnbound, msgId, keyPrefix,
                    binding.Unbound, binding.Unused, GetCallerInfo, payloadSample)
                : 0;
            var unusedOccurrences = binding.Unused.Count > 0
                ? LogContractViolations.Register(
                    LogContractViolationKind.PayloadUnused, msgId, keyPrefix,
                    binding.Unbound, binding.Unused, GetCallerInfo, payloadSample)
                : 0;

            // 可见性对称（2026-11-30）：未绑定/未引用与模板缺失同级，**逐键首条降 DEBUG，末尾 summary 保留 WARN**。
            // 旧行为默认 ledger 档只登记不打印，导致「字段值静默错」是三类违约里唯一没有正文证据的一类；
            // 节流仍保留（每键首次一条，后续只计数），不因放开档位而放大日志。
            if (unboundOccurrences != 1 && unusedOccurrences != 1) return;

            var code = binding.Unbound.Count > 0
                ? (binding.Unused.Count > 0 ? "placeholder-unbound+payload-unused" : "placeholder-unbound")
                : "payload-unused";
            LogRepository.Write("DEBUG", "System", moduleName,
                ViolationHead(code, msgId, keyPrefix)
                + $"unbound=[{unbound}], unused=[{unused}], "
                + ViolationTail(0),
                // 折叠键含 msgId（2026-11-30）：旧键只到 keyPrefix，多个未绑定键会折叠成「同键打印 N 次」，
                // 谁缺了在正文里不可见；改为每 msgId 一个桶，保证「每键首条」可枚举。
                // 两本账（Unbound / Unused）各自计数不变，档案逐条保留。
                msgId: null, collapseKey: $"{LogContractViolations.Marker}|binding|{keyPrefix}|{msgId}");
        }

        private const int MaxReportedBindingFields = 8;
        private const int MaxBindingFieldNameChars = 80;
        private const int MaxViolationIdentityChars = 120;

        /// <summary>首现 WARN 的字段名单硬预算；完整名单仍写入违例账本与 Snapshot/AssertClean。</summary>
        private static string FormatBindingFieldNames(IReadOnlyList<string> names)
        {
            if (names.Count == 0) return string.Empty;

            var visible = names
                .Take(MaxReportedBindingFields)
                .Select(name => name.Length <= MaxBindingFieldNameChars
                    ? name
                    : name[..MaxBindingFieldNameChars] + "…")
                .ToArray();
            var text = string.Join(",", visible);
            if (names.Count > MaxReportedBindingFields)
                text += $",+{names.Count - MaxReportedBindingFields}-of-{names.Count}-more,snapshot=full";
            return text;
        }

        /// <summary>契约违规行的统一前缀（单一构造点：模板缺失与绑定错配共用，禁各拼一套）。</summary>
        private static string ViolationHead(string code, string msgId, string keyPrefix)
        {
            static string Bound(string value)
                => value.Length <= MaxViolationIdentityChars
                    ? value
                    : value[..MaxViolationIdentityChars] + "…(snapshot=full)";

            return $"[{LogContractViolations.Marker}] code={code} msgId='{Bound(msgId)}', keyPrefix='{Bound(keyPrefix)}', ";
        }

        /// <summary>契约违规行的统一尾串（累计口径单源；本键计数可选）。</summary>
        private static string ViolationTail(long perKeyOccurrences)
        {
            // 主日志只留短计数；调用点/载荷样本/完整修法由违例账本与 strict 异常快照承载，避免每键重复长路径。
            return perKeyOccurrences > 0
                ? $"occurrences={perKeyOccurrences}, total={LogContractViolations.Total}, keys={LogContractViolations.Count}"
                : $"total={LogContractViolations.Total}, keys={LogContractViolations.Count}";
        }

        public static bool Log(string msgId, string moduleName, string keyPrefix, string message)
        {
            if (!TryResolveMessage(msgId, moduleName, keyPrefix, out var msgDef, out var missingDefinition))
            {
                if (!missingDefinition) return false;

                // 同上：模板缺失只保留定位行（原文采样在模板登记后由正常路径落地）。
                return true;
            }

            if (RejectIllegalDefinition(msgDef, msgId, moduleName, keyPrefix)) return true;

            var level = LogLevelPolicy.Resolve(msgDef, null);
            if (!IsEmissionAllowed(level, msgDef.Category)) return true;

            // 预渲染文本同样走事实路由（dedup/aggregate/台账），不再只有 params 重载受声明约束。
            var decision = LogFactPolicy.Evaluate(msgDef, keyPrefix, msgId, null);
            Route(msgDef, moduleName, keyPrefix, msgId, null, level, CapPayload(msgId, message), decision);
            return true;
        }

        /// <summary>有界载荷样本（只列前 12 个字段，避免元日志自己变成大对象）。</summary>
        private static string? BuildPayloadSample(object? parameters)
        {
            if (parameters is null) return null;
            if (parameters is string text) return "message=" + text;

            var payload = LogPayloadBinder.Bind(parameters);
            if (payload.Text.Count == 0) return null;

            var pairs = payload.Text
                .Where(static pair => pair.Value is not null)
                .Take(12)
                .Select(static pair => $"{pair.Key}={pair.Value}");
            var sample = string.Join("; ", pairs);
            return string.IsNullOrWhiteSpace(sample) ? null : sample;
        }

        /// <summary>计数合同：完整明细数组的长度必须等于计数字段（只登记，不阻断日志主路径）。</summary>
        private static void ValidateCountContract(
            LogMessageDef definition, string msgId, string keyPrefix, IReadOnlyDictionary<string, object?> raw)
        {
            var contract = definition.CountContract;
            if (contract is null) return;
            if (!raw.TryGetValue(contract.CountField, out var countValue)) return;
            if (!raw.TryGetValue(contract.ItemsField, out var itemsValue)) return;
            if (itemsValue is string || itemsValue is null) return;
            if (itemsValue is not System.Collections.IEnumerable items) return;

            if (!TryToInt(countValue, out var count)) return;

            var length = 0;
            foreach (var _ in items) length++;
            if (length == count) return;

            var occurrences = LogConsistencyViolations.Register(
                "count-mismatch", msgId, $"{contract.CountField}={count}, {contract.ItemsField}.Length={length}", keyPrefix);
            if (occurrences == 1 && InlineMeta)
            {
                LogRepository.Write("WARN", "System", "LogConsistency",
                    $"[{LogConsistencyViolations.Marker}] code=count-mismatch msgId='{msgId}', keyPrefix='{keyPrefix}', "
                    + $"{contract.CountField}={count} 但 {contract.ItemsField}.Length={length}",
                    msgId: null, collapseKey: $"{LogConsistencyViolations.Marker}|count-mismatch|{keyPrefix}");
            }
        }

        private static bool TryToInt(object? value, out int result)
        {
            result = 0;
            if (value is null) return false;
            if (value is int number) { result = number; return true; }
            if (value is long longNumber && longNumber is >= int.MinValue and <= int.MaxValue)
            {
                result = (int)longNumber;
                return true;
            }
            return int.TryParse(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture), out result);
        }

        /// <summary>大对象/多行载荷外置；主行只留预览与 artifact 引用（证据不丢）。</summary>
        private static string ArtifactAwareCap(LogMessageDef definition, string msgId, string message)
        {
            var policy = definition.ArtifactPolicy;
            var threshold = policy?.MaxChars ?? MaxMessageChars;
            var onNewline = policy?.OnNewline ?? true;
            var hasNewline = onNewline && message.IndexOf('\n') >= 0;

            if (message.Length <= threshold && !hasNewline) return message;

            var artifact = LogArtifactStore.TryWrite(msgId, message, LogContext.Current?.TraceId);
            if (artifact is null) return CapPayload(msgId, message);

            var preview = message.Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (preview.Length > 240) preview = preview[..240] + "…";

            return $"{preview} | artifactRef={artifact.Reference}, bytes={artifact.Bytes}, "
                + $"lines={artifact.Lines}, sha256={artifact.Fingerprint}";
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
            if (!TryResolveMessage(msgId, ModuleName, KeyPrefix, out var msgDef, out _,
                    new { payload = resolvedValue })) return;

            if (RejectIllegalDefinition(msgDef, msgId, ModuleName, KeyPrefix)) return;

            // ★ 成本前置：解析参数/模板之前先过级别与类别（否则每批占位符都要反序列化一次 payload）。
            if (!IsEmissionAllowed(LogLevelPolicy.MaxLevel(msgDef), msgDef.Category)) return;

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

            var payload = parameters is null
                ? LogPayload.Empty
                : LogPayloadBinder.FromTextDictionary(parameters);
            var decision = LogFactPolicy.Evaluate(msgDef, KeyPrefix, msgId, payload.Raw);
            var level = LogLevelPolicy.Resolve(msgDef, WithChanged(msgDef, payload.Raw, decision));
            if (!IsEmissionAllowed(level, msgDef.Category)) return;

            var binding = LogTemplateBinder.Bind(
                msgDef.Template, parameters, msgDef.CarriedFields, msgDef.OptionalPlaceholders);
            ValidateCountContract(msgDef, msgId, KeyPrefix, payload.Raw);
            ReportBindingMismatch(msgId, ModuleName, KeyPrefix, binding, BuildPayloadSample(parameters));

            if (binding.Unbound.Count > 0 &&
                string.Equals(msgDef.UnboundPolicy, "suppress", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var message = ArtifactAwareCap(msgDef, msgId, binding.Message);
            Route(msgDef, ModuleName, KeyPrefix, msgId, payload.Raw, level, message, decision);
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
