#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Threading;
using MathematicalAlgorithms.Lighting;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Geometry;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 下层像素端口（合成侧 → 效果的唯一交付形态）：效果不再自行 Crop/Put，
/// 只消费本端口给出的**只读快照**（含代次 / 裁剪 / 几何），并把自己的成品面交回
/// <see cref="Commit"/> 由合成侧叠入。
/// <para>语义边界：<see cref="SnapshotFor"/> 返回的像素是本卡**之前**已叠入的内容（永不含自身）；
/// 代次 <see cref="SurfaceLowerLayerSnapshot.Generation"/> 唯一标识该快照对应的下层内容版本。</para>
/// </summary>
public interface ISurfaceLowerLayerSource
{
    /// <summary>
    /// 取本卡下层的只读快照（<c>卡矩形 ⊕ 阴影外扩 + 模糊外扩</c>）。
    /// </summary>
    /// <param name="card">卡片几何（宿主客户区 DIP）。</param>
    /// <param name="padPx">阴影外扩（像素；与帧泵同源）。</param>
    /// <param name="blurMarginPx">模糊外扩（像素）。</param>
    /// <param name="clipDip">祖先裁剪（屏幕 DIP；null ⇒ 只受窗口边界约束）。</param>
    /// <param name="reason">失败原因码。</param>
    SurfaceLowerLayerSnapshot? SnapshotFor(
        SurfaceCardGeometry card, int padPx, int blurMarginPx, Rectangle? clipDip, out string reason);

    /// <summary>把本卡成品面交回合成侧叠入（失败 ⇒ false + 原因码，不抛出）。</summary>
    /// <param name="face">已渲染的卡面。</param>
    /// <param name="reason">失败原因码。</param>
    bool Commit(SurfaceCardFace face, out string reason);
}

/// <summary>
/// 下层只读快照：合成侧交给效果的**唯一像素形态**（带代次 / 裁剪 / 几何）。
/// <para>所有权：<see cref="Frame"/> 的 <c>Content</c> 在 <c>cache</c>/<c>sparse</c> 后端是只读视图，
/// 在 <c>legacy</c> 后端是本次裁片独有的位图；两种形态都由 <see cref="Dispose"/> 归还。
/// <strong>禁跨帧持有</strong>。</para>
/// </summary>
public sealed class SurfaceLowerLayerSnapshot : IDisposable
{
    private bool _disposed;

    internal SurfaceLowerLayerSnapshot(
        SurfaceTextureFrame frame,
        Rectangle cropPx,
        Rectangle cardBoundsPx,
        Rectangle clipPx,
        long generation,
        float scale,
        int dpi,
        bool coversBlurMargin)
    {
        Frame = frame;
        CropPx = cropPx;
        CardBoundsPx = cardBoundsPx;
        ClipPx = clipPx;
        Generation = generation;
        Scale = scale;
        Dpi = dpi;
        CoversBlurMargin = coversBlurMargin;
    }

    /// <summary>裁片纹理帧（<c>Kind=ParentSnapshot</c>、<c>Transport=bitmap</c>）。</summary>
    public SurfaceTextureFrame Frame { get; }

    /// <summary>裁片在累加画布中的像素矩形。</summary>
    public Rectangle CropPx { get; }

    /// <summary>本卡矩形（像素；裁片几何的定位基准）。</summary>
    public Rectangle CardBoundsPx { get; }

    /// <summary>裁片与祖先裁剪的交集（像素）；空 = 本卡整卡被祖先裁掉。</summary>
    public Rectangle ClipPx { get; }

    /// <summary>该快照对应的下层内容代次（稳定指纹 + 单调分配；不含帧号）。</summary>
    public long Generation { get; }

    /// <summary>像素 / DIP 比（与快照同一视口）。</summary>
    public float Scale { get; }

    /// <summary>快照 DPI。</summary>
    public int Dpi { get; }

    /// <summary>裁片是否完整覆盖「卡 + 模糊外扩」（false = 触到窗口/裁剪边界，边缘带无像素）。</summary>
    public bool CoversBlurMargin { get; }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (Frame.Content is IDisposable bitmap) bitmap.Dispose();
    }
}

/// <summary>
/// 分层累加器：背景场 + 已渲染卡面，按层序对外提供**下层只读快照**（<see cref="ISurfaceLowerLayerSource"/>）。
/// <para>
/// 后端三选一（<see cref="FieldSwitchVariable"/>）：<c>cache</c>（默认，本地块缓存：整窗累加位图 + 只读视图）/
/// <c>sparse</c>（函数化场内核：稀疏层掩码 + 按窗口合成）/ <c>legacy</c>（每卡新分配一张裁片位图）。
/// </para>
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
public sealed class SurfaceLayerComposite : IDisposable, ISurfaceLowerLayerSource
{
    /// <summary>整体开关（环境变量 <c>SURFACE_LAYERED_BACKDROP=off|0|false|no</c> 关闭；默认开）。</summary>
    internal const string SwitchVariable = "SURFACE_LAYERED_BACKDROP";

    /// <summary>
    /// 背景场后端开关（环境变量 <c>SURFACE_LAYERED_BACKDROP_FIELD</c>）：
    /// 默认 <c>cache</c>（本地块缓存：整窗累加位图 + 只读视图）/ <c>sparse</c>（函数化场内核）/
    /// <c>off|0|false|no</c>（旧逐卡裁片）。
    /// <para>分层总开关 <see cref="SwitchVariable"/> 不受影响；任何后端失败都降级到块缓存，不抛出。</para>
    /// <para><b>为什么默认 cache</b>：实测同场景 sparse 与 cache 的整窗分配（1/frame）与逐卡位图分配（0）相同，
    /// 但场侧拷贝 cache=0 B/卡、sparse≈728KB/卡；函数化在该场景无任一指标更优，故不做默认。</para>
    /// </summary>
    internal const string FieldSwitchVariable = "SURFACE_LAYERED_BACKDROP_FIELD";

    /// <summary>背景场后端模式。</summary>
    internal enum FieldMode
    {
        /// <summary>旧逻辑：每卡新分配一张裁片位图。</summary>
        Legacy = 0,

        /// <summary>本地块缓存：整窗累加位图 + 只读视图求值（默认）。</summary>
        Cache = 1,

        /// <summary>函数化场内核：稀疏层掩码 + 按窗口求值（开关显式启用）。</summary>
        Sparse = 2,
    }

    /// <summary>背景模糊外扩（DIP）：玻璃 t0/t1 为 1/2 分辨率双 pass，需采到卡外一圈。</summary>
    internal const float BlurMarginDip = 24f;

    /// <summary>指纹→版本表的容量上限（超出整体清空；版本仍单调）。</summary>
    private const int VersionTableCapacity = 8192;

    private static long _versionSeed = Environment.TickCount64 << 16;
    private static readonly ConcurrentDictionary<string, long> Versions = new(StringComparer.Ordinal);
    private static int _enabled = ReadSwitch(SwitchVariable);
    private static int _fieldMode = ReadFieldMode();

    private readonly IBackdropField _field;
    private readonly IBackdropFieldWriter? _writer;
    private readonly SurfaceBackdropField? _legacyCropSource;
    private readonly FieldMode _mode;
    private readonly SurfaceViewport _viewport;
    private readonly float _scale;
    private readonly SurfaceRasterSpace _raster;
    private readonly long _baseVersion;
    private readonly List<LayerStamp> _layers = new();
    private readonly bool _ownsField;

    private long _version;
    private bool _disposed;

    private SurfaceLayerComposite(
        IBackdropField field, SurfaceBackdropField? legacyCropSource, FieldMode mode,
        SurfaceViewport viewport, long baseVersion, bool ownsField = true)
    {
        _field = field;
        // 写面是载体私有能力（像素源为 Bitmap）：读面契约在中性层，故按能力探测而不是把 Bitmap 写进契约。
        _writer = field as IBackdropFieldWriter;
        _legacyCropSource = legacyCropSource;
        _mode = mode;
        _viewport = viewport;
        _scale = viewport.Scale;
        _raster = SurfaceRasterSpace.FromRatio(viewport.Scale);
        _baseVersion = baseVersion;
        _ownsField = ownsField;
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

    /// <summary>
    /// 背景场后端（只读对外视图 + 测试/对照可写）：<c>cache</c>（默认）/ <c>sparse</c> / <c>legacy</c>。
    /// <para><c>legacy</c> = 回到旧裁片（每卡一张位图）。空值或非法值按默认 <c>cache</c> 处理。</para>
    /// </summary>
    public static string BackdropFieldBackend
    {
        get => Volatile.Read(ref _fieldMode) switch
        {
            0 => "legacy",
            1 => "cache",
            _ => "sparse",
        };
        set => Volatile.Write(ref _fieldMode, ParseFieldMode(value));
    }

    /// <summary>新求值路径是否启用（<c>legacy</c> 之外的所有后端）。</summary>
    public static bool BackdropFieldEnabled
    {
        get => Volatile.Read(ref _fieldMode) != (int)FieldMode.Legacy;
        set => Volatile.Write(
            ref _fieldMode, value ? (int)FieldMode.Cache : (int)FieldMode.Legacy);
    }

    /// <summary>已叠入的层数（诊断）。</summary>
    internal int LayerCount => _layers.Count;

    /// <summary>当前累加内容的稳定版本（诊断/断言）。</summary>
    internal long Version => _version;

    /// <summary>
    /// 建累加器：把背景帧交给 <see cref="SurfaceBackdropField"/> 建**一份**整窗场
    /// （背景源会替换并释放旧帧，不能持有借用位图）。
    /// </summary>
    /// <param name="background">背景帧（须为 bitmap 载荷）。</param>
    /// <param name="viewport">窗口视口（坐标换算唯一依据）。</param>
    /// <param name="reason">失败原因码。</param>
    internal static SurfaceLayerComposite? Create(
        SurfaceTextureFrame? background, SurfaceViewport viewport, out string reason)
        => Create(background, viewport, null, out reason);

    /// <summary>
    /// 建累加器（复用外部背景场）：<paramref name="reusableField"/> 由调用方跨帧持有并已复位到「底图」状态，
    /// 本实例不拥有它（<see cref="Dispose"/> 不释放场），避免每帧重建整窗位图。
    /// <para>复用只在 <c>cache</c> 后端生效：<c>sparse</c>/<c>legacy</c> 仍走各自路径（复用会改变其像素语义）。</para>
    /// </summary>
    /// <param name="background">背景帧（须为 bitmap 载荷）。</param>
    /// <param name="viewport">窗口视口。</param>
    /// <param name="reusableField">外部持有的块缓存背景场（尺寸须与背景一致）。</param>
    /// <param name="reason">失败原因码。</param>
    internal static SurfaceLayerComposite? Create(
        SurfaceTextureFrame? background, SurfaceViewport viewport, SurfaceBackdropField? reusableField,
        out string reason)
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

        var requested = (FieldMode)Volatile.Read(ref _fieldMode);
        if (reusableField is not null && requested == FieldMode.Cache)
        {
            // 尺寸前提由场的持有方保证：组合器在复用前用 TryResetBackdropField 判过尺寸，
            // 不符就 Dispose 重建，只有同尺寸的场才会传到本处。
            // 本处不再做第二次判定——同一判据两处执行时，这里的 field-size-mismatch 在唯一调用路径上
            // 永远不可达，只会让人误以为这里也在兜底。
            return new SurfaceLayerComposite(
                reusableField, null, FieldMode.Cache, viewport, frame.Version, ownsField: false);
        }

        var effective = requested;
        IBackdropField? field = null;
        SurfaceBackdropField? legacySource = null;

        if (requested == FieldMode.Sparse)
        {
            field = SparseBackdropField.Create(frame, out var sparseReason);
            if (field is null)
            {
                // 只降级、不抛出：内核后端失败 ⇒ 回本地块缓存。
                effective = FieldMode.Cache;
                reason = "sparse-fallback:" + sparseReason;
            }
        }

        if (field is null)
        {
            legacySource = SurfaceBackdropField.Create(frame, out var cacheReason);
            if (legacySource is null)
            {
                if (reason.Length == 0) reason = cacheReason;
                return null;
            }

            field = legacySource;
        }

        return new SurfaceLayerComposite(field, legacySource, effective, viewport, frame.Version);
    }

    /// <summary>
    /// 叠入一张卡面（按 <see cref="SurfaceCardFace.Bounds"/> 定位，阴影外扩由面尺寸反推，与贴图侧同源）。
    /// </summary>
    /// <param name="face">已渲染的卡面（内部即时拷贝像素，不持有 Bitmap）。</param>
    /// <param name="reason">失败原因码。</param>
    public bool Commit(SurfaceCardFace face, out string reason)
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
            // 取整只走 SurfaceRasterSpace（03 §3.1）：贴图与裁片必须落同一格点，否则两侧各取一次整就出 1px 缝。
            var target = _raster.Rect(face.Bounds);
            // 外扩只从几何真源反推一次（SurfaceFaceGeometry.PadOfFace），不再各写一遍减法。
            var pad = SurfaceFaceGeometry.PadOfFace(bitmap.Size, target.Size);
            var x = target.X - pad.X;
            var y = target.Y - pad.Y;

            if (_writer is null)
            {
                reason = "field-not-writable";
                return false;
            }

            if (!_writer.TryWrite(bitmap, new Rectangle(x, y, bitmap.Width, bitmap.Height), out var writeReason))
            {
                reason = "put-failed:" + writeReason;
                return false;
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
    /// 取一张卡的下层只读快照（<c>bounds ⊕ (shadowPad + blurMargin)</c>），带代次 / 裁剪 / 几何。
    /// <para>默认返回**只读视图**：不分配裁片位图，卡只携带裁剪矩形与原点。
    /// <c>SURFACE_LAYERED_BACKDROP_FIELD=off</c> 时回到旧逻辑：每卡新分配一张裁片位图（所有权归快照）。</para>
    /// <para>快照只含本卡**之前**已叠入的内容（永不含自身）；调用方在渲染返回后立即 Dispose。</para>
    /// </summary>
    /// <param name="card">卡片几何（宿主客户区 DIP）。</param>
    /// <param name="padPx">阴影外扩（像素；与帧泵同源）。</param>
    /// <param name="blurMarginPx">模糊外扩（像素）。</param>
    /// <param name="clipDip">祖先裁剪（屏幕 DIP；null ⇒ 只受窗口边界约束）。</param>
    /// <param name="reason">失败原因码。</param>
    public SurfaceLowerLayerSnapshot? SnapshotFor(
        SurfaceCardGeometry card, int padPx, int blurMarginPx, Rectangle? clipDip, out string reason)
    {
        reason = string.Empty;
        if (_disposed)
        {
            reason = "disposed";
            return null;
        }

        try
        {
            // 取整只走 SurfaceRasterSpace（03 §3.1）：与 Put 同一格点，外扩/交集都基于同一矩形。
            var cardRect = _raster.Rect(card.BoundsDip);

            var inflate = Math.Max(0, padPx) + Math.Max(0, blurMarginPx);
            var inflated = Rectangle.Inflate(cardRect, inflate, inflate);
            var rect = Rectangle.Intersect(
                inflated, new Rectangle(0, 0, _field.Size.Width, _field.Size.Height));
            if (rect.Width <= 0 || rect.Height <= 0)
            {
                reason = "crop-empty";
                return null;
            }

            // 触边即「边缘带无像素」：消费方据此降级，而不是把窗口外的透明区当内容模糊。
            var coversBlurMargin = rect.Width == inflated.Width && rect.Height == inflated.Height;
            var clipPx = clipDip is { } clip
                ? Rectangle.Intersect(rect, _raster.Rect(clip))
                : rect;
            var dpi = _viewport.HostDpi > 0 ? _viewport.HostDpi : 96;

            if (_mode != FieldMode.Legacy)
            {
                if (!_field.TryEvaluate(rect, out var view, out var evaluateReason) || view is null)
                {
                    reason = evaluateReason;
                    return null;
                }

                // 原点：裁片左上角的**屏幕 DIP**；帧泵再减卡片渲染目标原点 ⇒ 得到裁片相对目标原点的偏移。
                // Coverage 口径 = 屏幕 DIP（与 SurfaceTextureFrame 契约一致）；场/视图的像素尺寸只用于裁片，
                // 不写进 Coverage：消费方按「像素 ÷ Coverage(DIP)」求 DPI 比。
                // 场坐标原点（不是 scratch 的局部读取矩形）：发布键/模糊身份与帧原点都只认它。
                var fieldOrigin = view is IBackdropBitmapSource bitmapView
                    ? bitmapView.FieldOrigin
                    : view.SourceBounds.Location;
                var viewFrame = new SurfaceTextureFrame(
                    SurfaceTextureKind.ParentSnapshot,
                    new SurfaceLightCoverage(
                        fieldOrigin.X / _scale,
                        fieldOrigin.Y / _scale,
                        view.Width / _scale,
                        view.Height / _scale),
                    dpi,
                    (float)(_viewport.HostOriginXDip + fieldOrigin.X / _scale),
                    (float)(_viewport.HostOriginYDip + fieldOrigin.Y / _scale),
                    _version,
                    view,
                    "bitmap",
                    string.Empty,
                    "layer-composite-view");
                return new SurfaceLowerLayerSnapshot(
                    viewFrame, new Rectangle(fieldOrigin, new Size(view.Width, view.Height)), cardRect, clipPx,
                    _version, _scale, dpi, coversBlurMargin);
            }

            Bitmap? crop = null;
            var cropReason = string.Empty;
            if (_legacyCropSource is not null)
            {
                crop = _legacyCropSource.TryCropLegacy(rect, out cropReason);
            }

            if (crop is null)
            {
                reason = cropReason.Length > 0 ? cropReason : "legacy-unavailable";
                return null;
            }

            var cropBounds = rect;
            var frame = new SurfaceTextureFrame(
                SurfaceTextureKind.ParentSnapshot,
                new SurfaceLightCoverage(
                    cropBounds.X / _scale,
                    cropBounds.Y / _scale,
                    crop.Width / _scale,
                    crop.Height / _scale),
                dpi,
                (float)(_viewport.HostOriginXDip + cropBounds.X / _scale),
                (float)(_viewport.HostOriginYDip + cropBounds.Y / _scale),
                _version,
                crop,
                "bitmap",
                string.Empty,
                "layer-composite");
            return new SurfaceLowerLayerSnapshot(
                frame, cropBounds, cardRect, clipPx, _version, _scale, dpi, coversBlurMargin);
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

    /// <summary>当前背景场（复用模式下是调用方持有的同一实例；只读诊断/续帧用）。</summary>
    internal SurfaceBackdropField? CacheField => _field as SurfaceBackdropField;

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _layers.Clear();
        if (_ownsField) _field.Dispose();
        // Cache/Legacy 模式下两者是同一个对象（只释放一次）；复用模式下 _field 归调用方，不在此释放。
        if (!ReferenceEquals(_field, _legacyCropSource)) _legacyCropSource?.Dispose();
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

    private static int ParseFieldMode(string? value)
    {
        // 默认 cache：sparse 在同场景无任一指标更优（整窗分配 1、逐卡 0 相同，拷贝 728KB/卡 vs 0），
        // 故不做默认；显式 SURFACE_LAYERED_BACKDROP_FIELD=sparse 才启用函数化后端。
        if (string.IsNullOrWhiteSpace(value)) return (int)FieldMode.Cache;

        return value.Trim().ToLowerInvariant() switch
        {
            "off" or "0" or "false" or "no" or "disabled" or "legacy" => (int)FieldMode.Legacy,
            "sparse" => (int)FieldMode.Sparse,
            _ => (int)FieldMode.Cache,
        };
    }

    private static int ReadFieldMode()
        => ParseFieldMode(Environment.GetEnvironmentVariable(FieldSwitchVariable));

    private static int ReadSwitch(string variable)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(value)) return 1;

        return value.Trim().ToLowerInvariant() switch
        {
            "off" or "0" or "false" or "no" or "disabled" => 0,
            _ => 1,
        };
    }

    private readonly record struct LayerStamp(string Key, int Depth, string Fingerprint);
}


