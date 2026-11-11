
using TConfig.ECS;

namespace TConfig.ECS.Components;

public struct ComputedLayoutComponent : IComponent
{
    public int Left;

    public int Top;

    public int Width;

    public int Height;

    public int ParentWidth;

    public int ParentHeight;

    /// <summary>结算代次（LayoutSystem 每次 RunPending 递增；消费方据此判断父几何是否本趟产物）。</summary>
    public long Generation;
}
