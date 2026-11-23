namespace Share.Cart
{
    /// <summary>购物车拒绝 / 通过原因码（受控词单源；出口侧原样透传，禁二次拼文案）。</summary>
    public static class CartReasonCodes
    {
        /// <summary>桶未在策略表登记。</summary>
        public const string BucketUnknown = "cart-bucket-unknown";

        /// <summary>键形态非法（空 / 含保留分隔符）。</summary>
        public const string KeyMalformed = "cart-key-malformed";

        /// <summary>桶已达上限（后缀 :limit 由 <see cref="CartOps"/> 追加）。</summary>
        public const string LimitExceeded = "cart-limit-exceeded";

        /// <summary>单选桶一次给了多个键。</summary>
        public const string SingleBucketMultiple = "cart-single-bucket-multiple";

        /// <summary>作用域键为空（持久化端口用）。</summary>
        public const string ScopeEmpty = "cart-scope-empty";
    }
}
