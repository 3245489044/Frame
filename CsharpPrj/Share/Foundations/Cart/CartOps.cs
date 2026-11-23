using System;
using System.Collections.Generic;
using System.Linq;

namespace Share.Cart
{
    /// <summary>运算结果（通过/拒绝 + 结果状态 + 受控原因码）。拒绝时状态原样返回（禁半改）。</summary>
    public readonly record struct CartChange(bool Ok, CartState State, string Reason)
    {
        public static CartChange Accept(CartState state) => new(true, state, string.Empty);

        public static CartChange Reject(CartState state, string reason) => new(false, state, reason);
    }

    /// <summary>
    /// 购物车纯运算（唯一实现）：toggle / replace(select-all) / invert / remove-range / clear(bucket)。
    /// <para>约束：桶未登记 ⇒ 拒绝；键空或含保留分隔符 ⇒ 拒绝；上限只约束「加入」；单选桶恒 ≤1。
    /// 全部运算不可变（返回新 <see cref="CartState"/>）。</para>
    /// </summary>
    public static class CartOps
    {
        /// <summary>勾选 / 取消（命中则移出；未命中则加入）。别名写法与正键同身份。</summary>
        public static CartChange Toggle(
            CartState? state, CartPolicy? policy, string? bucket, string? key, string? alias = null)
        {
            var current = state ?? CartState.Empty;
            if (!TryResolve(policy, bucket, current, out var resolved, out var rejected)) return rejected;
            if (!CartKeys.IsWellFormed(key)) return CartChange.Reject(current, CartReasonCodes.KeyMalformed);
            // 空别名不是合法身份（缺省 = null，禁以空串冒充「无别名」）；与 CartItem.IsWellFormed 同口径。
            if (alias is not null && !CartKeys.IsWellFormed(alias))
                return CartChange.Reject(current, CartReasonCodes.KeyMalformed);

            var canonical = CartKeys.IsBlank(alias) ? CartKeys.Trim(key) : CartKeys.Trim(alias);
            var exists = current.Contains(resolved.Name, canonical);

            // 命中 ⇒ 只移出该条（同桶其它条目保留；单选/多选桶同语义）。
            if (exists)
            {
                var remaining = current.Items
                    .Where(i => !(string.Equals(i.Bucket, resolved.Name, StringComparison.Ordinal)
                                  && string.Equals(i.CanonicalKey, canonical, StringComparison.Ordinal)))
                    .ToList();
                return CartChange.Accept(current.With(remaining));
            }

            if (!resolved.IsSingle && resolved.IsAtLimit(current.CountIn(resolved.Name)))
                return CartChange.Reject(current, CartReasonCodes.LimitExceeded + ":" + resolved.Limit);

            // 未命中 ⇒ 加入；单选桶先清同桶（替换语义），多选桶保留既有条目（累加语义）。
            var items = resolved.IsSingle
                ? current.Items.Where(i => !string.Equals(i.Bucket, resolved.Name, StringComparison.Ordinal)).ToList()
                : current.Items.ToList();
            items.Add(new CartItem(resolved.Name, CartKeys.Trim(key), CartKeys.IsBlank(alias) ? null : CartKeys.Trim(alias)));
            return CartChange.Accept(current.With(items));
        }

        /// <summary>整桶替换（单选桶只接受 0/1 个键；上限按候选数判定）。</summary>
        public static CartChange Replace(
            CartState? state, CartPolicy? policy, string? bucket, IEnumerable<string?>? keys)
        {
            var current = state ?? CartState.Empty;
            if (!TryResolve(policy, bucket, current, out var resolved, out var rejected)) return rejected;
            if (!TryBuildKeys(keys, out var candidates, out var reason))
                return CartChange.Reject(current, reason);

            if (resolved.IsSingle && candidates.Count > 1)
                return CartChange.Reject(current, CartReasonCodes.SingleBucketMultiple);
            if (Exceeds(resolved, candidates.Count))
                return CartChange.Reject(current, CartReasonCodes.LimitExceeded + ":" + resolved.Limit);

            var items = current.Items
                .Where(i => !string.Equals(i.Bucket, resolved.Name, StringComparison.Ordinal))
                .ToList();
            items.AddRange(candidates.Select(key => new CartItem(resolved.Name, key)));
            return CartChange.Accept(current.With(items));
        }

        /// <summary>全选（= 整桶替换；语义别名，禁另写实现）。</summary>
        public static CartChange SelectAll(
            CartState? state, CartPolicy? policy, string? bucket, IEnumerable<string?>? keys)
            => Replace(state, policy, bucket, keys);

        /// <summary>反选（在给定域键集内翻转；域外键剔除）。</summary>
        public static CartChange Invert(
            CartState? state, CartPolicy? policy, string? bucket, IEnumerable<string?>? keys)
        {
            var current = state ?? CartState.Empty;
            if (!TryResolve(policy, bucket, current, out var resolved, out var rejected)) return rejected;
            if (!TryBuildKeys(keys, out var domain, out var reason))
                return CartChange.Reject(current, reason);

            var currentSet = new HashSet<string>(
                current.ForBucket(resolved.Name).Select(i => i.CanonicalKey), StringComparer.Ordinal);
            var inverted = domain.Where(key => !currentSet.Contains(key)).ToList();

            if (resolved.IsSingle && inverted.Count > 1)
                return CartChange.Reject(current, CartReasonCodes.SingleBucketMultiple);
            if (Exceeds(resolved, inverted.Count))
                return CartChange.Reject(current, CartReasonCodes.LimitExceeded + ":" + resolved.Limit);

            var items = current.Items
                .Where(i => !string.Equals(i.Bucket, resolved.Name, StringComparison.Ordinal))
                .ToList();
            items.AddRange(inverted.Select(key => new CartItem(resolved.Name, key)));
            return CartChange.Accept(current.With(items));
        }

        /// <summary>批量移除（桶内按归一键移除；不存在的键忽略）。</summary>
        public static CartChange RemoveRange(
            CartState? state, CartPolicy? policy, string? bucket, IEnumerable<string?>? keys)
        {
            var current = state ?? CartState.Empty;
            if (!TryResolve(policy, bucket, current, out var resolved, out var rejected)) return rejected;
            if (!TryBuildKeys(keys, out var targets, out var reason))
                return CartChange.Reject(current, reason);

            var targetSet = new HashSet<string>(targets, StringComparer.Ordinal);
            var items = current.Items
                .Where(i => !(string.Equals(i.Bucket, resolved.Name, StringComparison.Ordinal)
                              && targetSet.Contains(i.CanonicalKey)))
                .ToList();
            return CartChange.Accept(current.With(items));
        }

        /// <summary>清空某桶（其他桶保持不变）。</summary>
        public static CartChange Clear(CartState? state, CartPolicy? policy, string? bucket)
        {
            var current = state ?? CartState.Empty;
            if (!TryResolve(policy, bucket, current, out var resolved, out var rejected)) return rejected;
            var items = current.Items
                .Where(i => !string.Equals(i.Bucket, resolved.Name, StringComparison.Ordinal))
                .ToList();
            return CartChange.Accept(current.With(items));
        }

        /// <summary>超限判据（整桶场景）：候选数 &gt; 上限才拒（恰好等于上限放行）；与 <see cref="CartBucket.IsFull"/> 分工不同。</summary>
        private static bool Exceeds(CartBucket bucket, int count) => bucket.IsBounded && count > bucket.Limit;

        private static bool TryResolve(
            CartPolicy? policy, string? bucket, CartState state, out CartBucket resolved, out CartChange rejected)
        {
            if (policy is not null && policy.TryResolve(bucket, out resolved))
            {
                rejected = default;
                return true;
            }

            resolved = new CartBucket(string.Empty);
            rejected = CartChange.Reject(state, CartReasonCodes.BucketUnknown);
            return false;
        }

        private static bool TryBuildKeys(
            IEnumerable<string?>? keys, out IReadOnlyList<string> candidates, out string reason)
        {
            reason = string.Empty;
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var raw in keys ?? Array.Empty<string?>())
            {
                if (CartKeys.IsBlank(raw)) continue;
                if (!CartKeys.IsWellFormed(raw))
                {
                    candidates = Array.Empty<string>();
                    reason = CartReasonCodes.KeyMalformed;
                    return false;
                }

                var key = CartKeys.Trim(raw);
                if (seen.Add(key)) list.Add(key);
            }

            candidates = list;
            return true;
        }
    }
}

