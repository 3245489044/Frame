#nullable enable

using System.Drawing;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 背景视图的**位图能力面**（载体私有）：CPU 光栅与发布侧都只经同一条能力面取像素源，
/// 不再各自对 <see cref="SurfaceBackdropView"/> 具体类型做类型判断。
/// <para>与只读契约 <c>IBackdropView.CopyToRgba</c> 共用同一实例：GPU/发布走 RGBA 契约，
/// CPU 走本能力面（避免整块拷贝），两者不再形成「契约 + 具体实现」两条平行路径。</para>
/// </summary>
internal interface IBackdropBitmapSource
{
    /// <summary>视图背后的位图（借用引用，调用方不得释放）。</summary>
    Bitmap? TryGetBitmap();

    /// <summary>视图在位图中的矩形（源像素坐标；与 <c>IBackdropView.SourceBounds</c> 同值）。</summary>
    Rectangle SourceBounds { get; }

    /// <summary>裁片在**场坐标**里的左上角（直读视图 = <see cref="SourceBounds"/> 左上角；scratch 视图 = 被复用的原始矩形左上角）。</summary>
    Point FieldOrigin { get; }
}
