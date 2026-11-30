using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Common.PlaceholderFramework.Handlers;

namespace Common.PlaceholderFramework.Core
{
    /// <summary>模板绑定结果：渲染文本 + 模板要求但载荷未提供的占位符 + 载荷提供但模板未引用的键。</summary>
    public sealed class LogTemplateBinding
    {
        private static readonly string[] NoKeys = Array.Empty<string>();

        public LogTemplateBinding(string message, IReadOnlyList<string> unbound, IReadOnlyList<string> unused)
        {
            Message = message;
            Unbound = unbound;
            Unused = unused;
        }

        /// <summary>按模板渲染后的日志正文（未绑定占位符已降级为 <c>{name:unbound}</c>；缺值已归一为 <c>absent</c>）。</summary>
        public string Message { get; }

        /// <summary>模板要求、但调用点未提供的占位符名（顺序 = 模板出现顺序）。</summary>
        public IReadOnlyList<string> Unbound { get; }

        /// <summary>
        /// 调用点提供、但模板未引用的载荷键（= 绑定期即被丢弃的字段）。
        /// <para>模板用 <c>carried</c> 显式声明的「恒定随行但故意不渲染」键已从此集合扣除。</para>
        /// </summary>
        public IReadOnlyList<string> Unused { get; }

        public bool HasMismatch => Unbound.Count > 0 || Unused.Count > 0;

        internal static IReadOnlyList<string> Empty => NoKeys;
    }

    /// <summary>
    /// 日志模板 ↔ 载荷绑定（ERR-09 最小防护）。模板是运行期数据，与二进制之间没有 schema 绑定：
    /// 旧二进制配新模板时，缺键占位符曾被原样输出（日志里出现字面 <c>{inside}</c> / <c>{landed}</c>），
    /// 进而被当作真实取值读出假缺陷结论。
    /// <para>
    /// 本类把「模板占位符」与「调用点实际提供的参数名」的绑定结果显式化：
    /// 未绑定的占位符渲染为 <see cref="UnboundSuffix"/> 标记形态 <c>{name:unbound}</c>——
    /// 保留花括号与字段名，故模板字段名与顺序不变，既有按 <c>字段=值</c> 形态编写的 fieldRegex 仍能匹配该字段，
    /// 但值本身自证「未绑定」，不再与真实取值混淆。载荷多出的键单独返回（调用方按契约违例登记）。
    /// </para>
    /// <para>
    /// 缺值归一：所有入参值经 <see cref="LogAbsent"/> 判定后落盘，<c>absent</c> 是唯一缺失写法；
    /// <c>0</c> 是测量值，永不归一。归一**递归进入嵌套 JSON**（对象/数组的叶子），
    /// 嵌套载荷不再以 <c>-</c>/空串绕过顶层令牌（F-03）。
    /// </para>
    /// </summary>
    public static class LogTemplateBinder
    {
        /// <summary>未绑定占位符的标记后缀（值形态：<c>{name:unbound}</c>）。</summary>
        public const string UnboundSuffix = ":unbound";

        // 与既有 StringUtils.FormatTemplate 同口径：只识别 \w+ 形态占位符（含数字/下划线）。
        private static readonly Regex PlaceholderRx =
            new(@"\{(\w+)\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>嵌套 JSON 的重写用序列化选项（与 <c>StringUtils.ConvertParameters</c> 同编码器，中文不转义）。</summary>
        private static readonly JsonSerializerOptions NestedJsonOptions = new()
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        /// <summary>
        /// 嵌套载荷里出现「历史缺值写法」的廉价预检标记：一个都不含 ⇒ 不解析、不改写（热路径零成本）。
        /// <para>标记只用于**跳过**，判定权威仍是 <see cref="LogAbsent.IsAbsent"/>（不另立一套缺值口径）。</para>
        /// </summary>
        private static readonly string[] NestedAbsenceMarkers = { "\"-\"", "\"\"", "\"n/a\"", "\"nil\"", "null" };

        public static LogTemplateBinding Bind(string? template, IReadOnlyDictionary<string, string>? parameters)
            => Bind(template, parameters, null);

        /// <param name="template">模板正文。</param>
        /// <param name="parameters">调用点载荷（键 = 字段名，值 = 已序列化文本）。</param>
        /// <param name="carried">模板显式声明「恒定随行但故意不渲染」的字段（<c>carried</c> 节点）；不得用来放过未声明字段。</param>
        public static LogTemplateBinding Bind(
            string? template,
            IReadOnlyDictionary<string, string>? parameters,
            IReadOnlyList<string>? carried)
            => Bind(template, parameters, carried, null);

        /// <param name="optional">允许缺省的占位符：缺值渲染 absent，不登记 unbound（缺省 = 全部 required）。</param>
        public static LogTemplateBinding Bind(
            string? template,
            IReadOnlyDictionary<string, string>? parameters,
            IReadOnlyList<string>? carried,
            IReadOnlyList<string>? optional)
        {
            var unbound = new List<string>();
            if (string.IsNullOrEmpty(template))
                return new LogTemplateBinding(template ?? string.Empty, unbound, LogTemplateBinding.Empty);

            // 占位符 ↔ 载荷按**大小写不敏感**绑定：模板字段名与调用点载荷名长期各自演进
            // （如 template=Membership / payload=membership），按 Ordinal 绑定会把实际存在的字段判成
            // unbound + unused 双违例，且渲染出 {Membership:unbound} 丢掉真实值（取证能力受损）。
            // 查表副本只在有载荷时建，模板无占位符的热路径零分配不变。
            Dictionary<string, string>? lookup = null;
            if (parameters is { Count: > 0 })
            {
                lookup = new Dictionary<string, string>(parameters.Count, StringComparer.OrdinalIgnoreCase);
                foreach (var pair in parameters) lookup[pair.Key] = pair.Value;
            }

            var used = lookup is null
                ? null
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var message = PlaceholderRx.Replace(template, match =>
            {
                var key = match.Groups[1].Value;
                if (lookup != null && lookup.TryGetValue(key, out var value))
                {
                    used?.Add(key);

                    // 载荷给了键但值为 null：渲染 absent（不是 {name:unbound} 对象字面量）。
                    // 真正未提供该键的分支仍在下方（保留 unbound 标记与契约违例）。
                    return value is null ? LogValueAbsent.Text : CoerceValue(value);
                }

                // optional 字段：缺值不是契约违例（模板作者显式声明“可不提供”），落 absent 令牌。
                if (optional is { Count: > 0 } && optional.Contains(key, StringComparer.OrdinalIgnoreCase))
                {
                    return LogAbsent.Token;
                }

                if (!unbound.Contains(key)) unbound.Add(key);
                return "{" + key + UnboundSuffix + "}";
            });

            if (used == null || lookup == null || used.Count == lookup.Count)
                return new LogTemplateBinding(message, unbound, LogTemplateBinding.Empty);

            var unused = new List<string>();
            foreach (var key in lookup.Keys)
            {
                if (used.Contains(key)) continue;
                // null 值 = 值缺失（渲染 absent），不是「提供了但模板未引用」——不登记为 unused。
                if (lookup[key] is null) continue;
                if (carried != null && carried.Contains(key, StringComparer.OrdinalIgnoreCase)) continue;
                unused.Add(key);
            }
            unused.Sort(StringComparer.Ordinal);
            return new LogTemplateBinding(message, unbound, unused);
        }

        /// <summary>
        /// 落盘值的唯一归一入口：先递归归一整段嵌套 JSON，再由 <see cref="LogAbsent.Coerce"/> 裁定最终写法。
        /// 顶层与**嵌套叶子**都走这里，嵌套不绕过——否则同一份缺值会以 <c>-</c>（JSON 内）与
        /// <c>absent</c>（顶层）两种写法并存（F-03）。
        /// </summary>
        private static string CoerceValue(string value) => LogAbsent.Coerce(NormalizeNested(value));

        /// <summary>
        /// 载荷里以 JSON 对象/数组形态出现的值：递归把叶子缺值写法归一为 <see cref="LogAbsent.Token"/>。
        /// <para>非 JSON 文本（含以 <c>[</c> 开头的普通文本）原样返回；JSON 解析失败也原样返回，不吞载荷。</para>
        /// </summary>
        private static string NormalizeNested(string value)
        {
            var head = value.AsSpan().TrimStart();
            if (head.Length == 0 || (head[0] != '{' && head[0] != '[')) return value;

            var mayContainAbsence = false;
            foreach (var marker in NestedAbsenceMarkers)
            {
                if (!value.Contains(marker, StringComparison.Ordinal)) continue;
                mayContainAbsence = true;
                break;
            }
            if (!mayContainAbsence) return value;

            JsonNode? node;
            try
            {
                node = JsonNode.Parse(value);
            }
            catch (JsonException)
            {
                return value;
            }

            if (node is null) return LogAbsent.Token;
            NormalizeNode(node);
            return node.ToJsonString(NestedJsonOptions);
        }

        private static void NormalizeNode(JsonNode node)
        {
            switch (node)
            {
                case JsonObject obj:
                    foreach (var key in obj.Select(pair => pair.Key).ToArray())
                    {
                        var child = obj[key];
                        if (child is null)
                        {
                            obj[key] = LogAbsent.Token;
                        }
                        else if (child is JsonValue scalar && scalar.TryGetValue<string>(out var text))
                        {
                            obj[key] = CoerceValue(text);
                        }
                        else
                        {
                            NormalizeNode(child);
                        }
                    }
                    break;

                case JsonArray array:
                    for (var i = 0; i < array.Count; i++)
                    {
                        var child = array[i];
                        if (child is null)
                        {
                            array[i] = LogAbsent.Token;
                        }
                        else if (child is JsonValue scalar && scalar.TryGetValue<string>(out var text))
                        {
                            array[i] = CoerceValue(text);
                        }
                        else
                        {
                            NormalizeNode(child);
                        }
                    }
                    break;
            }
        }
    }
}
