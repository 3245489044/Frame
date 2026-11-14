using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.RegularExpressions;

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

    public class LogMessageDef
    {
        public string? Level { get; set; }
        public string? Category { get; set; }
        public string? Template { get; set; }

        /// <summary>模板显式声明「恒定随行但故意不渲染」的字段（<c>carried</c>）：显式声明才放过，默认一律按契约违例处理。</summary>
        public IReadOnlyList<string> CarriedFields { get; set; } = Array.Empty<string>();

        /// <summary>分段字段的父子契约（可选；见 <see cref="LogFieldContract"/>）。</summary>
        public LogFieldContract? FieldContract { get; set; }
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

        public string? JsonFilePath => _jsonFilePath;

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
                    PublishIfNull();
                    _initialized = true;
                    return;
                }

                var messages = new Dictionary<string, LogMessageDef>();
                var skipped = 0;

                foreach (var prop in messagesNode.EnumerateObject())
                {
                    // 逐条校验：单条坏数据只让该条失效，绝不连坐整册（F9）。
                    var reason = Validate(prop.Value, out var def);
                    if (reason != null)
                    {
                        skipped++;
                        _onError?.Invoke(
                            $"[LogMessageLoader] 词表条目被跳过（仅该条失效，其余继续加载）: msgId='{prop.Name}', file='{_jsonFilePath}', reason={reason}");
                        continue;
                    }

                    messages[prop.Name] = def!;
                }

                Volatile.Write(ref _messages, messages);
                _initialized = true;

                if (skipped > 0)
                {
                    _onError?.Invoke(
                        $"[LogMessageLoader] 词表加载完成（存在坏条目但未连坐）: file='{_jsonFilePath}', 有效={messages.Count}, 跳过={skipped}");
                }
            }
            catch (Exception ex)
            {
                _onError?.Invoke($"[LogMessageLoader] Failed to initialize from '{_jsonFilePath}': {ex.Message}");
                PublishIfNull();
                _initialized = true;
            }
        }

        /// <summary>单条定义校验：level/category/template 均为非空字符串，且 <c>carried</c> / <c>fieldContract</c> 自洽；返回 null 表示合法。</summary>
        private static string? Validate(JsonElement msg, out LogMessageDef? def)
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

            def = new LogMessageDef
            {
                Level = level,
                Category = category,
                Template = template,
                CarriedFields = carried,
                FieldContract = contract,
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

        private static string? ReadStringArray(JsonElement node, string name, out IReadOnlyList<string> values)
        {
            values = Array.Empty<string>();
            if (!node.TryGetProperty(name, out var array) || array.ValueKind == JsonValueKind.Null) return null;
            if (array.ValueKind != JsonValueKind.Array) return $"fieldContract.{name} 不是数组";

            var list = new List<string>();
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
                    return $"fieldContract.{name} 含非非空字符串项";
                list.Add(item.GetString()!);
            }

            values = list;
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
}
