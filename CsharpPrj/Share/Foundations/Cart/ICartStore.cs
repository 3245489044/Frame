namespace Share.Cart
{
    /// <summary>
    /// 购物车持久化端口（上层适配各自存储；本框架不触 IO）。
    /// <para>未装配 / 未命中 ⇒ <c>null</c>（= 无车），禁以 <see cref="CartState.Empty"/> 冒充「已加载」。</para>
    /// </summary>
    public interface ICartStore
    {
        /// <summary>按作用域读取；空作用域 ⇒ null。</summary>
        CartState? Load(string? scopeKey);

        /// <summary>按作用域写穿（实现方负责归一与可见降级）。</summary>
        void Save(string? scopeKey, CartState state);
    }
}
