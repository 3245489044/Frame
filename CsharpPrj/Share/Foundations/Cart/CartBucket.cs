using System;
using System.Collections.Generic;

namespace Share.Cart
{
    /// <summary>桶选择模式：多选（累加） / 单选（同桶唯一，切换即替换）。</summary>
    public enum BucketMode
    {
        Multi = 0,
        Single = 1,
    }

    /// <summary>
    /// 桶策略（名称 + 模式 + 上限）。<see cref="Limit"/> = 0 ⇒ 不限；
    /// 单桶上限只约束「加入」动作（移除不受限）。
    /// </summary>
    public sealed record CartBucket(string Name, BucketMode Mode = BucketMode.Multi, int Limit = 0)
    {
        public bool IsSingle => Mode == BucketMode.Single;

        public bool IsBounded => Limit > 0;

        /// <summary>加一项前的上限判据（无界恒 false）：为 true 表示「已满，再加一项会被拒」（只约束加入）。</summary>
        public bool IsAtLimit(int count) => IsBounded && count >= Limit;
    }

    /// <summary>
    /// 桶策略表（唯一解析面）：未登记的桶 ⇒ 解析失败（调用方须显式拒绝，禁回落默认桶）。
    /// </summary>
    public sealed class CartPolicy
    {
        private readonly Dictionary<string, CartBucket> _buckets;

        public CartPolicy(IEnumerable<CartBucket>? buckets)
        {
            _buckets = new Dictionary<string, CartBucket>(StringComparer.Ordinal);
            foreach (var bucket in buckets ?? Array.Empty<CartBucket>())
            {
                if (bucket is null) continue;
                var name = CartKeys.Trim(bucket.Name);
                if (name.Length == 0)
                    throw new ArgumentException("CartBucket.Name 不可为空。", nameof(buckets));
                if (!_buckets.TryAdd(name, bucket with { Name = name }))
                    throw new InvalidOperationException("CartBucket 名称重复登记：" + name);
            }

            var names = new List<string>(_buckets.Keys);
            names.Sort(StringComparer.Ordinal);
            Buckets = names.ConvertAll(name => _buckets[name]);
        }

        /// <summary>空策略（任何桶都判未知）。</summary>
        public static CartPolicy Empty { get; } = new(Array.Empty<CartBucket>());

        /// <summary>已登记桶（按名称序；用于渲染分组）。</summary>
        public IReadOnlyList<CartBucket> Buckets { get; }

        /// <summary>解析桶（名称 Ordinal 比较；未登记 ⇒ false）。</summary>
        public bool TryResolve(string? bucket, out CartBucket resolved)
        {
            var name = CartKeys.Trim(bucket);
            if (name.Length > 0 && _buckets.TryGetValue(name, out var found))
            {
                resolved = found;
                return true;
            }

            resolved = new CartBucket(string.Empty);
            return false;
        }
    }
}
