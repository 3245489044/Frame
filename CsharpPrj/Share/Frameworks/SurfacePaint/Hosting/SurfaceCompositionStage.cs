#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Share.SurfacePaint.Geometry;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 窗口级合成阶段（显式顺序，载体无关）。
/// <para>与面内 5 相位正交：本枚举只描述「整窗如何成一张图、如何上屏」，
/// 不重复面内相位（Underlay/Fill/Edge/Overlay/Sheen）的语义。</para>
/// </summary>
public enum SurfaceCompositionStage
{
    /// <summary>几何/材质/深度/光 → 提交记录（UI 线程只交事实，不画像素）。</summary>
    Collect,

    /// <summary>逐卡产面（静态基面 / 动态叠加；由 Composer 在后台线程完成）。</summary>
    Faces,

    /// <summary>页场 + 各卡面 + 外阴影带 → 一张整窗位图（深度序单点）。</summary>
    Window,

    /// <summary>整窗一次上屏（每窗口每帧一次）。</summary>
    Present,
}

/// <summary>
/// 合成期构造参数（**构造期定值，无运行时开关**）。
/// <para><see cref="ComposedPresent"/> = true 时窗口走「整窗合成 + 单次上屏」；
/// false（默认）保留逐控件自绘贴图路径。两路径不得在同一宿主生命周期内切换。</para>
/// </summary>
public sealed record SurfaceCompositionOptions(bool ComposedPresent)
{
    /// <summary>默认（逐控件自绘；02/03 状态线未接通前不得翻转）。</summary>
    public static readonly SurfaceCompositionOptions Legacy = new(false);

    /// <summary>
    /// 进程级默认值：只在宿主构造时读一次环境变量 <c>SURFACE_COMPOSED_PRESENT=1</c> 才选整窗合成。
    /// </summary>
    public static SurfaceCompositionOptions Default { get; } = new(string.Equals(
        Environment.GetEnvironmentVariable("SURFACE_COMPOSED_PRESENT"), "1", StringComparison.Ordinal));
}

/// <summary>
/// 一张卡在**窗体客户区像素空间**里的合成输入（载体侧采集，合成器只读）。
/// </summary>
/// <param name="Key">卡片键（与 <see cref="SurfaceCardFace.Key"/> 同源）。</param>
/// <param name="CardPx">卡矩形（窗体客户区像素）。</param>
/// <param name="ClipPx">祖先裁剪矩形（窗体客户区像素；null ⇒ 只受窗体客户区约束）。</param>
/// <param name="ClientSize">控件客户区尺寸（像素；期望面尺寸的输入）。</param>
/// <param name="Scale">像素 / DIP（与载体视口 Scale 同值）。</param>
public readonly record struct SurfaceComposedCard(
    string Key,
    Rectangle CardPx,
    Rectangle? ClipPx,
    Size ClientSize,
    float Scale);

/// <summary>
/// 整窗合成器（**窗口像素唯一生产点**）：页场一次、每卡面一次、外阴影带一次，按深度序落一张位图。
/// <para>顺序真源 = <see cref="SurfaceFrameSnapshot.OrderedKeys"/>（由 Composer 输出），
/// 本类不自算排序、不读载体 z-order。</para>
/// </summary>
public static class SurfaceWindowComposition
{
    private static readonly object Gate = new();
    private static readonly Dictionary<(int Width, int Height), Bitmap> Targets = new();

    private static long _composes;
    private static long _facesDrawn;
    private static long _cardsSkipped;
    private static long _poolMisses;

    /// <summary>整窗合成次数（判据：每次上屏恰一次合成）。</summary>
    public static long ComposeCount => System.Threading.Interlocked.Read(ref _composes);

    /// <summary>累计落笔的卡面数（判据：不随控件重绘次数增长）。</summary>
    public static long FacesDrawn => System.Threading.Interlocked.Read(ref _facesDrawn);

    /// <summary>因面缺失/尺寸不匹配跳过的卡数（不伪造像素）。</summary>
    public static long CardsSkipped => System.Threading.Interlocked.Read(ref _cardsSkipped);

    /// <summary>目标缓冲未命中池的次数（稳态应为 0）。</summary>
    public static long PoolMisses => System.Threading.Interlocked.Read(ref _poolMisses);

    /// <summary>
    /// 把一帧合成到整窗目标（复用池化缓冲）：页场 → 深度序卡面 → 外阴影带，各落一次。
    /// </summary>
    /// <param name="snapshot">窗口帧快照。</param>
    /// <param name="cards">载体侧合成输入（键与快照一致；可缺 = 该卡跳过）。</param>
    /// <param name="target">整窗目标（由 <see cref="Rent"/> 取得，绘制后归还 <see cref="Return"/>）。</param>
    /// <returns>实际落笔的卡数。</returns>
    public static int Compose(
        SurfaceFrameSnapshot snapshot, IReadOnlyList<SurfaceComposedCard> cards, Bitmap target)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(cards);
        ArgumentNullException.ThrowIfNull(target);

        System.Threading.Interlocked.Increment(ref _composes);

        using var graphics = Graphics.FromImage(target);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.CompositingMode = CompositingMode.SourceOver;
        graphics.Clear(Color.Transparent);

        // 页场整窗一次（不再按控件数切片重贴）。
        if (snapshot.PageField is { } pageField
            && pageField.Width > 0 && pageField.Height > 0)
        {
            graphics.DrawImageUnscaled(pageField, 0, 0);
        }

        var drawn = 0;
        foreach (var card in cards)
        {
            if (!snapshot.Cards.TryGetValue(card.Key, out var face) || face.Inherited) continue;
            if (face.Face is not { } bitmap || bitmap.Width <= 0 || bitmap.Height <= 0)
            {
                System.Threading.Interlocked.Increment(ref _cardsSkipped);
                continue;
            }

            var expectedFace = SurfaceFaceGeometry.ExpectedFaceSizeOfCard(
                face.FaceBoundsDip, face.Bounds, card.ClientSize, card.Scale);
            var fit = SurfaceFaceGeometry.FitOfFace(card.CardPx, bitmap.Size, expectedFace);
            if (!fit.Matches)
            {
                // 与贴图门同一判据：面与当前几何不匹配 ⇒ 不落笔（宁露底色不错位）。
                System.Threading.Interlocked.Increment(ref _cardsSkipped);
                continue;
            }

            var saved = graphics.Save();
            try
            {
                if (card.ClipPx is { } clip)
                {
                    if (clip.Width <= 0 || clip.Height <= 0) continue;
                    graphics.SetClip(clip, CombineMode.Intersect);
                }

                // 外阴影带并入合成段：只落面外那圈，面内不双画。
                using (var band = SurfaceFaceGeometry.ShadowBandOfFace(card.CardPx, bitmap.Size))
                {
                    var bandSaved = graphics.Save();
                    try
                    {
                        graphics.SetClip(band, CombineMode.Intersect);
                        graphics.DrawImageUnscaled(bitmap, fit.OuterPx.Location);
                    }
                    finally
                    {
                        graphics.Restore(bandSaved);
                    }
                }

                graphics.DrawImageUnscaled(bitmap, fit.OuterPx.Location);
                drawn++;
            }
            finally
            {
                graphics.Restore(saved);
            }
        }

        System.Threading.Interlocked.Add(ref _facesDrawn, drawn);
        return drawn;
    }

    /// <summary>取得整窗目标（按尺寸分桶复用；稳态零分配）。</summary>
    /// <param name="size">整窗客户区像素尺寸。</param>
    public static Bitmap Rent(Size size)
    {
        if (size.Width <= 0 || size.Height <= 0) size = new Size(1, 1);
        lock (Gate)
        {
            if (Targets.TryGetValue((size.Width, size.Height), out var cached)) return cached;

            System.Threading.Interlocked.Increment(ref _poolMisses);
            var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
            Targets[(size.Width, size.Height)] = bitmap;
            return bitmap;
        }
    }

    /// <summary>归还目标（池化缓冲不在此释放；生命周期跟随进程，尺寸桶有界）。</summary>
    /// <param name="bitmap">由 <see cref="Rent"/> 取得的缓冲。</param>
    public static void Return(Bitmap? bitmap)
    {
        // 复用模型：缓冲区常驻池，归还为语义占位（禁止调用方 Dispose 池内缓冲）。
        _ = bitmap;
    }

    /// <summary>清空池（卸载/测试）。</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            foreach (var bitmap in Targets.Values) bitmap.Dispose();
            Targets.Clear();
        }
    }
}
