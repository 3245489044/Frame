using System;

namespace Share.Cart
{
    /// <summary>
    /// 购物车条目（桶 + 键 + 可选别名）。
    /// <para>别名归一：<see cref="CanonicalKey"/> = 别名非空取别名，否则取键 ⇒ 同一对象的不同写法只留一条。</para>
    /// </summary>
    public readonly record struct CartItem(string Bucket, string Key, string? Alias = null)
    {
        /// <summary>归一后的对象身份（用于去重 / 指纹 / 命中判定）。</summary>
        public string CanonicalKey => CartKeys.IsBlank(Alias) ? CartKeys.Trim(Key) : CartKeys.Trim(Alias);

        /// <summary>条目形态是否合法（桶/键非空且不含保留分隔符）。</summary>
        /// <remarks>
        /// 别名缺省 = <c>null</c>（无别名）；非 null 别名必须是合法键（空串 = 非法，禁冒充「无别名」）。
        /// 位置构造不校验（record struct 公开 ctor）；非法条目的显式出口 = <see cref="CartState.Rejected"/>。
        /// </remarks>
        public bool IsWellFormed => CartKeys.IsWellFormed(Bucket) && CartKeys.IsWellFormed(Key)
            && (Alias is null || CartKeys.IsWellFormed(Alias));
    }

    /// <summary>键归一 / 形态判据（唯一实现；禁在业务侧另写 trim + 判空）。</summary>
    public static class CartKeys
    {
        /// <summary>保留分隔符（U+001F）：桶内键必须不含它，避免「拼串即身份」。</summary>
        public const char Separator = '\u001f';

        /// <summary>键归一：去首尾空白；空 ⇒ 空串。</summary>
        public static string Trim(string? value) => (value ?? string.Empty).Trim();

        public static bool IsBlank(string? value) => string.IsNullOrWhiteSpace(value);

        /// <summary>合法键：非空且不含保留分隔符。</summary>
        public static bool IsWellFormed(string? value)
            => !IsBlank(value) && value!.IndexOf(Separator) < 0;

        /// <summary>
        /// 键列归一（唯一实现）：trim → 去空 → 去重 → 按 Ordinal 升序。
        /// 上层（选择集 / 节点查询）禁另写 trim+Distinct+OrderBy 三段式。
        /// </summary>
        public static IReadOnlyList<string> NormalizeList(IEnumerable<string?>? values)
        {
            if (values is null) return Array.Empty<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var list = new List<string>();
            foreach (var raw in values)
            {
                if (!IsWellFormed(raw)) continue;
                var key = Trim(raw);
                if (seen.Add(key)) list.Add(key);
            }

            list.Sort(StringComparer.Ordinal);
            return list;
        }
    }
}
