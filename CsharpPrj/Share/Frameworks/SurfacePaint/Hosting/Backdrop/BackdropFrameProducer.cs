#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Threading;
using Modules.Frameworks.Frame.Capture;
using MathematicalAlgorithms.Surface;
using SurfacePaint.Contracts;
using UiBackend;

namespace Share.SurfacePaint.Hosting.Backdrop;

/// <summary>背板内容来源端口（载体实现；生产者只画、不认窗体；实现只转发，不加判定）。</summary>
public interface IBackdropContentSource
{
    /// <summary>窗口是否可采（未释放且句柄存在）。</summary>
    bool IsReady { get; }

    Size ClientSizePx { get; }

    int Dpi { get; }

    bool TryGetScreenOrigin(out Point origin, out Exception? error);

    Color PageBaseColor { get; }

    /// <summary>声明页场（真实像素层）；返回 null 时 <paramref name="state"/> 给出缺席原因。</summary>
    Bitmap? ResolvePageField(Size size, out string state);

    /// <summary>页场之上、玻璃面之下的非玻璃层落笔（WinForms 用 WM_PRINT）。</summary>
    void PaintLayers(Graphics canvas, Size canvasSize, SurfaceBackdropKind source, ref BackdropLayerResult result);
}

/// <summary>控件树落笔事实（进 <see cref="SurfaceBackdropFacts"/> 的 controls/excluded/failed）。</summary>
public struct BackdropLayerResult
{
    public int Painted;
    public int Excluded;
    public int Failed;
    public string? FirstFailure;
    public long CopyBytes;
}

/// <summary>
/// 背板帧生产内核（层 2）：缓存键、内容版本、分类、失败帧与退休的唯一实现。
/// <para>只依赖像素与既有内核（<see cref="CapturePassPolicy"/> / <see cref="RetirementQueue"/> /
/// <see cref="BackdropContentSampling"/>），不引用 <c>Form/Control/Timer</c>。</para>
/// </summary>
public sealed class BackdropFrameProducer
{
    private static readonly CapturePassPolicy Policy =
        CapturePassPolicy.ForInterval(SurfacePaintSession.BackdropRefreshMs);

    /// <summary>帧版本序列（单一来源；只服务缓存键与引擎帧 token）。</summary>
    private static long _version;

    [ThreadStatic] private static bool _capturing;

    /// <summary>当前线程是否处于控件树采集（真重入闸）。</summary>
    public static bool IsCapturing => _capturing;

    /// <summary>
    /// 本 producer 能真实产出的来源集合（**唯一能力事实**）。
    /// </summary>
    public static readonly IReadOnlySet<SurfaceBackdropKind> ProducibleSources =
        new HashSet<SurfaceBackdropKind>
        {
            SurfaceBackdropKind.PageField,
            SurfaceBackdropKind.ParentComposite,
            SurfaceBackdropKind.WindowComposite,
        };

    private readonly IBackdropContentSource _source;

    private readonly object _sync = new();

    /// <summary>生产单飞闸：同实例重入/并发时返回当前事实，不再分配第二张位图。</summary>
    private int _producing;

    private readonly FrameSlot _slot = new();

    private readonly RetirementQueue<SurfaceTextureFrame> _retired = new(Policy, DisposeFrame);

    private long _contentVersion;

    public BackdropFrameProducer(IBackdropContentSource source) => _source = source;

    /// <summary>通知「本窗口背后内容变了」：下一拍重建，不再命中缓存。</summary>
    public void NotifyContentChanged() => Interlocked.Increment(ref _contentVersion);

    /// <summary>上一次背板帧距现在多少毫秒（未产出过 ⇒ -1，不得填 0）。</summary>
    public long LastAgeMs()
    {
        lock (_sync)
        {
            return _slot.At == 0 ? -1 : Environment.TickCount64 - _slot.At;
        }
    }

    /// <summary>当前背板事实（只读投影；不做任何采集推进）。</summary>
    /// <remarks>优先级固定：成功帧 → 失败帧 → Unavailable；失败帧只是显式降级态，不参与缓存命中。</remarks>
    public SurfaceTextureFrame Current()
    {
        lock (_sync)
        {
            return _slot.Frame ?? _slot.Failure ?? SurfaceTextureFrame.Unavailable;
        }
    }

    /// <summary>释放缓存位图并清空退休队列。</summary>
    public void Reset()
    {
        lock (_sync)
        {
            DisposeFrame(_slot.Frame);
            _slot.Frame = null;
            DisposeFrame(_slot.Failure);
            _slot.Failure = null;
            _slot.PageFieldSignature = 0L;
            _slot.HasPageField = false;
            _slot.At = 0;
            _retired.Clear();
        }
    }

    public static SurfaceCarrierLoc FrameGeometry(Size clientPx, int dpi, Point screenOriginPx)
    {
        var scale = SurfaceLocMath.DipsPerPixel(dpi);
        return SurfaceLocMath.CarrierOf(
            screenOriginPx.X, screenOriginPx.Y, clientPx.Width, clientPx.Height, scale, dpi);
    }

    /// <summary>
    /// 背板主驱动：缓存命中 → 返帧；否则按「页底 + 声明页场 + 非玻璃层」重建一帧。
    /// <para>缓存键 = 客户区尺寸 / DPI / 屏幕原点 / 内容版本 / 页场签名 / 页场有无 / 来源。</para>
    /// </summary>
    public SurfaceTextureFrame Produce(SurfaceBackdropKind source, out long copyBytes, out long allocBytes)
    {
        if (Interlocked.CompareExchange(ref _producing, 1, 0) != 0)
        {
            copyBytes = 0;
            allocBytes = 0;
            return Current();
        }

        try
        {
            return ProduceCore(source, out copyBytes, out allocBytes);
        }
        finally
        {
            Volatile.Write(ref _producing, 0);
        }
    }

    private SurfaceTextureFrame ProduceCore(SurfaceBackdropKind source, out long copyBytes, out long allocBytes)
    {
        copyBytes = 0;
        allocBytes = 0;
        if (!_source.IsReady)
        {
            return BuildUnavailable(SurfaceCaptureReason.NotReady);
        }

        var treeSource = IsTreeSource(source);
        if (!ProducibleSources.Contains(source))
        {
            return new SurfaceTextureFrame(
                SurfaceTextureKind.None,
                new SurfaceLightCoverage(0f, 0f, 1f, 1f),
                96,
                0f,
                0f,
                0L,
                null,
                string.Empty,
                "backdrop-source-unsupported",
                "source=" + SurfaceBackdropFieldRules.TokenOf(source));
        }

        var size = _source.ClientSizePx;
        if (size.Width <= 0 || size.Height <= 0)
        {
            return BuildUnavailable(SurfaceCaptureReason.EmptyWindow);
        }

        var dpi = _source.Dpi > 0 ? _source.Dpi : 96;
        if (!_source.TryGetScreenOrigin(out var origin, out var geometryError))
        {
            return BuildUnavailable(SurfaceCaptureReason.GeometryFailed, geometryError);
        }

        var now = Environment.TickCount64;
        var contentVersion = Volatile.Read(ref _contentVersion);
        var pageField = _source.ResolvePageField(size, out var pageFieldState);
        var pageFieldSignature = pageField is null ? 0L : BackdropContentSampling.SignatureOf(pageField);

        lock (_sync)
        {
            var slot = _slot;
            var geometrySame = slotGeometryMatches(slot, size, dpi, origin, source);
            if (slot.At != 0
                && slot.HasPageField == (pageField is not null)
                && slot.PageFieldSignature == pageFieldSignature
                && slot.ContentVersionAt == contentVersion
                && geometrySame)
            {
                // 失败帧不参与缓存命中：失败后下一拍必须重试，否则首拍失败会粘住整个内容版本周期。
                return slot.Frame ?? SurfaceTextureFrame.Unavailable;
            }

            // 采集间隔是重建判据（帧内核单源）：几何/来源未变时，页场像素变化最多每 IntervalMs 采一次。
            // 显式内容版本（NotifyContentChanged）不受节流：主题/内容切换必须立刻可见。
            if (slot.At != 0
                && geometrySame
                && slot.ContentVersionAt == contentVersion
                && slot.HasPageField == (pageField is not null)
                && Policy.IntervalMs > 0
                && now - slot.At < Policy.IntervalMs
                && slot.Frame is not null)
            {
                return slot.Frame;
            }
        }

        if (pageField is null && !treeSource)
        {
            // 页场本拍不可用：**不要**把已经产出的好帧换成失败帧。
            lock (_sync)
            {
                var previous = _slot.Frame;
                if (previous is not null
                    && previous.Content is Bitmap previousBitmap
                    && previousBitmap.Width == size.Width && previousBitmap.Height == size.Height
                    && previous.Dpi == dpi)
                {
                    return previous;
                }
            }

            var missing = new SurfaceBackdropFacts(
                SurfaceBackdropCodes.Of(SurfaceCaptureReason.InProgress),
                0, 0, 0, 0, 0, 0, string.Empty, 0, 0, 0)
            {
                PageField = pageFieldState,
                PageDiffering = -1,
            };
            // 首拍尚未等到页场：这是「等待」，不是「不可用」；不得存失败帧，也不得推进缓存身份。
            return Build(missing) with { Reason = SurfaceSourceStateRules.TokenPending };
        }

        Bitmap? bitmap = null;
        var layerResult = default(BackdropLayerResult);
        var previousCapturing = _capturing;
        if (treeSource) _capturing = true;
        try
        {
            bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
            allocBytes = 4L * size.Width * size.Height;
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.CompositingMode = CompositingMode.SourceCopy;
                using (var brush = new SolidBrush(_source.PageBaseColor))
                {
                    graphics.FillRectangle(brush, 0, 0, size.Width, size.Height);
                }

                graphics.CompositingMode = CompositingMode.SourceOver;
                graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                if (pageField is not null)
                {
                    graphics.DrawImageUnscaled(pageField, 0, 0);
                }

                // 控件树来源：按声明只采非玻璃控件（玻璃面及其子树是本层自身/前景，采进来会双写）。
                if (treeSource)
                {
                    _source.PaintLayers(graphics, size, source, ref layerResult);
                }
            }

            var stride = BackdropContentSampling.StrideOf(size.Width, size.Height);
            var evidence = BackdropContentSampling.Sample(bitmap, _source.PageBaseColor, stride);
            var samples = BackdropContentSampling.SampleCount(size.Width, size.Height, stride);
            copyBytes = 12L * size.Width * size.Height + layerResult.CopyBytes;

            var verdict = SurfaceBackdropContentClassifier.Classify(evidence);

            var facts = new SurfaceBackdropFacts(
                SurfaceBackdropCodes.Token(verdict.Verdict, verdict.Reason),
                layerResult.Painted, layerResult.Excluded, 0, 0, 0, layerResult.Failed,
                layerResult.FirstFailure ?? string.Empty, samples, 0, treeSource ? 1 : 0)
            {
                PageField = pageFieldState,
                PageDiffering = evidence.Differing,
            };

            if (!SurfaceBackdropCodes.IsSuccess(verdict.Verdict))
            {
                bitmap.Dispose();
                bitmap = null;
                return StoreFailure(
                    Build(facts) with { ContentState = verdict.Content }, source);
            }

            var geometry = FrameGeometry(size, dpi, origin);
            var frame = new SurfaceTextureFrame(
                SurfaceTextureKind.ParentSnapshot,
                new SurfaceLightCoverage(0f, 0f, geometry.WidthDip, geometry.HeightDip),
                geometry.Dpi,
                geometry.ScreenXDip,
                geometry.ScreenYDip,
                NextVersion(),
                bitmap,
                "bitmap",
                string.Empty,
                facts.Format() + ";source=" + SurfaceBackdropFieldRules.TokenOf(source))
            {
                ContentState = verdict.Content,
            };

            lock (_sync)
            {
                if (_slot.Frame is { } previous) _retired.Push(previous);
                DisposeFrame(_slot.Failure);
                _slot.Frame = frame;
                _slot.Failure = null;
                _slot.Width = size.Width;
                _slot.Height = size.Height;
                _slot.Dpi = dpi;
                _slot.ScreenOriginPx = origin;
                _slot.ContentVersionAt = contentVersion;
                _slot.Source = source;
                _slot.PageFieldSignature = pageFieldSignature;
                _slot.HasPageField = pageField is not null;
                _slot.Version = frame.Version;
                _slot.At = now;
            }

            return frame;
        }
        catch (Exception ex)
        {
            bitmap?.Dispose();
            var facts = new SurfaceBackdropFacts(
                SurfaceBackdropCodes.Token(SurfaceCaptureVerdict.Unavailable, SurfaceCaptureReason.Failed),
                0, 0, 0, 0, 0, 1, ex.GetType().Name, 0, 0, 0);
            return StoreFailure(Build(facts), source);
        }
        finally
        {
            _capturing = previousCapturing;
        }
    }

    private static SurfaceTextureFrame Build(SurfaceBackdropFacts facts)
        => new(
            SurfaceTextureKind.None,
            new SurfaceLightCoverage(0f, 0f, 1f, 1f),
            96,
            0f,
            0f,
            0L,
            null,
            string.Empty,
            SurfaceSourceStateRules.TokenUnavailable,
            facts.Format());

    private static SurfaceTextureFrame BuildUnavailable(SurfaceCaptureReason reason, Exception? error = null)
        => Build(new SurfaceBackdropFacts(
            SurfaceBackdropCodes.Of(reason),
            0, 0, 0, 0, 0, error is null ? 0 : 1, error?.GetType().Name ?? string.Empty, 0, 0, 0));

    private SurfaceTextureFrame StoreFailure(SurfaceTextureFrame failure, SurfaceBackdropKind source = SurfaceBackdropKind.PageField)
    {
        failure = failure with
        {
            Detail = failure.Detail + ";source=" + SurfaceBackdropFieldRules.TokenOf(source),
        };
        lock (_sync)
        {
            DisposeFrame(_slot.Failure);
            _slot.Failure = failure;
            // 失败不写成功缓存身份：不推进 At / 签名 / 内容版本 / 来源。
            // 下一拍必须重新尝试；上一张成功帧保持原缓存键与年龄。
            if (_slot.Frame is null)
            {
                _slot.Source = source;
            }
        }

        return failure;
    }

    private static void DisposeFrame(SurfaceTextureFrame? frame)
    {
        if (frame?.Content is Image image) image.Dispose();
    }

    private static long NextVersion() => Interlocked.Increment(ref _version);

    /// <summary>重置版本序列（卸载/测试；版本只服务缓存身份与帧 token）。</summary>
    public static void ResetVersion() => Interlocked.Exchange(ref _version, 0);

    private static bool IsTreeSource(SurfaceBackdropKind source)
        => source is SurfaceBackdropKind.ParentComposite or SurfaceBackdropKind.WindowComposite;

    private static bool slotGeometryMatches(
        FrameSlot slot, Size size, int dpi, Point origin, SurfaceBackdropKind source)
        => slot.Width == size.Width
           && slot.Height == size.Height
           && slot.Dpi == dpi
           && slot.ScreenOriginPx == origin
           && slot.Source == source;

    private sealed class FrameSlot
    {
        internal SurfaceTextureFrame? Frame;
        internal SurfaceTextureFrame? Failure;
        internal int Width;
        internal int Height;
        internal int Dpi;
        internal Point ScreenOriginPx;
        internal long ContentVersionAt;
        internal long PageFieldSignature;
        internal bool HasPageField;
        internal SurfaceBackdropKind Source;
        internal long Version;
        internal long At;
    }
}
