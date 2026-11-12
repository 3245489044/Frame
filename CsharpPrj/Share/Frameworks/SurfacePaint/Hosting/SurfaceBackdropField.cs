#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 背景场最小内核（唯一定义点）：**写入矩形 / 按矩形求值 / 版本号**。
/// <para>
/// 分层玻璃原先「每卡裁一张位图」；改成本接口后，累加内容只存在一份场里，
/// 卡只携带裁剪矩形与原点，求值返回<strong>只读视图</strong>（不复制像素、不新分配缓冲）。
/// </para>
/// <para>
/// 实现可替换：将来由函数化场内核（VirtualMatrix 那条线）实现同一接口即可接入，
/// 本层不引用任何尚未存在的类型。
/// </para>
/// </summary>
public interface IBackdropField : IDisposable
{
    /// <summary>场覆盖的像素尺寸（原点恒为 0,0）。</summary>
    Size Size { get; }

    /// <summary>内容版本（建场取背景帧版本；每次成功写入推进；仅作缓存键，不含帧号）。</summary>
    long Version { get; }

    /// <summary>把一个像素源写入场的目标矩形（合成语义由实现决定）。</summary>
    /// <param name="source">像素源（调用方持有，写入后即可释放）。</param>
    /// <param name="destination">目标矩形（场像素坐标）。</param>
    /// <param name="reason">失败原因码。</param>
    bool TryWrite(Bitmap source, Rectangle destination, out string reason);

    /// <summary>按矩形求值：返回只读视图，**不复制整窗缓冲**。</summary>
    /// <param name="rect">请求矩形（场像素坐标；实现会与场边界求交）。</param>
    /// <param name="view">只读视图（成功时非空；不持有像素所有权）。</param>
    /// <param name="reason">失败原因码。</param>
    bool TryEvaluate(Rectangle rect, out SurfaceBackdropView? view, out string reason);
}

/// <summary>
/// 块缓存背景场（<see cref="IBackdropField"/> 的本地实现）：一张整窗累加位图 + 按矩形只读求值。
/// <para>
/// **分配口径**：整窗位图只在建场时分配一次；<see cref="TryReset"/> 让同一实例跨帧复用
/// （尺寸不变 ⇒ 零分配，只把上一帧写过的矩形从底图复原），<see cref="TryEvaluate"/> 也不分配位图，
/// 返回的 <see cref="SurfaceBackdropView"/> 只是对同一块像素的受限视图。
/// 回退用的旧裁片路径 <see cref="TryCropLegacy"/> 仍按卡分配（仅开关关闭时走）。
/// </para>
/// <para>所有失败都返回 false + 原因码，不抛异常。</para>
/// </summary>
public sealed class SurfaceBackdropField : IBackdropField
{
    private static long _wholeWindowAllocations;
    private static long _legacyCropAllocations;
    private static long _viewEvaluations;
    private static long _evaluateBufferAllocations;
    private static long _copiedBytes;
    private static long _incrementalResets;
    private static long _fullRebuilds;
    private static long _restoredAreaPx;

    private readonly Bitmap _canvas;
    private readonly object _sync = new();

    /// <summary>本帧已写入的矩形：下一帧复位时按它们逐块复原，取代整窗 Clear + 整窗 Blit。</summary>
    private readonly List<Rectangle> _writes = new();

    private long _version;
    private long _writes_count;
    private long _baseVersion;
    private int _disposed;

    private SurfaceBackdropField(Bitmap canvas, long seedVersion)
    {
        _canvas = canvas;
        _version = seedVersion;
        _baseVersion = seedVersion;
    }

    /// <summary>整窗尺寸位图的累计分配次数（诊断/验收：单帧应为常数 1，与卡数无关）。</summary>
    public static long WholeWindowAllocationCount => Interlocked.Read(ref _wholeWindowAllocations);

    /// <summary>旧裁片路径的逐卡位图累计分配次数（诊断/回退对照）。</summary>
    public static long LegacyCropAllocationCount => Interlocked.Read(ref _legacyCropAllocations);

    /// <summary>只读视图求值累计次数（诊断/验收：单帧应等于参与分层的卡数）。</summary>
    public static long ViewEvaluationCount => Interlocked.Read(ref _viewEvaluations);

    /// <summary>求值输出缓冲累计分配次数（诊断/验收：复用一块，应≈尺寸变化次数，不按卡计）。</summary>
    public static long EvaluateBufferAllocationCount => Interlocked.Read(ref _evaluateBufferAllocations);

    /// <summary>场侧累计拷贝字节数（诊断/验收：逐卡口径对比用；不含引擎桥的 shm 上传）。</summary>
    public static long CopiedBytes => Interlocked.Read(ref _copiedBytes);

    /// <summary>按失效矩形复位的累计次数（诊断：与 <see cref="FullRebuildCount"/> 对比即得增量命中率）。</summary>
    public static long IncrementalResetCount => Interlocked.Read(ref _incrementalResets);

    /// <summary>整窗重建的累计次数（诊断：背景版本变化或首帧才应增长）。</summary>
    public static long FullRebuildCount => Interlocked.Read(ref _fullRebuilds);

    /// <summary>复位时从底图复原的累计像素数（诊断：整窗口径的对照量）。</summary>
    public static long RestoredAreaPixels => Interlocked.Read(ref _restoredAreaPx);

    internal static void NoteWholeWindowAllocation() => Interlocked.Increment(ref _wholeWindowAllocations);

    internal static void NoteEvaluateBufferAllocation() => Interlocked.Increment(ref _evaluateBufferAllocations);

    internal static void NoteCopyBytes(long bytes) => Interlocked.Add(ref _copiedBytes, bytes);

    internal static void NoteViewEvaluation() => Interlocked.Increment(ref _viewEvaluations);

    /// <summary>清空诊断计数器（测试/对照用）。</summary>
    public static void ResetDiagnosticCounters()
    {
        Interlocked.Exchange(ref _wholeWindowAllocations, 0);
        Interlocked.Exchange(ref _legacyCropAllocations, 0);
        Interlocked.Exchange(ref _viewEvaluations, 0);
        Interlocked.Exchange(ref _evaluateBufferAllocations, 0);
        Interlocked.Exchange(ref _copiedBytes, 0);
        Interlocked.Exchange(ref _incrementalResets, 0);
        Interlocked.Exchange(ref _fullRebuilds, 0);
        Interlocked.Exchange(ref _restoredAreaPx, 0);
    }

    /// <summary>
    /// 建场：以 <paramref name="background"/> 的位图**立即整窗拷贝**为底
    /// （背景源会替换并释放旧帧，不能持有借用位图）。
    /// </summary>
    /// <param name="background">背景帧（须为 bitmap 载荷）。</param>
    /// <param name="reason">失败原因码。</param>
    public static SurfaceBackdropField? Create(SurfaceTextureFrame? background, out string reason)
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
            Interlocked.Increment(ref _wholeWindowAllocations);
            using (var graphics = Graphics.FromImage(canvas))
            {
                // 先铺不透明黑再叠背景：裁片任何位置都不得留透明（玻璃 Clamp 采样会吸入黑/错误色）。
                graphics.CompositingMode = CompositingMode.SourceOver;
                graphics.Clear(Color.Black);
                graphics.DrawImageUnscaled(source, 0, 0);
            }

            Interlocked.Increment(ref _fullRebuilds);
            return new SurfaceBackdropField(canvas, frame.Version);
        }
        catch (Exception ex)
        {
            canvas?.Dispose();
            reason = "create-failed:" + ex.GetType().Name;
            return null;
        }
    }

    /// <summary>
    /// 跨帧复位到「底图」状态（**复用本实例的位图，不分配**）：
    /// 背景版本未变 ⇒ 只把上一帧写入过的矩形逐块从底图复原；版本/尺寸变化 ⇒ 重建底图并整窗复位。
    /// <para>尺寸变化返回 false（"size-changed"）：调用方应丢弃本实例重建，降级口径与 <see cref="Create"/> 一致。</para>
    /// </summary>
    /// <param name="background">新一帧的背景帧（须为 bitmap 载荷）。</param>
    /// <param name="reason">失败原因码。</param>
    public bool TryReset(SurfaceTextureFrame? background, out string reason)
    {
        reason = string.Empty;
        if (Volatile.Read(ref _disposed) == 1)
        {
            reason = "field-disposed";
            return false;
        }

        if (background is not { Available: true } frame || frame.Content is not Bitmap source)
        {
            reason = "base-unavailable";
            return false;
        }

        if (source.Width != _canvas.Width || source.Height != _canvas.Height)
        {
            reason = "size-changed";
            return false;
        }

        try
        {
            lock (_sync)
            {
                if (_baseVersion == frame.Version)
                {
                    RestoreWritesLocked(source);
                    _version = frame.Version;
                    Interlocked.Increment(ref _incrementalResets);
                    return true;
                }

                using (var graphics = Graphics.FromImage(_canvas))
                {
                    graphics.CompositingMode = CompositingMode.SourceOver;
                    graphics.Clear(Color.Black);
                    graphics.DrawImageUnscaled(source, 0, 0);
                }

                _baseVersion = frame.Version;
                _version = frame.Version;
                _writes.Clear();
                Interlocked.Increment(ref _fullRebuilds);
                NoteCopyBytes((long)_canvas.Width * _canvas.Height * 4);
                return true;
            }
        }
        catch (Exception ex)
        {
            reason = "reset-failed:" + ex.GetType().Name;
            return false;
        }
    }

    /// <summary>
    /// 把上一帧写过的矩形复原成「黑底 + 背景」：逐块填黑再贴回背景对应区域。
    /// <para>用 <see cref="Graphics.FillRectangle(Brush, Rectangle)"/> 而非 <c>Graphics.Clear</c>：
    /// <c>Clear</c> 无视裁剪区，会把整窗清成黑色（先前的整窗清屏正是要消除的成本）。</para>
    /// <para>调用方须持 <see cref="_sync"/>；rect 已在写入时与画布求交，不会越界。</para>
    /// </summary>
    private void RestoreWritesLocked(Bitmap source)
    {
        if (_writes.Count == 0) return;
        using var graphics = Graphics.FromImage(_canvas);
        graphics.CompositingMode = CompositingMode.SourceOver;
        long restored = 0;
        for (var i = 0; i < _writes.Count; i++)
        {
            var rect = _writes[i];
            graphics.FillRectangle(BlackBrush, rect);
            graphics.DrawImage(source, rect, rect, GraphicsUnit.Pixel);
            restored += (long)rect.Width * rect.Height;
        }

        Interlocked.Add(ref _restoredAreaPx, restored);
        NoteCopyBytes(restored * 4);
        _writes.Clear();
    }

    /// <summary>不透明黑（背景底色的唯一来源，与 <see cref="Create"/> 的清屏同色）。</summary>
    private static readonly SolidBrush BlackBrush = new(Color.Black);

    /// <inheritdoc />
    public Size Size => new(_canvas.Width, _canvas.Height);

    /// <inheritdoc />
    public long Version => Interlocked.Read(ref _version);

    /// <summary>已成功写入次数（诊断）。</summary>
    public long WriteCount => Interlocked.Read(ref _writes_count);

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

        try
        {
            lock (_sync)
            {
                using var graphics = Graphics.FromImage(_canvas);
                graphics.CompositingMode = CompositingMode.SourceOver;
                graphics.DrawImageUnscaled(source, destination.X, destination.Y);
                // 记账「本帧改过的矩形」：下一帧复位只复原这些块，不再整窗 Clear + 整窗 Blit。
                var touched = Rectangle.Intersect(
                    destination, new Rectangle(0, 0, _canvas.Width, _canvas.Height));
                if (touched.Width > 0 && touched.Height > 0) _writes.Add(touched);
            }

            // 同口径：把"写入时的卡面拷贝"也计入场侧拷贝字节（旧实现不计，导致与稀疏后端不可比）。
            NoteCopyBytes((long)source.Width * source.Height * 4);
            Interlocked.Increment(ref _writes_count);
            Interlocked.Increment(ref _version);
            return true;
        }
        catch (Exception ex)
        {
            reason = "write-failed:" + ex.GetType().Name;
            return false;
        }
    }

    /// <inheritdoc />
    public bool TryEvaluate(Rectangle rect, out SurfaceBackdropView? view, out string reason)
    {
        view = null;
        reason = string.Empty;
        if (Volatile.Read(ref _disposed) == 1)
        {
            reason = "disposed";
            return false;
        }

        rect.Intersect(new Rectangle(0, 0, _canvas.Width, _canvas.Height));
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            reason = "crop-empty";
            return false;
        }

        view = new SurfaceBackdropView(_canvas, rect);
        Interlocked.Increment(ref _viewEvaluations);
        return true;
    }

    /// <summary>
    /// 旧裁片路径（仅 <c>SURFACE_LAYERED_BACKDROP_FIELD=off</c> 回退用）：
    /// 每调用一次新分配一张裁片位图，所有权随返回值转移给调用方。
    /// <para>公开只为「新旧路径对照」可实测；正常路径一律用 <see cref="TryEvaluate"/>。</para>
    /// </summary>
    /// <param name="rect">请求矩形（与场边界求交）。</param>
    /// <param name="reason">失败原因码。</param>
    public Bitmap? TryCropLegacy(Rectangle rect, out string reason)
    {
        reason = string.Empty;
        if (Volatile.Read(ref _disposed) == 1)
        {
            reason = "disposed";
            return null;
        }

        rect.Intersect(new Rectangle(0, 0, _canvas.Width, _canvas.Height));
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            reason = "crop-empty";
            return null;
        }

        Bitmap? crop = null;
        try
        {
            crop = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
            Interlocked.Increment(ref _legacyCropAllocations);
            using (var graphics = Graphics.FromImage(crop))
            {
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.DrawImageUnscaled(_canvas, -rect.X, -rect.Y);
            }

            NoteCopyBytes((long)rect.Width * rect.Height * 4);
            return crop;
        }
        catch
        {
            crop?.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _canvas.Dispose();
    }
}

/// <summary>
/// 背景场的**只读视图**：描述「某块场像素」的尺寸与位置，不持有像素所有权，也不提供任何写入面。
/// <para>
/// 消费方（引擎桥）只能把它按行拷成 RGBA；视图本身不分配缓冲。
/// 场释放后视图失效（层合成器保证视图不跨卡/不跨帧存活）。
/// </para>
/// </summary>
public sealed class SurfaceBackdropView
{
    private readonly Bitmap _source;
    private readonly Rectangle _sourceRect;

    internal SurfaceBackdropView(Bitmap source, Rectangle sourceRect)
    {
        _source = source;
        _sourceRect = sourceRect;
    }

    /// <summary>视图宽（像素）。</summary>
    public int Width => _sourceRect.Width;

    /// <summary>视图高（像素）。</summary>
    public int Height => _sourceRect.Height;

    /// <summary>视图在场像素坐标中的矩形（诊断/断言）。</summary>
    public Rectangle SourceBounds => _sourceRect;

    /// <summary>按视图尺寸换算的 RGBA 字节数（诊断/断言）。</summary>
    public int ByteCount => _sourceRect.Width * _sourceRect.Height * 4;

    /// <summary>
    /// 把视图像素就地读成 RGBA（直通拷贝，不分配中间行缓冲；目标长度须为 <see cref="ByteCount"/>）。
    /// <para>场位图为预乘 BGRA，这里做去预乘 + 通道交换，与旧裁片路径写出的 shm 内容一致。</para>
    /// <para>只读操作：不修改视图、不修改场，可安全用于任何消费方。</para>
    /// </summary>
    public void CopyToRgba(byte[] destination)
    {
        var rowLength = _sourceRect.Width * 4;
        if (destination.Length < rowLength * _sourceRect.Height) return;

        var data = _source.LockBits(_sourceRect, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            for (var y = 0; y < _sourceRect.Height; y++)
            {
                var target = y * rowLength;
                Marshal.Copy(data.Scan0 + y * data.Stride, destination, target, rowLength);
                for (var x = 0; x < rowLength; x += 4)
                {
                    var b = destination[target + x];
                    var g = destination[target + x + 1];
                    var r = destination[target + x + 2];
                    var a = destination[target + x + 3];
                    if (a is > 0 and < 255)
                    {
                        r = (byte)Math.Min(255, (r * 255 + a / 2) / a);
                        g = (byte)Math.Min(255, (g * 255 + a / 2) / a);
                        b = (byte)Math.Min(255, (b * 255 + a / 2) / a);
                    }

                    destination[target + x] = r;
                    destination[target + x + 1] = g;
                    destination[target + x + 2] = b;
                    destination[target + x + 3] = a;
                }
            }
        }
        finally
        {
            _source.UnlockBits(data);
        }
    }
}
