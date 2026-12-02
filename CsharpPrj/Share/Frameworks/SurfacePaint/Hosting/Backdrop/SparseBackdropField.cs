#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Threading;
using FunctionFieldKernel;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 函数化背景场：<see cref="IBackdropField"/> 的稀疏后端（内核 <see cref="SparseField{T}"/>）。
/// <para>
/// 值域是**离散层掩码**（每格一个 <c>ulong</c>，位序 = 卡入场合顺序 = Depth 升序），
/// 与内核"离散 ID/标志位、floor 最近邻"的定位一致；插值会造出假层，故只用最近邻。
/// </para>
/// <para>
/// 不维护整窗累加位图：求值时才把「背景子矩形 + 命中层的卡面（深度序）」就地合成到**一块复用缓冲**，
/// 因此单帧内不产生逐卡位图分配；背景只在建场时整窗拷贝一次（背景源会被替换/释放，不能持有借用位图）。
/// </para>
/// <para>
/// 精度口径：场格 = 64×64 像素宏格，写入时把卡面覆盖到的宏格置位（超集）。
/// 求值为超集 ⇒ 只可能多画一次"被裁空"的卡面，不会漏画；像素仍按同一深度序 SourceOver，与累加位图逐位一致。
/// </para>
/// <para>所有失败返回 false + 原因码，不抛异常（分层路径只降级）。</para>
/// </summary>
public sealed class SparseBackdropField : IBackdropField, IBackdropFieldWriter
{
    /// <summary>场格边长（像素）：一个宏格 = 一个内核格。</summary>
    private const int MacroCellPixels = 64;

    /// <summary>掩码位宽上限：每帧最多 64 个分层卡。</summary>
    private const int MaxLayers = 64;

    private readonly SparseField<ulong> _field = new(null, FieldChunkMath.DefaultChunkSize);
    private readonly Bitmap _background;
    private readonly int _width;
    private readonly int _height;
    private readonly List<FaceLayer> _faces = new();

    // ── 剖面计数器（逐卡口径分解，测试/文档引用） ──────────────
    private static long _backgroundCopyBytes;
    private static long _overlayCopyBytes;
    private static long _facesScanned;
    private static long _facesDrawn;
    private static long _facesSkippedByRect;
    private static long _backgroundOnlyViews;

    /// <summary>求值时铺背景子矩形累计写入字节（= Σ 裁剪区面积 × 4）。</summary>
    public static long BackgroundCopyBytes => Interlocked.Read(ref _backgroundCopyBytes);

    /// <summary>零拷贝快路径次数（裁剪区未被任何卡面覆盖，直接对背景源出视图）。</summary>
    public static long BackgroundOnlyViews => Interlocked.Read(ref _backgroundOnlyViews);

    /// <summary>求值时叠卡面累计写入字节（= Σ 卡面 ∩ 裁剪区）。</summary>
    public static long OverlayCopyBytes => Interlocked.Read(ref _overlayCopyBytes);

    /// <summary>逐卡求值时扫描过的层数累计（含被宏格掩码/矩形过滤掉的）。</summary>
    public static long FacesScanned => Interlocked.Read(ref _facesScanned);

    /// <summary>实际画入的层数累计。</summary>
    public static long FacesDrawn => Interlocked.Read(ref _facesDrawn);

    /// <summary>宏格掩码命中但矩形不相交、未画的层数累计（超集代价，仅扫描不拷贝）。</summary>
    public static long FacesSkippedByRect => Interlocked.Read(ref _facesSkippedByRect);

    /// <summary>清空剖面计数器。</summary>
    public static void ResetProfileCounters()
    {
        Interlocked.Exchange(ref _backgroundCopyBytes, 0);
        Interlocked.Exchange(ref _overlayCopyBytes, 0);
        Interlocked.Exchange(ref _facesScanned, 0);
        Interlocked.Exchange(ref _facesDrawn, 0);
        Interlocked.Exchange(ref _facesSkippedByRect, 0);
        Interlocked.Exchange(ref _backgroundOnlyViews, 0);
    }

    private Bitmap? _scratch;
    private int _disposed;

    private SparseBackdropField(Bitmap background)
    {
        _background = background;
        _width = background.Width;
        _height = background.Height;
    }

    /// <summary>最近一次建场/求值的原因码（诊断）。</summary>
    public static string LastReason { get; private set; } = string.Empty;

    /// <inheritdoc />
    public Size Size => new(_width, _height);

    /// <summary>已入场层数（诊断）。</summary>
    public int LayerCount => _faces.Count;

    /// <summary>
    /// 建场：背景整窗拷贝一次（与块缓存实现同口径，计入整窗分配 1 次）。
    /// </summary>
    /// <param name="background">背景帧（须为 bitmap 载荷）。</param>
    /// <param name="reason">失败原因码。</param>
    public static SparseBackdropField? Create(SurfaceTextureFrame? background, out string reason)
    {
        reason = string.Empty;
        if (background is not { Available: true } frame)
        {
            reason = "base-unavailable";
            return null;
        }

        if (frame.Content is not Bitmap source || source.Width <= 0 || source.Height <= 0)
        {
            reason = "base-not-bitmap";
            return null;
        }

        Bitmap? canvas = null;
        try
        {
            canvas = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppPArgb);
            SurfaceBackdropField.NoteWholeWindowAllocation();
            using (var graphics = Graphics.FromImage(canvas))
            {
                graphics.CompositingMode = CompositingMode.SourceOver;
                graphics.Clear(Color.Black);
                graphics.DrawImageUnscaled(source, 0, 0);
            }

            LastReason = "sparse-ready";
            return new SparseBackdropField(canvas);
        }
        catch (Exception ex)
        {
            canvas?.Dispose();
            reason = "create-failed:" + ex.GetType().Name;
            LastReason = reason;
            return null;
        }
    }

    /// <inheritdoc />
    public bool TryWrite(Bitmap source, Rectangle destination, out string reason)
    {
        reason = string.Empty;
        if (Volatile.Read(ref _disposed) == 1)
        {
            reason = "field-disposed";
            return false;
        }

        if (source.Width <= 0 || source.Height <= 0 || destination.Width <= 0 || destination.Height <= 0)
        {
            reason = "write-empty";
            return false;
        }

        if (_faces.Count >= MaxLayers)
        {
            reason = "layer-limit";
            return false;
        }

        try
        {
            var bit = 1UL << _faces.Count;
            var rect = Rectangle.Intersect(destination, new Rectangle(0, 0, _width, _height));
            if (rect.Width <= 0 || rect.Height <= 0)
            {
                reason = "write-empty";
                return false;
            }

            // 宏格粒度置位：只建覆盖到的分块（未写的块不占内存）。
            var minX = rect.Left / MacroCellPixels;
            var minY = rect.Top / MacroCellPixels;
            var maxX = (rect.Right - 1) / MacroCellPixels;
            var maxY = (rect.Bottom - 1) / MacroCellPixels;
            for (var gy = minY; gy <= maxY; gy++)
            for (var gx = minX; gx <= maxX; gx++)
            {
                _field.Write(gx, gy, 0, _field.Evaluate(gx, gy, 0) | bit);
            }

            _faces.Add(new FaceLayer(source, destination.X, destination.Y, bit));
            return true;
        }
        catch (Exception ex)
        {
            reason = "write-failed:" + ex.GetType().Name;
            return false;
        }
    }

    /// <inheritdoc />
    public bool TryEvaluate(Rectangle rect, out IBackdropView? view, out string reason)
    {
        view = null;
        reason = string.Empty;
        if (Volatile.Read(ref _disposed) == 1)
        {
            reason = "disposed";
            return false;
        }

        rect.Intersect(new Rectangle(0, 0, _width, _height));
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            reason = "crop-empty";
            return false;
        }

        try
        {
            var mask = _faces.Count == 0 ? 0UL : MaskOf(rect);
            if (mask == 0UL)
            {
                // 裁剪区未被任何卡面覆盖 ⇒ 直接对背景源出只读视图，零拷贝、零缓冲。
                view = new SurfaceBackdropView(_background, rect);
                SurfaceBackdropField.NoteViewEvaluation();
                Interlocked.Increment(ref _backgroundOnlyViews);
                return true;
            }

            var scratch = EnsureScratch(rect.Width, rect.Height);
            using (var graphics = Graphics.FromImage(scratch))
            {
                // 1:1 整数矩形 blit：最近邻 + 整像素偏移，避免引入重采样（像素逐位稳定）。
                graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                graphics.PixelOffsetMode = PixelOffsetMode.Half;
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.DrawImage(_background, new Rectangle(0, 0, rect.Width, rect.Height),
                    rect.X, rect.Y, rect.Width, rect.Height, GraphicsUnit.Pixel);
                var regionBytes = (long)rect.Width * rect.Height * 4;
                SurfaceBackdropField.NoteCopyBytes(regionBytes);
                Interlocked.Add(ref _backgroundCopyBytes, regionBytes);

                graphics.CompositingMode = CompositingMode.SourceOver;
                // 入场顺序即 Depth 升序：按序合成与累加位图同序。
                foreach (var face in _faces)
                {
                    Interlocked.Increment(ref _facesScanned);
                    if ((mask & face.Bit) == 0UL) continue;
                    if (!DrawClipped(graphics, face, rect))
                    {
                        // 宏格掩码是超集：命中但像素矩形不相交 ⇒ 只多一次扫描，不产生拷贝。
                        Interlocked.Increment(ref _facesSkippedByRect);
                        continue;
                    }

                    Interlocked.Increment(ref _facesDrawn);
                }
            }

            // 读取矩形是 scratch 的局部 (0,0,w,h)，但位置身份必须是**场坐标**里的 rect 左上角：
            // 否则所有 scratch 视图的裁片原点都是 0，同尺寸不同位置会共用同一发布键/模糊身份。
            view = new SurfaceBackdropView(
                scratch, new Rectangle(0, 0, rect.Width, rect.Height), rect.Location);
            SurfaceBackdropField.NoteViewEvaluation();
            return true;
        }
        catch (Exception ex)
        {
            reason = "evaluate-failed:" + ex.GetType().Name;
            return false;
        }
    }

    /// <summary>把一块卡面按裁剪窗口画进复用缓冲（源/目标都按裁剪窗口夹紧，保证逐像素 1:1）。</summary>
    /// <returns>是否真的写入像素（矩形不相交时返回 false，不产生拷贝）。</returns>
    private static bool DrawClipped(Graphics graphics, FaceLayer face, Rectangle rect)
    {
        var dest = new Rectangle(face.X - rect.X, face.Y - rect.Y, face.Bitmap.Width, face.Bitmap.Height);
        var visible = Rectangle.Intersect(dest, new Rectangle(0, 0, rect.Width, rect.Height));
        if (visible.Width <= 0 || visible.Height <= 0) return false;

        var srcX = visible.X - dest.X;
        var srcY = visible.Y - dest.Y;
        graphics.DrawImage(face.Bitmap, visible, srcX, srcY, visible.Width, visible.Height, GraphicsUnit.Pixel);
        var bytes = (long)visible.Width * visible.Height * 4;
        SurfaceBackdropField.NoteCopyBytes(bytes);
        Interlocked.Add(ref _overlayCopyBytes, bytes);
        return true;
    }

    /// <summary>求裁剪窗口覆盖到的所有宏格掩码之并（超集，只可能多画不会漏画）。</summary>
    private ulong MaskOf(Rectangle rect)
    {
        var minX = rect.Left / MacroCellPixels;
        var minY = rect.Top / MacroCellPixels;
        var maxX = (rect.Right - 1) / MacroCellPixels;
        var maxY = (rect.Bottom - 1) / MacroCellPixels;

        var mask = 0UL;
        for (var gy = minY; gy <= maxY; gy++)
        for (var gx = minX; gx <= maxX; gx++)
        {
            mask |= _field.Evaluate(gx, gy, 0);
        }

        return mask;
    }

    /// <summary>复用缓冲：只在裁剪窗口变大时换新（记一次求值缓冲分配，不按卡计）。</summary>
    private Bitmap EnsureScratch(int width, int height)
    {
        if (_scratch is { } existing && existing.Width >= width && existing.Height >= height)
        {
            return existing;
        }

        var grown = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        SurfaceBackdropField.NoteEvaluateBufferAllocation();
        _scratch?.Dispose();
        _scratch = grown;
        return grown;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _background.Dispose();
        _scratch?.Dispose();
        _scratch = null;
        _faces.Clear();
    }

    private readonly struct FaceLayer
    {
        internal FaceLayer(Bitmap bitmap, int x, int y, ulong bit)
        {
            Bitmap = bitmap;
            X = x;
            Y = y;
            Bit = bit;
        }

        internal Bitmap Bitmap { get; }
        internal int X { get; }
        internal int Y { get; }
        internal ulong Bit { get; }
    }
}
