#nullable enable

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 页底色源（只读端口）：宿主按窗口实现；绘制侧只读本窗口的页色与 body 姿态。
/// 新消费者优先读取 <see cref="Snapshot"/>，避免跨字段组合不同代。
/// </summary>
public interface IPageColorSource
{
    /// <summary>本窗口页底色（0xAARRGGBB；null = 未声明/未装配，禁伪造）。</summary>
    uint? Current { get; }

    /// <summary>本窗口 body 是否显式透明（玻璃窗口）。</summary>
    bool BodyTransparent { get; }

    /// <summary>本窗口页色代次（任一发布/清空单调递增；缓存键用）。</summary>
    long Revision { get; }

    /// <summary>颜色、透明姿态和代次的同代快照。</summary>
    PageColorSnapshot Snapshot => new(Current, BodyTransparent, Revision);
}
