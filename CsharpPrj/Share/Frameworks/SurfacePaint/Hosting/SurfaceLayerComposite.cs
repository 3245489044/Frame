#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text;
using System.Threading;
using MathematicalAlgorithms.Lighting;
using Share.Conversation.Rendering.Surface;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 分层累加器（B 路线 MVP）：整窗位图 = 背景底 + 已渲染卡面，按层序对外提供**裁片 backrop**。
/// <para>
/// 拓扑：一次 <c>Compose</c> 建一个实例（不跨 tick 复用）；按深度升序逐卡
/// `Crop`（渲染前，取"已经叠进画布的下层"）→ 渲染 → `Put`（渲染后叠入）。因此裁片里
/// 永远不含本卡自身（无自反馈）；深度并列时按 (面积↓, Key) 全序保证「只取更早叠入的层」。
/// </para>
/// <para>
/// 版本：用「背景版本 + 已叠入卡的 (Key, Fingerprint)」做稳定指纹，再经进程内单调分配器换成长版本号。
/// 静止时同一内容得到同一版本 ⇒ 引擎/泵缓存命中；**禁止**把帧号写进版本（会永久 miss）。
/// </para>
/// <para>
/// 所有失败都返回 false/null + 原因码，**不向调用方抛异常**；调用方据此退回窗口级背景（现状行为）。
/// </para>
/// </summary>
public sealed class SurfaceLayerComposite : IDisposable
{
    /// <summary>整体开关（环境变量 <c>SURFACE_LAYERED_BACKDROP=off|0|false|no</c> 关闭；默认开）。</summary>
    internal const string SwitchVariable = "SURFACE_LAYERED_BACKDROP";

    /// <summary>背景模糊外扩（DIP）：玻璃 t0/t1 为 1/2 分辨率双 pass，需采到卡外一圈。</summary>
    internal const float BlurMarginDip = 24f;

    /// <summary>指纹→版本表的容量上限（超出整体清空；版本仍单调）。</summary>
    private const int VersionTableCapacity = 8192;

    private static long _versionSeed = Environment.TickCount64 << 16;
    private static readonly ConcurrentDictionary<string, long> Versions = new(StringComparer.Ordinal);
    private static int _enabled = ReadSwitch();

    private readonly Bitmap _canvas;
    private readonly SurfaceViewport _viewport;
    private readonly float _scale;
    private readonly long _baseVersion;
    private readonly List<LayerStamp> _layers = new();

    private long _version;
    private bool _disposed;

    private SurfaceLayerComposite(Bitmap canvas, SurfaceViewport viewport, long baseVersion)
    {
        _canvas = canvas;
        _viewport = viewport;
        _scale = viewport.Scale;
        _baseVersion = baseVersion;
        _version = VersionOf(0);
    }

    /// <summary>分层路径总开关（off 时 Composer 完全走原路径，效果等同当前 D1）。</summary>
    internal static bool Enabled
    {
        get => Volatile.Read(ref _enabled) == 1;
        set => Volatile.Write(ref _enabled, value ? 1 : 0);
    }

    /// <summary>分层路径开关的只读对外视图（载体据此决定背景采集通道；开关判定仍只有 <see cref="Enabled"/> 一处）。</summary>
    public static bool LayeredBackdropEnabled => Enabled;

    /// <summary>已叠入的层数（诊断）。</summary>
    internal int LayerCount => _layers.Count;

    /// <summary>当前累加内容的稳定版本（诊断/断言）。</summary>
    internal long Version => _version;

    /// <summary>
    /// 建累加器：以 <paramref name="background"/> 的位图**立即整窗拷贝**为底
    /// （背景源会替换并释放旧帧，不能持有借用位图）。
    /// </summary>
    /// <param name="background">背景帧（须为 bitmap 载荷）。</param>
    /// <param name="viewport">窗口视口（坐标换算唯一依据）。</param>
    /// <param name="reason">失败原因码。</param>
    internal static SurfaceLayerComposite? Create(
        SurfaceTextureFrame? background, SurfaceViewport viewport, out string reason)
    {
        reason = string.Empty;
        if (!Enabled)
        {
            reason = "disabled";
            return null;
        }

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

        if (!viewport.IsValid)
        {
            reason = "viewport-invalid";
            return null;
        }

        Bitmap? canvas = null;
        try
        {
            canvas = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppPArgb);
            using (var graphics = Graphics.FromImage(canvas))
            {
                // 先铺不透明黑再叠背景：裁片任何位置都不得留透明（玻璃 Clamp 采样会吸入黑/错误色）。
                graphics.CompositingMode = CompositingMode.SourceOver;
                graphics.Clear(Color.Black);
                graphics.DrawImageUnscaled(source, 0, 0);
            }

            return new SurfaceLayerComposite(canvas, viewport, frame.Version);
        }
        catch (Exception ex)
        {
            canvas?.Dispose();
            reason = "create-failed:" + ex.GetType().Name;
            return null;
        }
    }

    /// <summary>
    /// 叠入一张卡面（按 <see cref="SurfaceCardFace.Bounds"/> 定位，阴影外扩由面尺寸反推，与贴图侧同源）。
    /// </summary>
    /// <param name="face">已渲染的卡面（内部即时拷贝像素，不持有 Bitmap）。</param>
    /// <param name="reason">失败原因码。</param>
    internal bool Put(SurfaceCardFace face, out string reason)
    {
        reason = string.Empty;
        if (_disposed)
        {
            reason = "disposed";
            return false;
        }

        if (face.Face is not { } bitmap || bitmap.Width <= 0 || bitmap.Height <= 0)
        {
            reason = "face-null";
            return false;
        }

        try
        {
            var targetWidth = Math.Max(1, (int)Math.Round(face.Bounds.Width * _scale));
            var targetHeight = Math.Max(1, (int)Math.Round(face.Bounds.Height * _scale));
            // 与 SurfacePaintSession 贴图同源：面尺寸 - 控件尺寸 ⇒ pad（引擎按阴影可达半径外扩目标）。
            var padX = Math.Max(0, (bitmap.Width - targetWidth) / 2);
            var padY = Math.Max(0, (bitmap.Height - targetHeight) / 2);
            var x = (int)Math.Round(face.Bounds.X * _scale) - padX;
            var y = (int)Math.Round(face.Bounds.Y * _scale) - padY;

            using (var graphics = Graphics.FromImage(_canvas))
            {
                graphics.CompositingMode = CompositingMode.SourceOver;
                graphics.DrawImageUnscaled(bitmap, x, y);
            }

            _layers.Add(new LayerStamp(face.Key, face.Depth, face.Fingerprint));
            _version = VersionOf(_layers.Count);
            return true;
        }
        catch (Exception ex)
        {
            reason = "put-failed:" + ex.GetType().Name;
            return false;
        }
    }

    /// <summary>
    /// 裁一张卡的背后内容（<c>bounds ⊕ (shadowPad + blurMargin)</c>），包成
    /// <c>Kind=ParentSnapshot / Transport=bitmap</c> 的纹理帧；调用方在渲染返回后立即 Dispose。
    /// </summary>
    /// <param name="card">卡片几何（宿主客户区 DIP）。</param>
    /// <param name="padPx">阴影外扩（像素；与帧泵同源）。</param>
    /// <param name="blurMarginPx">模糊外扩（像素）。</param>
    /// <param name="reason">失败原因码。</param>
    internal SurfaceBackdropLease? Crop(
        SurfaceCardGeometry card, int padPx, int blurMarginPx, out string reason)
    {
        reason = string.Empty;
        if (_disposed)
        {
            reason = "disposed";
            return null;
        }

        try
        {
            var x = (int)Math.Round(card.BoundsDip.X * _scale);
            var y = (int)Math.Round(card.BoundsDip.Y * _scale);
            var width = Math.Max(1, (int)Math.Round(card.BoundsDip.Width * _scale));
            var height = Math.Max(1, (int)Math.Round(card.BoundsDip.Height * _scale));

            var inflate = Math.Max(0, padPx) + Math.Max(0, blurMarginPx);
            var rect = Rectangle.Inflate(new Rectangle(x, y, width, height), inflate, inflate);
            rect.Intersect(new Rectangle(0, 0, _canvas.Width, _canvas.Height));
            if (rect.Width <= 0 || rect.Height <= 0)
            {
                reason = "crop-empty";
                return null;
            }

            var crop = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
            try
            {
                using (var graphics = Graphics.FromImage(crop))
                {
                    graphics.CompositingMode = CompositingMode.SourceCopy;
                    graphics.DrawImageUnscaled(_canvas, -rect.X, -rect.Y);
                }
            }
            catch
            {
                crop.Dispose();
                throw;
            }

            // 原点：裁片左上角的**屏幕 DIP**；帧泵再减卡片渲染目标原点 ⇒ 得到裁片相对目标原点的偏移。
            var frame = new SurfaceTextureFrame(
                SurfaceTextureKind.ParentSnapshot,
                new SurfaceLightCoverage(rect.X, rect.Y, rect.Width, rect.Height),
                _viewport.HostDpi > 0 ? _viewport.HostDpi : 96,
                (float)(_viewport.HostOriginXDip + rect.X / _scale),
                (float)(_viewport.HostOriginYDip + rect.Y / _scale),
                _version,
                crop,
                "bitmap",
                string.Empty,
                "layer-composite");
            return new SurfaceBackdropLease(frame, rect);
        }
        catch (Exception ex)
        {
            reason = "crop-failed:" + ex.GetType().Name;
            return null;
        }
    }

    /// <summary>深度严格小于 <paramref name="depth"/> 的内容版本（稳定指纹 + 单调分配；不含帧号）。</summary>
    /// <param name="depth">卡片父链深度。</param>
    internal long VersionFor(int depth)
    {
        var count = 0;
        for (var i = 0; i < _layers.Count; i++)
        {
            if (_layers[i].Depth < depth) count++;
        }

        return VersionOf(count);
    }

    /// <summary>按本材质层栈取阴影外扩像素（与帧泵 <c>ShadowPaddingPixels</c> 同源算法）。</summary>
    /// <param name="material">已解析材质（可空 ⇒ 0）。</param>
    /// <param name="scale">DIP → 像素。</param>
    internal static int ShadowPaddingPixels(ResolvedMaterial? material, float scale)
    {
        if (material is null || scale <= 0f) return 0;

        var specs = ResolvedLayerSpecProjection.ParseCached(material.Layers).Specs;
        var reach = 0f;
        for (var i = 0; i < specs.Count; i++)
        {
            var spec = specs[i];
            if (spec.Kind != LayerPrimitive.Shadow) continue;
            var candidate = SurfaceShadowGeometryMath.ReachDip(spec.Blur, spec.Spread, spec.OffsetX, spec.OffsetY);
            if (candidate > reach) reach = candidate;
        }

        return SurfaceShadowGeometryMath.ToPaddingPixels(reach, scale);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _layers.Clear();
        _canvas.Dispose();
    }

    private long VersionOf(int layerCount)
    {
        var builder = new StringBuilder(64 + layerCount * 48);
        builder.Append("layer|").Append(_baseVersion);
        for (var i = 0; i < layerCount && i < _layers.Count; i++)
        {
            builder.Append('|').Append(_layers[i].Key).Append(':').Append(_layers[i].Fingerprint);
        }

        return VersionFrom(builder.ToString());
    }

    /// <summary>内容指纹 → 单调版本号（同一指纹恒等 ⇒ 静止时命中缓存；新内容递增）。</summary>
    private static long VersionFrom(string fingerprint)
    {
        if (Versions.TryGetValue(fingerprint, out var existing)) return existing;

        var next = Interlocked.Increment(ref _versionSeed);
        var stored = Versions.GetOrAdd(fingerprint, next);
        if (Versions.Count > VersionTableCapacity) Versions.Clear();
        return stored;
    }

    private static int ReadSwitch()
    {
        var value = Environment.GetEnvironmentVariable(SwitchVariable);
        if (string.IsNullOrWhiteSpace(value)) return 1;

        return value.Trim().ToLowerInvariant() switch
        {
            "off" or "0" or "false" or "no" or "disabled" => 0,
            _ => 1,
        };
    }

    private readonly record struct LayerStamp(string Key, int Depth, string Fingerprint);
}

/// <summary>
/// 裁片租约（所有权壳）：<see cref="Frame"/> 的 <c>Content</c> 是本租约独有的 Bitmap，
/// <see cref="Dispose"/> 即释放；调用方必须在后端渲染返回后立刻释放（禁止跨帧持有）。
/// </summary>
internal sealed class SurfaceBackdropLease : IDisposable
{
    private bool _disposed;

    internal SurfaceBackdropLease(SurfaceTextureFrame frame, Rectangle cropBounds)
    {
        Frame = frame;
        CropBounds = cropBounds;
    }

    /// <summary>裁片纹理帧（<c>Kind=ParentSnapshot</c>、<c>Transport=bitmap</c>）。</summary>
    internal SurfaceTextureFrame Frame { get; }

    /// <summary>裁片在累加画布中的像素矩形（诊断）。</summary>
    internal Rectangle CropBounds { get; }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (Frame.Content is IDisposable bitmap) bitmap.Dispose();
    }
}
