using System.Text.RegularExpressions;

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
    /// 缺值归一：所有入参值经 <see cref="LogAbsent.Coerce"/> 后落盘，<c>absent</c> 是唯一缺失写法；
    /// <c>0</c> 是测量值，永不归一。
    /// </para>
    /// </summary>
    public static class LogTemplateBinder
    {
        /// <summary>未绑定占位符的标记后缀（值形态：<c>{name:unbound}</c>）。</summary>
        public const string UnboundSuffix = ":unbound";

        // 与既有 StringUtils.FormatTemplate 同口径：只识别 \w+ 形态占位符（含数字/下划线）。
        private static readonly Regex PlaceholderRx =
            new(@"\{(\w+)\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public static LogTemplateBinding Bind(string? template, IReadOnlyDictionary<string, string>? parameters)
            => Bind(template, parameters, null);

        /// <param name="template">模板正文。</param>
        /// <param name="parameters">调用点载荷（键 = 字段名，值 = 已序列化文本）。</param>
        /// <param name="carried">模板显式声明「恒定随行但故意不渲染」的字段（<c>carried</c> 节点）；不得用来放过未声明字段。</param>
        public static LogTemplateBinding Bind(
            string? template,
            IReadOnlyDictionary<string, string>? parameters,
            IReadOnlyList<string>? carried)
        {
            var unbound = new List<string>();
            if (string.IsNullOrEmpty(template))
                return new LogTemplateBinding(template ?? string.Empty, unbound, LogTemplateBinding.Empty);

            var used = parameters == null || parameters.Count == 0
                ? null
                : new HashSet<string>(StringComparer.Ordinal);

            var message = PlaceholderRx.Replace(template, match =>
            {
                var key = match.Groups[1].Value;
                if (parameters != null && parameters.TryGetValue(key, out var value) && value != null)
                {
                    used?.Add(key);
                    return LogAbsent.Coerce(value);
                }

                if (!unbound.Contains(key)) unbound.Add(key);
                return "{" + key + UnboundSuffix + "}";
            });

            if (used == null || used.Count == parameters!.Count)
                return new LogTemplateBinding(message, unbound, LogTemplateBinding.Empty);

            var unused = new List<string>();
            foreach (var key in parameters!.Keys)
            {
                if (used.Contains(key)) continue;
                if (carried != null && carried.Contains(key, StringComparer.Ordinal)) continue;
                unused.Add(key);
            }
            unused.Sort(StringComparer.Ordinal);
            return new LogTemplateBinding(message, unbound, unused);
        }
    }
}
