using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Common.Diagnostics;

namespace Common.PlaceholderFramework.Core
{
    /// <summary>
    /// 分段字段的父子契约（声明在消息定义的 <c>fieldContract</c> 节点，单一来源）。
    /// <para>为什么必须有：<c>compose.segments</c> 的四个子段发生在 <see cref="Total"/> 所指的父段内部，
    /// 却被并列输出，读者把「分段」逐项相加得到帧长的 1.87–1.93 倍（2026-11-14 实测：gen4 3985.46 对 7700.74）。
    /// 契约把「可加的互斥段」与「父段内部的子段」分开，并要求子段在正文里以 <c>父段.子段</c> 形态出现——
    /// 于是按 <c>\w+Ms=</c> 的机械求和**取不到子段**，「相加」在结构上不成立（不是靠一句注释）。</para>
    /// </summary>
    public sealed class LogFieldContract
    {
        /// <summary>总量字段（= 互斥段之和；不得参与任何求和的被加项）。</summary>
        public string? Total { get; init; }

        /// <summary>互斥段（可加；加总和 = 总量 − 派生余量）。</summary>
        public IReadOnlyList<string> Exclusive { get; init; } = Array.Empty<string>();

        /// <summary>派生余量（总量减互斥段得到的差，不是独立测量，求和时不得再加）。</summary>
        public IReadOnlyList<string> Derived { get; init; } = Array.Empty<string>();

        /// <summary>父段内部的子段：子段名 → 父段名（同一父段可挂多个子段）。</summary>
        public IReadOnlyDictionary<string, string> Nested { get; init; } =
            new Dictionary<string, string>(StringComparer.Ordinal);
    }

    /// <summary>结果级级别规则（声明式；首条命中，未命中回退词表 level）。</summary>
    public sealed class LogLevelRule
    {
        public string Field { get; init; } = string.Empty;
        public string Op { get; init; } = string.Empty;
        public IReadOnlyList<string> Values { get; init; } = Array.Empty<string>();
        public string Level { get; init; } = string.Empty;
    }

    /// <summary>明细去重契约：同一事实下按这些字段组合只保留首样本。</summary>
    public sealed class LogDedupContract
    {
        public IReadOnlyList<string> Fields { get; init; } = Array.Empty<string>();
        public int WindowMs { get; init; }
    }

    /// <summary>计数合同：完整明细数组与计数字段必须相等。</summary>
    public sealed class LogCountContract
    {
        public string CountField { get; init; } = string.Empty;
        public string ItemsField { get; init; } = string.Empty;
    }

    /// <summary>大对象外置策略。</summary>
    public sealed class LogArtifactPolicy
    {
        public int MaxChars { get; init; } = 1024;
        public bool OnNewline { get; init; } = true;
    }

    public class LogMessageDef
    {
        public string? Level { get; set; }
        public string? Category { get; set; }
        public string? Template { get; set; }

        /// <summary>模板显式声明「恒定随行但故意不渲染」的字段（<c>carried</c>）：显式声明才放过，默认一律按契约违例处理。</summary>
        public IReadOnlyList<string> CarriedFields { get; set; } = Array.Empty<string>();

        /// <summary>分段字段的父子契约（可选；见 <see cref="LogFieldContract"/>）。</summary>
        public LogFieldContract? FieldContract { get; set; }

        /// <summary>消息角色：fact.terminal / fact.detail / fact.summary / meta.contract / debug（缺省不参与事实管线）。</summary>
        public string? Role { get; set; }

        /// <summary>结果级级别规则（空 ⇒ 完全按 <see cref="Level"/>）。</summary>
        public IReadOnlyList<LogLevelRule> LevelRules { get; set; } = Array.Empty<LogLevelRule>();

        /// <summary>模板占位符中必须由载荷提供的部分；缺省 = 模板全部占位符。</summary>
        public IReadOnlyList<string> RequiredPlaceholders { get; set; } = Array.Empty<string>();

        /// <summary>允许缺省的占位符（缺值渲染 absent，不登记 unbound）。</summary>
        public IReadOnlyList<string> OptionalPlaceholders { get; set; } = Array.Empty<string>();

        /// <summary>事实键字段（同一对象/同一根因稳定；用于 factRef）。</summary>
        public IReadOnlyList<string> FactKeyFields { get; set; } = Array.Empty<string>();

        /// <summary>内容变化字段；空 = 比较完整排序载荷。与 FactKeyFields（主体身份）正交，且不得重复主体字段。</summary>
        public IReadOnlyList<string> ChangeFields { get; set; } = Array.Empty<string>();

        /// <summary>
        /// 形状字段（参与「是否新事实」判定）：非空 ⇒ 本键由 <c>shapeFields + heartbeatMs</c> 判定，
        /// 发射点不再自带指纹/毫秒。迁移期 <see cref="ChangeFields"/> 是其别名（缺省回落）。
        /// </summary>
        public IReadOnlyList<string> ShapeFields { get; set; } = Array.Empty<string>();

        /// <summary>测量值字段：只进正文/artifact，永不参与发射判定（与 shape 互斥）。</summary>
        public IReadOnlyList<string> SampleFields { get; set; } = Array.Empty<string>();

        /// <summary>形状未变时的兜底心跳（毫秒；0 = 纯「形状变化才发」）。</summary>
        public int HeartbeatMs { get; set; }

        /// <summary>形状变化时也必须守住的最小间隔（毫秒；0 = 变化即发）。</summary>
        public int MinIntervalMs { get; set; }

        /// <summary>本消息作为摘要时覆盖的明细 msgId（静态门禁用）。</summary>
        public IReadOnlyList<string> SummaryOf { get; set; } = Array.Empty<string>();

        /// <summary>明细去重声明（与 LogFactScope 同源）。</summary>
        public LogDedupContract? Dedup { get; set; }

        /// <summary>聚合声明（G1；与 <see cref="Dedup"/> 互斥）。</summary>
        public LogAggregateContract? Aggregate { get; set; }

        /// <summary>计数一致性声明。</summary>
        public LogCountContract? CountContract { get; set; }

        /// <summary>大对象外置声明。</summary>
        public LogArtifactPolicy? ArtifactPolicy { get; set; }

        /// <summary>未绑定策略：suppress（默认，抑制业务行）| render（保留 {x:unbound}）。</summary>
        public string? UnboundPolicy { get; set; }
    }


    /// <summary>一条被拒绝的词表条目（加载期结构事实；strict 模式下用于启动失败）。</summary>
    /// <param name="MsgId">条目键（整册不可用时为 <c>&lt;vocabulary&gt;</c>）。</param>
    /// <param name="Reason">拒绝原因（Validate 的稳定原因码）。</param>
    public sealed record VocabularyRejection(string MsgId, string Reason);

    /// <summary>一次词表加载结果（单一出口：Accepted / Rejected / File）。</summary>
    /// <param name="Accepted">成功条目数。</param>
    /// <param name="Rejected">被拒绝条目（逐条可见，不连坐整册）。</param>
    /// <param name="File">词表文件路径。</param>
    public sealed record VocabularyLoadResult(
        int Accepted, IReadOnlyList<VocabularyRejection> Rejected, string File)
    {
        /// <summary>是否存在被拒绝条目。</summary>
        public bool HasRejected => Rejected.Count > 0;
    }

    public class LogMessageLoader
    {
        private static readonly Regex PlaceholderRx =
            new(@"\{(\w+)\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private Dictionary<string, LogMessageDef>? _messages;
        private readonly object _loadLock = new();
        private bool _initialized;
        private string? _jsonFilePath;
        private Action<string>? _onError;
        private VocabularyLoadResult? _lastLoad;

        public string? JsonFilePath => _jsonFilePath;

        /// <summary>最近一次加载结果（strict 启动判定与门禁复算的唯一读取面）。</summary>
        public VocabularyLoadResult? LastLoad => Volatile.Read(ref _lastLoad);

        public void Initialize(string jsonFilePath, Action<string>? onError = null)
        {
            if (string.IsNullOrEmpty(jsonFilePath))
                throw new ArgumentNullException(nameof(jsonFilePath));
            if (!File.Exists(jsonFilePath))
                throw new FileNotFoundException($"Log messages JSON not found: {jsonFilePath}");

            _jsonFilePath = jsonFilePath;
            _onError = onError;

            lock (_loadLock)
            {
                LoadInternal();
            }
        }

        public void Reload()
        {
            if (_jsonFilePath == null) return;

            lock (_loadLock)
            {
                LoadInternal();
            }
        }

        private void LoadInternal()
        {
            try
            {
                var json = File.ReadAllText(_jsonFilePath!);
                using var doc = JsonDocument.Parse(json);

                if (!doc.RootElement.TryGetProperty("messages", out var messagesNode)
                    || messagesNode.ValueKind != JsonValueKind.Object)
                {
                    _onError?.Invoke(
                        $"[LogMessageLoader] 词表缺少 messages 对象，整册不可用: file='{_jsonFilePath}'");
                    Volatile.Write(ref _lastLoad, new VocabularyLoadResult(
                        0,
                        new[] { new VocabularyRejection("<vocabulary>", "missing-messages-object") },
                        _jsonFilePath!));
                    PublishIfNull();
                    _initialized = true;
                    return;
                }

                var messages = new Dictionary<string, LogMessageDef>();
                var rejected = new List<VocabularyRejection>();
                var skipped = 0;

                foreach (var prop in messagesNode.EnumerateObject())
                {
                    // 逐条校验：单条坏数据只让该条失效，绝不连坐整册（F9）。
                    var reason = Validate(prop.Name, prop.Value, out var def);
                    if (reason != null)
                    {
                        skipped++;
                        rejected.Add(new VocabularyRejection(prop.Name, reason));
                        continue;
                    }

                    messages[prop.Name] = def!;
                }

                Volatile.Write(ref _messages, messages);
                // 聚合契约登记到 BasicMethod 原语（唯一来源仍为本 JSON；设备面在 BasicMethod 同层消费）。
                foreach (var pair in messages)
                {
                    if (pair.Value.Aggregate is { } aggregate)
                        Common.Diagnostics.LogAggregatePolicy.Declare(pair.Key, aggregate);
                }
                _initialized = true;
                // 词表来源留痕（单一生成链的锚点）：文件、条数、坏条目、装载次数、文件 mtime。
                // 与程序集构建时间并排后，可直接判定「跑的是旧二进制 + 新词表」这类漂移。
                LogVocabularyFacts.Record(_jsonFilePath!, messages.Count, skipped);
                Volatile.Write(ref _lastLoad, new VocabularyLoadResult(
                    messages.Count, rejected.ToArray(), _jsonFilePath!));

                if (skipped > 0)
                {
                    // 坏条目按册聚合成一条（明细封顶 8 条，逐条仍保留在 LastLoad.Rejected）：
                    // 逐条 ERROR 在合并词表重复加载时会把启动日志淹没。
                    const int detailLimit = 8;
                    var details = new StringBuilder();
                    for (var i = 0; i < rejected.Count && i < detailLimit; i++)
                    {
                        if (details.Length > 0) details.Append(" | ");
                        details.Append(rejected[i].MsgId).Append(": ").Append(rejected[i].Reason);
                    }
                    if (rejected.Count > detailLimit) details.Append(" | …");
                    _onError?.Invoke(
                        $"[LogMessageLoader] 词表加载完成（存在坏条目但未连坐）: file='{_jsonFilePath}', 有效={messages.Count}, 跳过={skipped}, details={details}");
                }
            }
            catch (Exception ex)
            {
                _onError?.Invoke($"[LogMessageLoader] Failed to initialize from '{_jsonFilePath}': {ex.Message}");
                Volatile.Write(ref _lastLoad, new VocabularyLoadResult(
                    0,
                    new[] { new VocabularyRejection("<vocabulary>", ex.Message) },
                    _jsonFilePath ?? string.Empty));
                PublishIfNull();
                _initialized = true;
            }
        }

        /// <summary>单条定义校验：level/category/template 均为非空字符串，且 <c>carried</c> / <c>fieldContract</c> 自洽；返回 null 表示合法。</summary>
        private static string? Validate(string msgId, JsonElement msg, out LogMessageDef? def)
        {
            def = null;
            if (msg.ValueKind != JsonValueKind.Object) return "条目不是 JSON 对象";

            if (!TryReadNonEmptyString(msg, "level", out var level)) return "缺 level（或不是非空字符串）";
            if (!TryReadNonEmptyString(msg, "category", out var category)) return "缺 category（或不是非空字符串）";
            if (!TryReadNonEmptyString(msg, "template", out var template)) return "缺 template（或不是非空字符串）";

            var placeholders = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match match in PlaceholderRx.Matches(template)) placeholders.Add(match.Groups[1].Value);

            var carriedReason = ReadCarried(msg, placeholders, out var carried);
            if (carriedReason != null) return carriedReason;

            var contractReason = ReadFieldContract(msg, template, placeholders, out var contract);
            if (contractReason != null) return contractReason;

            var levelRulesReason = ReadLevelRules(msg, out var levelRules);
            if (levelRulesReason != null) return levelRulesReason;

            var placeholderReason = ReadPlaceholderContract(msg, placeholders, out var required, out var optional);
            if (placeholderReason != null) return placeholderReason;

            var factKeyReason = ReadStringArray(msg, "factKey", out var factKey);
            if (factKeyReason != null) return factKeyReason;

            var changeFieldsReason = ReadStringArray(msg, "changeFields", out var changeFields);
            if (changeFieldsReason != null) return changeFieldsReason;
            var availableFields = new HashSet<string>(placeholders, StringComparer.Ordinal);
            availableFields.UnionWith(carried);
            var unknownChangeField = changeFields.FirstOrDefault(field => !availableFields.Contains(field));
            if (unknownChangeField is not null)
                return $"changeFields 含未在模板/carried 声明的字段: {unknownChangeField}";
            var identityInChangeFields = changeFields.FirstOrDefault(field => factKey.Contains(field, StringComparer.Ordinal));
            if (identityInChangeFields is not null)
                return $"changeFields 不得重复 factKey 主体字段: {identityInChangeFields}";

            var shapeReason = ReadStringArray(msg, "shapeFields", out var shapeFields);
            if (shapeReason != null) return shapeReason;
            var sampleReason = ReadStringArray(msg, "sampleFields", out var sampleFields);
            if (sampleReason != null) return sampleReason;

            if (shapeFields.Count == 0)
            {
                // 迁移期：changeFields 是 shapeFields 的别名（缺省回落），旧词表零改动。
                shapeFields = changeFields;
            }
            else if (changeFields.Count > 0 && !shapeFields.SequenceEqual(changeFields, StringComparer.Ordinal))
            {
                return "changeFields 与 shapeFields 同时声明时必须全等（迁移别名只允许相等）";
            }

            var unknownShapeField = shapeFields.FirstOrDefault(field => !availableFields.Contains(field));
            if (unknownShapeField is not null)
                return $"shapeFields 含未在模板/carried 声明的字段: {unknownShapeField}";
            var identityInShapeFields = shapeFields.FirstOrDefault(field => factKey.Contains(field, StringComparer.Ordinal));
            if (identityInShapeFields is not null)
                return $"shapeFields 不得重复 factKey 主体字段: {identityInShapeFields}";
            var unknownSampleField = sampleFields.FirstOrDefault(field => !availableFields.Contains(field));
            if (unknownSampleField is not null)
                return $"sampleFields 含未在模板/carried 声明的字段: {unknownSampleField}";
            var shapeSampleOverlap = shapeFields.FirstOrDefault(field => sampleFields.Contains(field, StringComparer.Ordinal));
            if (shapeSampleOverlap is not null)
                return $"shapeFields 与 sampleFields 重叠（同一字段不能既判定又只测量）: {shapeSampleOverlap}";

            var heartbeatReason = ReadNonNegativeInt(msg, "heartbeatMs", out var heartbeatMs);
            if (heartbeatReason != null) return heartbeatReason;
            // 周期打印禁令：心动兜底不参与判定（声明值只作语法校验，运行期恒 0）。
            heartbeatMs = 0;
            var minIntervalReason = ReadNonNegativeInt(msg, "minIntervalMs", out var minIntervalMs);
            if (minIntervalReason != null) return minIntervalReason;
            if (heartbeatMs > 0 && shapeFields.Count == 0)
                return "heartbeatMs 需要非空 shapeFields（无形状则心跳没有判定主体）";

            var summaryReason = ReadStringArray(msg, "summaryOf", out var summaryOf);
            if (summaryReason != null) return summaryReason;
            if (summaryOf.Contains(msgId, StringComparer.Ordinal))
                return "summaryOf 不得包含自身";

            var dedupReason = ReadDedup(msg, out var dedup);
            if (dedupReason != null) return dedupReason;
            if (shapeFields.Count > 0 && dedup is not null)
                return "shapeFields 与 dedup 同时声明（同一键只允许一个判定体：形状驱动 或 事实去重）";

            var aggregateReason = ReadAggregate(msg, out var aggregate);
            if (aggregateReason != null) return aggregateReason;

            var countReason = ReadCountContract(msg, out var countContract);
            if (countReason != null) return countReason;

            var artifactReason = ReadArtifactPolicy(msg, out var artifactPolicy);
            if (artifactReason != null) return artifactReason;

            var role = ReadOptionalString(msg, "role");
            if (role != null && role is not ("fact.terminal" or "fact.detail" or "fact.summary" or "meta.contract" or "debug"))
                return $"role 非法: '{role}'（封闭集：fact.terminal/fact.detail/fact.summary/meta.contract/debug）";
            if (role == "fact.terminal" && factKey.Count == 0)
                return "role=fact.terminal 必须声明非空 factKey";

            var unboundPolicy = ReadOptionalString(msg, "unboundPolicy");
            if (unboundPolicy != null && unboundPolicy is not ("suppress" or "render"))
                return $"unboundPolicy 非法: '{unboundPolicy}'（suppress|render）";

            if (dedup is not null && aggregate is not null)
                return "dedup 与 aggregate 同时声明（互斥：一次/限频 vs 聚合）";
            if (aggregate is not null && role == "fact.terminal")
                return "role=fact.terminal 禁止 aggregate（结论行必须每次可见）";

            def = new LogMessageDef
            {
                Level = level,
                Category = category,
                Template = template,
                CarriedFields = carried,
                FieldContract = contract,
                Role = role,
                LevelRules = levelRules,
                RequiredPlaceholders = required,
                OptionalPlaceholders = optional,
                FactKeyFields = factKey,
                ChangeFields = changeFields,
                ShapeFields = shapeFields,
                SampleFields = sampleFields,
                HeartbeatMs = heartbeatMs,
                MinIntervalMs = minIntervalMs,
                SummaryOf = summaryOf,
                Dedup = dedup,
                Aggregate = aggregate,
                CountContract = countContract,
                ArtifactPolicy = artifactPolicy,
                UnboundPolicy = unboundPolicy,
            };
            return null;
        }

        /// <summary>
        /// <c>carried</c>：模板显式声明「字段恒定随行、但故意不写占位符」。
        /// <para>唯一合法性判据 = 声明与模板不矛盾（已渲染的字段不得再声明为 carried）；
        /// 未声明的多余字段一律由绑定期登记为契约违例，不存在默认放过。</para>
        /// </summary>
        private static string? ReadCarried(
            JsonElement msg, HashSet<string> placeholders, out IReadOnlyList<string> carried)
        {
            carried = Array.Empty<string>();
            if (!msg.TryGetProperty("carried", out var node) || node.ValueKind == JsonValueKind.Null)
                return null;
            if (node.ValueKind != JsonValueKind.Array) return "carried 不是数组";

            var list = new List<string>();
            foreach (var item in node.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
                    return "carried 含非非空字符串项";
                var key = item.GetString()!;
                if (placeholders.Contains(key))
                    return $"carried 声明了已渲染字段 '{key}'（声明与模板矛盾：要丢弃的字段不可能被渲染）";
                if (list.Contains(key, StringComparer.Ordinal))
                    return $"carried 重复声明 '{key}'";
                list.Add(key);
            }

            carried = list;
            return null;
        }

        /// <summary>
        /// <c>fieldContract</c>：分段父子关系的声明式契约（见 <see cref="LogFieldContract"/>）。
        /// <para>结构判据（任一不满足即该条失效）：总量/互斥段/派生量/子段都必须出现在模板占位符里；
        /// 总量与子段不得混进互斥段（否则求和仍会重复计数）；每个子段在正文里的字段名必须是
        /// <c>父段.子段</c>（这样按 <c>\w+Ms=</c> 的求和取不到子段）；契约一旦声明，
        /// 所有以 <c>Ms</c> 结尾的占位符都必须被归类（禁止留一个「看起来可加」的野字段）。</para>
        /// </summary>
        private static string? ReadFieldContract(
            JsonElement msg, string template, HashSet<string> placeholders, out LogFieldContract? contract)
        {
            contract = null;
            if (!msg.TryGetProperty("fieldContract", out var node) || node.ValueKind == JsonValueKind.Null)
                return null;
            if (node.ValueKind != JsonValueKind.Object) return "fieldContract 不是对象";

            string? total = null;
            if (node.TryGetProperty("total", out var totalNode) && totalNode.ValueKind != JsonValueKind.Null)
            {
                if (totalNode.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(totalNode.GetString()))
                    return "fieldContract.total 不是非空字符串";
                total = totalNode.GetString();
                if (!placeholders.Contains(total))
                    return $"fieldContract.total '{total}' 不在模板占位符里";
            }

            var reason = ReadStringArray(node, "exclusive", out var exclusive);
            if (reason != null) return reason;
            reason = ReadStringArray(node, "derived", out var derived);
            if (reason != null) return reason;

            var nested = new Dictionary<string, string>(StringComparer.Ordinal);
            if (node.TryGetProperty("nested", out var nestedNode) && nestedNode.ValueKind != JsonValueKind.Null)
            {
                if (nestedNode.ValueKind != JsonValueKind.Object) return "fieldContract.nested 不是对象";
                foreach (var pair in nestedNode.EnumerateObject())
                {
                    if (pair.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(pair.Value.GetString()))
                        return $"fieldContract.nested['{pair.Name}'] 不是非空字符串";
                    var parent = pair.Value.GetString()!;
                    if (!placeholders.Contains(pair.Name))
                        return $"fieldContract.nested 子段 '{pair.Name}' 不在模板占位符里";
                    if (!placeholders.Contains(parent))
                        return $"fieldContract.nested 父段 '{parent}' 不在模板占位符里";
                    if (!template.Contains(parent + "." + pair.Name + "={" + pair.Name + "}", StringComparison.Ordinal))
                        return $"子段 '{pair.Name}' 未以 '{parent}.{pair.Name}={{{pair.Name}}}' 形态出现（父子关系必须在字段名上成立）";
                    nested[pair.Name] = parent;
                }
            }

            foreach (var name in exclusive)
            {
                if (!placeholders.Contains(name))
                    return $"fieldContract.exclusive 成员 '{name}' 不在模板占位符里";
                if (nested.ContainsKey(name))
                    return $"'{name}' 同时是互斥段与子段（父子关系会被相加抹平）";
                if (string.Equals(name, total, StringComparison.Ordinal))
                    return $"'{name}' 同时是总量与互斥段（会把总量算进分段之和）";
            }

            foreach (var name in derived)
            {
                if (!placeholders.Contains(name)) return $"fieldContract.derived 成员 '{name}' 不在模板占位符里";
                if (exclusive.Contains(name, StringComparer.Ordinal))
                    return $"'{name}' 同时是互斥段与派生量（求和会重复计一次余量）";
                if (nested.ContainsKey(name)) return $"'{name}' 同时是派生量与子段";
            }

            foreach (var name in nested.Values)
            {
                if (!exclusive.Contains(name, StringComparer.Ordinal))
                    return $"父段 '{name}' 不在互斥段里（父段必须自己占一个可加位置）";
            }

            foreach (var placeholder in placeholders)
            {
                if (!placeholder.EndsWith("Ms", StringComparison.Ordinal)) continue;
                if (string.Equals(placeholder, total, StringComparison.Ordinal)) continue;
                if (nested.ContainsKey(placeholder)) continue;
                if (exclusive.Contains(placeholder, StringComparer.Ordinal)) continue;
                if (derived.Contains(placeholder, StringComparer.Ordinal)) continue;
                return $"字段 '{placeholder}' 未在 fieldContract 归类（禁留可加的野字段）";
            }

            contract = new LogFieldContract
            {
                Total = total,
                Exclusive = exclusive,
                Derived = derived,
                Nested = nested,
            };
            return null;
        }

        private static string? ReadLevelRules(JsonElement msg, out IReadOnlyList<LogLevelRule> rules)
        {
            rules = Array.Empty<LogLevelRule>();
            if (!msg.TryGetProperty("levelRules", out var node) || node.ValueKind == JsonValueKind.Null)
                return null;
            if (node.ValueKind != JsonValueKind.Array) return "levelRules 不是数组";

            var list = new List<LogLevelRule>();
            foreach (var item in node.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) return "levelRules 含非对象项";
                if (!TryReadNonEmptyString(item, "field", out var field)) return "levelRules.field 缺失";
                if (!TryReadNonEmptyString(item, "op", out var op)) return "levelRules.op 缺失";
                if (op is not ("eq" or "in" or "prefix")) return $"levelRules.op 非法: '{op}'";
                if (!TryReadNonEmptyString(item, "level", out var level)) return "levelRules.level 缺失";
                if (LogLevelPolicy.Rank(level) == 2 && !string.Equals(level, "Info", StringComparison.OrdinalIgnoreCase))
                    return $"levelRules.level 非法: '{level}'";

                var valuesReason = ReadStringArray(item, "values", out var values);
                if (valuesReason != null) return valuesReason;
                if (values.Count == 0) return "levelRules.values 不得为空";
                if (op == "eq" && values.Count != 1) return "levelRules.op=eq 只接受一个 value";

                list.Add(new LogLevelRule { Field = field, Op = op, Values = values, Level = level });
            }

            rules = list;
            return null;
        }

        private static string? ReadPlaceholderContract(
            JsonElement msg, HashSet<string> placeholders,
            out IReadOnlyList<string> required, out IReadOnlyList<string> optional)
        {
            var requiredReason = ReadStringArray(msg, "requiredPlaceholders", out var requiredRead);
            if (requiredReason != null)
            {
                required = Array.Empty<string>();
                optional = Array.Empty<string>();
                return requiredReason;
            }
            var optionalReason = ReadStringArray(msg, "optionalPlaceholders", out var optionalRead);
            if (optionalReason != null)
            {
                required = requiredRead;
                optional = Array.Empty<string>();
                return optionalReason;
            }

            foreach (var name in requiredRead)
            {
                if (!placeholders.Contains(name)) { required = requiredRead; optional = optionalRead; return $"requiredPlaceholders 成员 '{name}' 不在模板占位符里"; }
                if (optionalRead.Contains(name, StringComparer.Ordinal)) { required = requiredRead; optional = optionalRead; return $"'{name}' 同时是 required 与 optional"; }
            }
            foreach (var name in optionalRead)
            {
                if (!placeholders.Contains(name)) { required = requiredRead; optional = optionalRead; return $"optionalPlaceholders 成员 '{name}' 不在模板占位符里"; }
            }

            required = requiredRead;
            optional = optionalRead;
            if (required.Count == 0)
            {
                var optionalLocal = optionalRead;
                required = placeholders.Where(name => !optionalLocal.Contains(name, StringComparer.Ordinal))
                    .OrderBy(static name => name, StringComparer.Ordinal).ToArray();
            }

            return null;
        }

        private static string? ReadStringArray(JsonElement node, string name, out IReadOnlyList<string> values)
        {
            values = Array.Empty<string>();
            if (!node.TryGetProperty(name, out var array) || array.ValueKind == JsonValueKind.Null) return null;
            if (array.ValueKind != JsonValueKind.Array) return $"{name} 不是数组";

            var list = new List<string>();
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
                    return $"{name} 含非非空字符串项";
                list.Add(item.GetString()!);
            }

            values = list;
            return null;
        }

        private static string? ReadDedup(JsonElement msg, out LogDedupContract? dedup)
        {
            dedup = null;
            if (!msg.TryGetProperty("dedup", out var node) || node.ValueKind == JsonValueKind.Null)
                return null;
            if (node.ValueKind != JsonValueKind.Object) return "dedup 不是对象";

            var fieldsReason = ReadStringArray(node, "fields", out var fields);
            if (fieldsReason != null) return fieldsReason;
            if (fields.Count == 0) return "dedup.fields 不得为空";

            var windowMs = 0;
            if (node.TryGetProperty("windowMs", out var windowNode) && windowNode.ValueKind != JsonValueKind.Null)
            {
                if (!windowNode.TryGetInt32(out windowMs) || windowMs < 0) return "dedup.windowMs 必须是非负整数";
            }

            // 周期打印禁令：去重窗口不参与运行期判定（恒按「一次性」处理）。
            windowMs = 0;

            dedup = new LogDedupContract { Fields = fields, WindowMs = windowMs };
            return null;
        }

        private static string? ReadAggregate(JsonElement msg, out LogAggregateContract? aggregate)
        {
            aggregate = null;
            if (!msg.TryGetProperty("aggregate", out var node) || node.ValueKind == JsonValueKind.Null)
                return null;
            if (node.ValueKind != JsonValueKind.Object) return "aggregate 不是对象";

            var windowMs = 1000;
            if (node.TryGetProperty("windowMs", out var windowNode) && windowNode.ValueKind != JsonValueKind.Null)
            {
                if (!windowNode.TryGetInt32(out windowMs) || windowMs <= 0)
                    return "aggregate.windowMs 必须是正整数（窗口是聚合刷新判据）";
            }

            // 周期打印禁令：聚合不再按时间窗口刷新（只在显式 FlushAll / 进程退场收口）。
            windowMs = 0;

            var samples = 3;
            if (node.TryGetProperty("samples", out var samplesNode) && samplesNode.ValueKind != JsonValueKind.Null)
            {
                if (!samplesNode.TryGetInt32(out samples) || samples < 0)
                    return "aggregate.samples 必须是非负整数";
            }

            var distinctReason = ReadStringArray(node, "distinct", out var distinct);
            if (distinctReason != null) return distinctReason;

            var artifact = true;
            if (node.TryGetProperty("artifact", out var artifactNode) && artifactNode.ValueKind != JsonValueKind.Null)
            {
                if (artifactNode.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    return "aggregate.artifact 必须是布尔";
                artifact = artifactNode.GetBoolean();
            }

            // 聚合不得丢可判明细：既不落 artifact 又不留样本 ⇒ 只剩 count，不可复算。
            if (!artifact && samples == 0)
                return "aggregate 不得同时 artifact=false 且 samples=0（聚合不得丢可判明细）";

            aggregate = new LogAggregateContract
            {
                WindowMs = windowMs,
                Samples = samples,
                Distinct = distinct,
                Artifact = artifact,
            };
            return null;
        }

        private static string? ReadCountContract(JsonElement msg, out LogCountContract? contract)
        {
            contract = null;
            if (!msg.TryGetProperty("countContract", out var node) || node.ValueKind == JsonValueKind.Null)
                return null;
            if (node.ValueKind != JsonValueKind.Object) return "countContract 不是对象";
            if (!TryReadNonEmptyString(node, "countField", out var countField)) return "countContract.countField 缺失";
            if (!TryReadNonEmptyString(node, "itemsField", out var itemsField)) return "countContract.itemsField 缺失";
            contract = new LogCountContract { CountField = countField, ItemsField = itemsField };
            return null;
        }

        private static string? ReadArtifactPolicy(JsonElement msg, out LogArtifactPolicy? policy)
        {
            policy = null;
            if (!msg.TryGetProperty("artifactPolicy", out var node) || node.ValueKind == JsonValueKind.Null)
                return null;
            if (node.ValueKind != JsonValueKind.Object) return "artifactPolicy 不是对象";

            var maxChars = 1024;
            if (node.TryGetProperty("maxChars", out var maxNode) && maxNode.ValueKind != JsonValueKind.Null)
            {
                if (!maxNode.TryGetInt32(out maxChars) || maxChars <= 0) return "artifactPolicy.maxChars 必须是正整数";
            }

            var onNewline = true;
            if (node.TryGetProperty("onNewline", out var newlineNode) && newlineNode.ValueKind != JsonValueKind.Null)
            {
                if (newlineNode.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    return "artifactPolicy.onNewline 必须是布尔";
                onNewline = newlineNode.GetBoolean();
            }

            policy = new LogArtifactPolicy { MaxChars = maxChars, OnNewline = onNewline };
            return null;
        }

        private static string? ReadOptionalString(JsonElement msg, string name)
        {
            if (!msg.TryGetProperty(name, out var node) || node.ValueKind == JsonValueKind.Null) return null;
            if (node.ValueKind != JsonValueKind.String) return $"{name} 不是字符串";
            var text = node.GetString();
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }

        private static string? ReadNonNegativeInt(JsonElement msg, string name, out int value)
        {
            value = 0;
            if (!msg.TryGetProperty(name, out var node) || node.ValueKind == JsonValueKind.Null) return null;
            if (node.ValueKind != JsonValueKind.Number || !node.TryGetInt32(out value) || value < 0)
                return $"{name} 必须是非负整数";
            return null;
        }

        private static bool TryReadNonEmptyString(JsonElement msg, string name, out string value)
        {
            value = string.Empty;
            if (!msg.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.String) return false;
            var text = prop.GetString();
            if (string.IsNullOrWhiteSpace(text)) return false;
            value = text;
            return true;
        }

        private void PublishIfNull()
        {
            if (_messages == null)
            {
                Volatile.Write(ref _messages, new Dictionary<string, LogMessageDef>());
            }
        }

        public bool TryGetMessage(string msgId, [MaybeNullWhen(false)] out LogMessageDef msgDef)
        {
            EnsureLoaded();
            var messages = Volatile.Read(ref _messages);
            if (messages != null && messages.TryGetValue(msgId, out var def))
            {
                msgDef = def;
                return true;
            }
            msgDef = null;
            return false;
        }

        public IReadOnlyDictionary<string, LogMessageDef>? GetAllMessages()
        {
            EnsureLoaded();
            return Volatile.Read(ref _messages);
        }

        public bool IsInitialized => _initialized;

        public int Count
        {
            get
            {
                EnsureLoaded();
                return Volatile.Read(ref _messages)?.Count ?? 0;
            }
        }

        private void EnsureLoaded()
        {
            var messages = Volatile.Read(ref _messages);
            if (messages != null) return;

            if (!_initialized)
            {
                lock (_loadLock)
                {
                    if (Volatile.Read(ref _messages) == null)
                    {
                        Volatile.Write(ref _messages, new Dictionary<string, LogMessageDef>());
                    }
                }
                return;
            }

            lock (_loadLock)
            {
                if (Volatile.Read(ref _messages) == null)
                {
                    Volatile.Write(ref _messages, new Dictionary<string, LogMessageDef>());
                }
            }
        }
    }

    /// <summary>
    /// 词表来源事实（进程级，按文件路径累计）：给「代码 / 词表 / 基线 / 二进制」四源漂移提供一个可 join 的锚点。
    /// <para>只记录装载侧真实观测到的值（条数、坏条目、装载次数、文件 mtime），不推断、不补默认。</para>
    /// </summary>
    public static class LogVocabularyFacts
    {
        private sealed record Fact(string File, int Entries, int Skipped, int Loads, DateTime MtimeUtc);

        private static readonly object Gate = new();
        private static readonly Dictionary<string, Fact> Facts = new(StringComparer.OrdinalIgnoreCase);

        public static void Record(string file, int entries, int skipped)
        {
            if (string.IsNullOrWhiteSpace(file)) return;
            DateTime mtime;
            try { mtime = File.GetLastWriteTimeUtc(file); }
            catch { mtime = DateTime.MinValue; }

            lock (Gate)
            {
                Facts.TryGetValue(file, out var prev);
                Facts[file] = new Fact(file, entries, skipped, (prev?.Loads ?? 0) + 1, mtime);
            }
        }

        /// <summary>已装载词表中最新的 mtime（UTC；无记录 ⇒ <see cref="DateTime.MinValue"/>）。</summary>
        public static DateTime LatestMtimeUtc
        {
            get
            {
                lock (Gate)
                {
                    var latest = DateTime.MinValue;
                    foreach (var fact in Facts.Values)
                    {
                        if (fact.MtimeUtc > latest) latest = fact.MtimeUtc;
                    }
                    return latest;
                }
            }
        }

        /// <summary>一行可读摘要（多文件用 '; ' 分隔）；无装载记录 ⇒ absent。</summary>
        public static string Describe()
        {
            lock (Gate)
            {
                if (Facts.Count == 0) return "absent";
                return string.Join("; ", Facts.Values.Select(f =>
                    $"file={Path.GetFileName(f.File)}, entries={f.Entries}, skipped={f.Skipped}, "
                    + $"loads={f.Loads}, mtimeUtc={f.MtimeUtc:yyyy-MM-ddTHH:mm:ssZ}"));
            }
        }
    }
}
