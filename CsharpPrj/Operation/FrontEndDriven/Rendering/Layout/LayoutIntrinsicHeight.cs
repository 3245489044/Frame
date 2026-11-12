#nullable enable

using ECS.Core;

namespace FrontEndDriven.ECS.Components;

/// <summary>
/// 叶控件固有高度（物理外框回灌值，物理 px）。
/// <para>叶控件没有 <c>ContainerSizeComponent</c>，箱模型校准无从落点；ComboBox/TextBox 等固定高控件
/// 不服从分配高（声明 76.6 DIP 只画出 22 DIP），ECS 若坚持分配高，实际外框会贴声明盒顶部绘制，
/// 与同排标签的中心线永久错位。</para>
/// <para>写入方：<c>BasisFeedbackChannel.TryCalibrate</c>（脱钩判据命中时回灌一次）；消费方：<c>LayoutSystem</c>
/// 比例分支——有固有高度时以该高为外框高，并在声明盒内垂直居中（声明盒中心 = 同排标签中心）。</para>
/// </summary>
public struct LayoutIntrinsicHeightComponent : IComponent
{
    /// <summary>物理外框高度（px）；≤0 = 未校准（不得当作有效固有高）。</summary>
    public int HeightPx;
}
