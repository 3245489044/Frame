using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Share.Cart
{
    /// <summary>
    /// 购物车状态（唯一形态 = 条目集合）。归一化在构造期完成：去空、去重（桶 + 归一键）、
    /// 稳定排序（桶序 → 归一键序），因此同一选择的任意输入顺序得到同一 <see cref="Digest"/>。
    /// </summary>
    public sealed record CartState
    {
        /// <summary>空车（显式空；禁以 null 冒充空）。</summary>
        public static CartState Empty { get; } = new(Array.Empty<CartItem>());

        public CartState(IEnumerable<CartItem>? items)
        {
            Items = Normalize(items, out var rejected);
            Rejected = rejected;
            Digest = CartDigest.Of(Items);
        }

        /// <summary>归一后的条目集（只读；顺序 = 桶序 → 键序）。</summary>
        public IReadOnlyList<CartItem> Items { get; }

        /// <summary>归一时因形态非法被拒的条目（显式出口；禁静默丢弃）。</summary>
        public IReadOnlyList<CartItem> Rejected { get; }

        /// <summary>内容指纹（SHA256；条目集等价 ⇒ 指纹相等）。</summary>
        public string Digest { get; }

        public int Count => Items.Count;

        public bool IsEmpty => Items.Count == 0;

        /// <summary>某桶条目（按归一序；未命中 ⇒ 空集）。</summary>
        public IReadOnlyList<CartItem> ForBucket(string? bucket)
        {
            var name = CartKeys.Trim(bucket);
            return Items.Where(i => string.Equals(i.Bucket, name, StringComparison.Ordinal)).ToList();
        }

        public int CountIn(string? bucket) => ForBucket(bucket).Count;

        /// <summary>命中判据（归一键比较；别名写法同样命中）。</summary>
        public bool Contains(string? bucket, string? key)
        {
            var name = CartKeys.Trim(bucket);
            var canonical = CartKeys.Trim(key);
            if (canonical.Length == 0) return false;
            return Items.Any(i => string.Equals(i.Bucket, name, StringComparison.Ordinal)
                && string.Equals(i.CanonicalKey, canonical, StringComparison.Ordinal));
        }

        /// <summary>以新条目集派生新状态（不可变；运算结果统一经此出口）。</summary>
        public CartState With(IEnumerable<CartItem>? items) => new(items);

        /// <summary>归一：去形态非法项 → 去重（桶 + 归一键）→ 排序（桶序 / 归一键序，Ordinal）。</summary>
        public static IReadOnlyList<CartItem> Normalize(IEnumerable<CartItem>? items)
            => Normalize(items, out _);

        /// <summary>归一 + 拒收清单（唯一实现）：非法条目进 <paramref name="rejected"/>，不静默丢弃。</summary>
        public static IReadOnlyList<CartItem> Normalize(
            IEnumerable<CartItem>? items, out IReadOnlyList<CartItem> rejected)
        {
            rejected = Array.Empty<CartItem>();
            if (items is null) return Array.Empty<CartItem>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var normalized = new List<CartItem>();
            var rejectedItems = new List<CartItem>();
            foreach (var item in items)
            {
                if (!item.IsWellFormed) { rejectedItems.Add(item); continue; }
                var bucket = CartKeys.Trim(item.Bucket);
                var key = CartKeys.Trim(item.Key);
                var alias = CartKeys.IsBlank(item.Alias) ? null : CartKeys.Trim(item.Alias);
                var canonical = alias ?? key;
                if (!seen.Add(bucket + CartKeys.Separator + canonical)) continue;
                normalized.Add(new CartItem(bucket, key, alias));
            }

            normalized.Sort(static (left, right) =>
            {
                var byBucket = string.CompareOrdinal(left.Bucket, right.Bucket);
                return byBucket != 0
                    ? byBucket
                    : string.CompareOrdinal(left.CanonicalKey, right.CanonicalKey);
            });
            rejected = rejectedItems;
            return normalized;
        }
    }

    /// <summary>内容指纹（唯一实现）：归一键序下的 SHA256 十六进制串。</summary>
    public static class CartDigest
    {
        public static string Of(IReadOnlyList<CartItem>? items)
        {
            var builder = new StringBuilder();
            foreach (var item in items ?? Array.Empty<CartItem>())
            {
                builder.Append(item.Bucket).Append(CartKeys.Separator)
                    .Append(item.CanonicalKey).Append('\n');
            }

            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }
    }
}
