using BasicMethod.Initialization.Errors;
using BasicMethod.Initialization.Ports;

namespace Share.TaskStatusPool.Loops;

/// <summary>
/// 分类端口适配器（P0.5-b 端口倒置接线）：把 canonical <see cref="ErrorClassifier.ClassifyError(Exception)"/>
/// 暴露为框架端口 <see cref="IErrorClassifier"/>。
/// <para>
/// 分类逻辑唯一（就地委派既有分类表，不建第二分类逻辑，Strategy.SingleImplementation）；
/// <see cref="ErrorClass"/> 已收敛为单一物理定义（<c>BasicMethod.Initialization.Errors.ErrorClass</c>），
/// 故此前的逐值映射表已删除——同一类型无需投影，成员增删在编译期直接暴露。
/// </para>
/// </summary>
public sealed class ErrorClassifierPortAdapter : IErrorClassifier
{
    /// <summary>单例（无状态，纯委派）。</summary>
    public static ErrorClassifierPortAdapter Instance { get; } = new();

    private ErrorClassifierPortAdapter() { }

    /// <inheritdoc />
    public ErrorClass Classify(Exception ex) => ErrorClassifier.ClassifyError(ex);
}
