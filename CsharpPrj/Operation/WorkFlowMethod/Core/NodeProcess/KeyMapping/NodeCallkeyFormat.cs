using System.Globalization;
using System.Text.RegularExpressions;

namespace WorkFlowMethod.Skeletons.NodeProcess.KeyMapping
{
    /// <summary>
    /// Node Callkey 格式的单一定义点：生成（Build / BuildChainScoped）与解析（TryParse / TryParseChainSuffix）
    /// 共用同一份格式常量，禁止在生成侧与解析侧各写一套正则/模板。
    /// <para>规范节点键：<c>{symbol}_c{chainIndex}_n{nodeIndex}</c></para>
    /// <para>链作用域键（引用/连接）：<c>{symbol}_c{chainIndex}</c></para>
    /// </summary>
    public static class NodeCallkeyFormat
    {
        /// <summary>规范节点键格式（唯一格式定义）。</summary>
        public const string Pattern = "{symbol}_c{chainIndex}_n{nodeIndex}";

        /// <summary>链作用域键格式（无节点序号）。</summary>
        public const string ChainScopedPattern = "{symbol}_c{chainIndex}";

        private static readonly Regex CanonicalRegex = new(
            "^" + Regex.Escape(Pattern)
                .Replace(Regex.Escape("{symbol}"), "(?<symbol>.+)")
                .Replace(Regex.Escape("{chainIndex}"), "(?<chainIndex>\\d+)")
                .Replace(Regex.Escape("{nodeIndex}"), "(?<nodeIndex>\\d+)") + "$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        // 历史尾缀（仅链序号）：_c{n} / _chain{n}
        private static readonly Regex ChainSuffixRegex = new(
            "^(?<symbol>.+)_(?:c|chain)(?<chainIndex>\\d+)$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public static string Build(string symbol, int chainIndex, int nodeIndex, string? pattern = null)
        {
            var effective = string.IsNullOrEmpty(pattern) ? Pattern : pattern;
            return effective
                .Replace("{symbol}", symbol ?? "node")
                .Replace("{chainIndex}", chainIndex.ToString(CultureInfo.InvariantCulture))
                .Replace("{nodeIndex}", nodeIndex.ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// 链作用域键：引用/连接指向「某条链」，没有节点序号，因此不生成假的 <c>_n0</c>。
        /// </summary>
        public static string BuildChainScoped(string symbol, int chainIndex, string? pattern = null)
        {
            if (!string.IsNullOrEmpty(pattern))
            {
                return pattern
                    .Replace("{symbol}", symbol ?? "node")
                    .Replace("{chainIndex}", chainIndex.ToString(CultureInfo.InvariantCulture))
                    .Replace("{nodeIndex}", "0");
            }

            return $"{symbol ?? "node"}_c{chainIndex.ToString(CultureInfo.InvariantCulture)}";
        }

        /// <summary>解析规范节点键；失败返回 false（不猜）。</summary>
        public static bool TryParse(string? key, out string symbol, out int chainIndex, out int nodeIndex)
        {
            symbol = string.Empty;
            chainIndex = 0;
            nodeIndex = 0;

            if (string.IsNullOrEmpty(key)) return false;

            var match = CanonicalRegex.Match(key);
            if (!match.Success) return false;

            symbol = match.Groups["symbol"].Value;
            return int.TryParse(match.Groups["chainIndex"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out chainIndex)
                   && int.TryParse(match.Groups["nodeIndex"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out nodeIndex);
        }

        /// <summary>解析链序号与基键（支持规范节点键与历史链尾缀两种写法）。</summary>
        public static bool TryParseChainSuffix(string? key, out int index, out string baseKey)
        {
            index = 0;
            baseKey = key ?? string.Empty;

            if (string.IsNullOrEmpty(key)) return false;

            if (TryParse(key, out var symbol, out var canonicalIndex, out _))
            {
                index = canonicalIndex;
                baseKey = symbol;
                return true;
            }

            var match = ChainSuffixRegex.Match(key);
            if (!match.Success) return false;

            if (!int.TryParse(match.Groups["chainIndex"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out index))
                return false;

            baseKey = match.Groups["symbol"].Value;
            return true;
        }

        /// <summary>把任意键规范成 <c>{symbol}_c{index}</c>：命中已知格式则重建，否则原样追加。</summary>
        public static string EnsureChainSuffix(string key, int index)
        {
            if (string.IsNullOrEmpty(key)) return key;

            var baseKey = TryParseChainSuffix(key, out _, out var parsedBase) ? parsedBase : key;
            return $"{baseKey}_c{index.ToString(CultureInfo.InvariantCulture)}";
        }
    }
}
