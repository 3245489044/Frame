using System;

namespace FunctionFieldKernel;

/// <summary>
/// 函数化场的基底函数：决定"没写过的地方怎么算"，即把世界/图像的生成规则当作数据存起来。
/// <para>实现必须是纯函数（同样的坐标恒得同样的值）；场内核只缓存稀疏覆盖，不缓存本函数结果。</para>
/// <para><see cref="Signature"/> 是函数参数签名：参数不变则签名不变；参数（噪声种子、调色板版本等）变化时
/// 应换一个新场实例或重新构造，内核据此让分块签名整体失效。</para>
/// </summary>
public interface IFieldFunction<T>
{
    /// <summary>函数参数签名（供分块签名混合；无参数概念时返回 0）。</summary>
    long Signature { get; }

    T Evaluate(int x, int y, int z);
}

/// <summary>把 lambda 适配成 <see cref="IFieldFunction{T}"/>（供测试/调用点快速构造）。</summary>
public sealed class DelegateFieldFunction<T> : IFieldFunction<T>
{
    private readonly Func<int, int, int, T> _evaluate;

    public DelegateFieldFunction(Func<int, int, int, T> evaluate, long signature = 0)
    {
        _evaluate = evaluate ?? throw new ArgumentNullException(nameof(evaluate));
        Signature = signature;
    }

    public long Signature { get; }

    public T Evaluate(int x, int y, int z) => _evaluate(x, y, z);
}
