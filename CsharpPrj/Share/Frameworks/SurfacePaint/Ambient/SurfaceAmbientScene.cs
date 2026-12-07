#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;

using MathematicalAlgorithms.Lighting;
using MathematicalAlgorithms.Surface;
using Modules.Frameworks.SurfaceEffectivePlan;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Compat;
using Share.SurfacePaint.Raster;
using Share.SurfacePaint.Diagnostics;
using Share.SurfacePaint.Engine;
using Share.SurfacePaint.Geometry;
using Share.SurfacePaint.Hosting;
using Share.SurfacePaint.Materials;
using UiBackend;

namespace Share.SurfacePaint.Ambient;

/// <summary>
/// 页面装饰层（**全仓唯一**的背景场绘制点）：渐变底 + 贯穿丝带 + 悬浮光点由一张页面场位图承载；
/// 卡片只通过 <see cref="PaintPanelChrome"/> 消费同一张图（留白环 / 外发光 / 双形态边缘光 / 折射纹理）。
/// <para>光源唯一：几何与色相全部取自 <see cref="SurfaceLightRegistry"/> 的同一帧；本层不另建光源。</para>
/// <para>主题唯一：颜色与几何来自 Profile 的 <c>page_gradient_*</c>/<c>ambient_*</c> 令牌，
/// 浅档为主档、深档为备档，代码端零颜色分支。</para>
/// <para>性能边界：页面场位图只在「尺寸 / 档位 / 光签名」变化时重建；每帧成本 = 一次位图搬运
/// （宿主）+ 命中缓存时每卡一次贴图（chrome）。成本计入 <see cref="SkinRenderProfile"/> 的
/// <c>decor:*</c> 图元项。</para>
/// </summary>
public static class SurfaceAmbientScene
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, ChromeSnapshot> Chromes = new(StringComparer.Ordinal);
    private static SceneSnapshot? _scene;
    public static int SceneBuildCount { get; private set; }

    private static int _lightSamples;

    /// <summary>实际光采样次数（诊断/断言：每拍应 ≤ 窗口数）。</summary>
    public static int LightSampleCount => System.Threading.Volatile.Read(ref _lightSamples);
    private static SurfaceAmbientTokens _params = SurfaceAmbientTokens.Empty;
    private static Bitmap? _noise;
    private static float _noiseAlpha;
    private static long _stateFrameToken = long.MinValue;
    private static readonly HashSet<string> _fallbackLogged = new(StringComparer.Ordinal);

    /// <summary>壁纸颗粒瓦片（与卡片 chrome 的纹理共用生成器，但各持一份 alpha）。</summary>
    private static Bitmap? _grain;
    private static float _grainAlpha;
    private static SurfaceLightState? _state;
    private static Size _stateClient;
    private static Point _stateOrigin;
    private static float _stateDpi;

    /// <summary>装饰层是否可用（缺渐变令牌 ⇒ false：保持既有纯色页面，零回归）。</summary>
    public static bool Enabled => _params.HasScene;

    /// <summary>
    /// 安装期写入口：参数来自当前 Profile 的令牌表；不可用 ⇒ 关闭本层。
    /// <para>装饰能力不再在这里收集：它由材质自己的 <c>decor</c> 声明，经
    /// <see cref="SurfaceDecorPlan"/> 统一判定（见 <see cref="SkinDecorator"/>）。</para>
    /// </summary>
    public static void Configure(SurfaceAmbientTokens parameters)
    {
        lock (Gate)
        {
            _params = parameters;
            // 不在此无条件 DisposeScene：解码失败时 EnsureScene 要复用上一张壁纸位图（B4「不白屏」）。
            // 参数变化由场景 token 判定重建，成功路径会 Dispose 旧场景；仅当新参数完全不可绘制时释放。
            if (!parameters.HasScene) DisposeScene();
        }
    }

    /// <summary>卸载：释放页面场/卡片 chrome/纹理。</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            _params = SurfaceAmbientTokens.Empty;
            DisposeScene();
            _noise?.Dispose();
            _noise = null;
            _noiseAlpha = 0;
            _grain?.Dispose();
            _grain = null;
            _grainAlpha = 0;
            SurfaceWallpaperDecoder.Reset();
        }

        var hosts = new List<string>(Chromes.Keys);
        foreach (var host in hosts) Release(host);
    }

    /// <summary>释放某宿主的 chrome 缓存（Detach/换材质时）。</summary>
    public static void Release(string? hostId)
    {
        if (string.IsNullOrEmpty(hostId)) return;
        if (!Chromes.TryGetValue(hostId!, out var cache)) return;
        Chromes.Remove(hostId!);
        cache.Image.Dispose();
    }

    /// <summary>
    /// 宿主背景：把页面场位图的对应切片搬到宿主客户区。
    /// <para>用 <see cref="CompositingMode.SourceCopy"/>：背景位图不透明，避免逐像素混合。</para>
    /// </summary>
    public static void PaintHostSurface(
        SurfaceViewport viewport, string hostId, Graphics graphics,
        ISurfaceEnginePort? enginePort = null, ISurfaceEventLog? log = null,
        SurfaceFrameLightContext? context = null,
        string? engineQuality = null, bool? engineEnabled = null)
    {
        if (!viewport.IsValid) return;
        if (!Enabled) return;

        // 窗口级设置优先（null ⇒ 回落旧静态开关，迁移期行为不变）。
        var engineAllowed = engineEnabled ?? SurfaceEngineFramePump.Enabled;
        var quality = string.IsNullOrWhiteSpace(engineQuality) ? SurfaceEngineFramePump.Quality : engineQuality!;

        // 正常路径：页面场也由 Engine 产生（同一虚拟矩阵光）；失败才走下面 CPU 降级。
        if (_params.Wallpaper is null && engineAllowed && enginePort is not null)
        {
            // 快照上下文 ⇒ 用窗口级唯一光态；无上下文才自行采样（兼容旧宿主/测试）。
            var light = context is null ? ResolveState(viewport, hostId) : context.Light;
            if (light is not { HasValue: true })
            {
                // 光样缺失 ⇒ 不进 D3D（P0-5：降级判断与执行路径互锁），直接走 CPU 降级。
                // 走帧泵的唯一降频路径：原先此处按宿主写 `host=`，模板只有 `content=` ⇒ 行里恒为字面 `{content}`，
                // 且每帧各写一条不受 5s 折叠约束。
                SurfaceEngineFramePump.LogDegraded(log, "light-missing", hostId);
            }
            else
            {
                var bounds = viewport.Bounds;
                // 缓存域 = 宿主 id：页面场位图不得跨窗口命中（与卡面 request.WindowId 同一语义）。
                var engine = SurfaceEngineFramePump.TryFrameRaw(
                    viewport, BuildSceneItems(bounds, viewport.HostScale, light),
                    "page:" + _params.Token, light, quality, enginePort, hostId,
                    null, log);
                if (engine is not null)
                {
                    graphics.DrawImageUnscaled(engine, 0, 0);
                    return;
                }
            }
        }

        // 场景位图是跨线程共享缓存（合成线程产页场、UI 线程降级铺底会同时命中同一张图）：
        // GDI+ 的 Image 不能同时被两个 Graphics 使用（"Object is currently in use elsewhere"），
        // 因此缓存查找 + 绘制必须在同一把锁内完成，禁止只锁构建不锁落笔。
        lock (Gate)
        {
            var scene = EnsureScene(viewport, hostId, context);
            if (scene is null) return;

            var offset = new Point(viewport.OffsetX, viewport.OffsetY);
            var source = new Rectangle(offset.X, offset.Y, viewport.Width, viewport.Height);
            var world = new Rectangle(0, 0, scene.Width, scene.Height);
            if (!source.IntersectsWith(world)) return;
            source.Intersect(world);

            var destination = new Rectangle(source.X - offset.X, source.Y - offset.Y, source.Width, source.Height);
            var begin = SkinRenderProfile.Begin();
            var previous = graphics.CompositingMode;
            var previousInterpolation = graphics.InterpolationMode;
            var previousOffset = graphics.PixelOffsetMode;
            try
            {
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                graphics.PixelOffsetMode = PixelOffsetMode.Half;
                graphics.DrawImage(scene.Image, destination, source, GraphicsUnit.Pixel);
            }
            finally
            {
                graphics.CompositingMode = previous;
                graphics.InterpolationMode = previousInterpolation;
                graphics.PixelOffsetMode = previousOffset;
                SkinRenderProfile.RecordLayer("decor:host", begin);
            }
        }
    }

    /// <summary>
    /// 卡片 chrome（**卡片唯一消费入口**）：装饰只落在卡矩形之外的外环（pad 区），
    /// 不再用「留白环」覆盖卡自身边界。
    /// <para>兼容重载：只给卡矩形（无外环区）⇒ 装饰裁剪在卡矩形内，行为与旧调用方一致。</para>
    /// </summary>
    public static void PaintPanelChrome(
        string hostId, SurfaceViewport viewport, Graphics graphics, Rectangle bounds, ResolvedMaterial material,
        SurfaceFrameLightContext? context = null)
        => PaintPanelChrome(hostId, viewport, graphics, bounds, bounds, material, context);

    /// <summary>
    /// 卡片 chrome（**边界唯一**）：<paramref name="outerBounds"/> = 面矩形（卡 + pad），
    /// <paramref name="cardBounds"/> = 卡矩形（面内坐标）。
    /// <para>外发光/彩带裁剪到 <c>outer − card</c> 环，卡内只保留材质自身的 fill/edge/ring；</para>
    /// <para>纹理是卡内材质效果，仍裁剪到卡矩形。</para>
    /// </summary>
    public static void PaintPanelChrome(
        string hostId, SurfaceViewport viewport, Graphics graphics, Rectangle outerBounds, Rectangle cardBounds,
        ResolvedMaterial material, SurfaceFrameLightContext? context = null)
    {
        // chrome 恒由载体绘制：引擎帧只接管 Base/Dynamic（阶段所有权），此处不得再整帧贴图（否则重复绘制）。
        var ring = outerBounds;
        var card = cardBounds;
        var clip = Rectangle.Round(graphics.VisibleClipBounds);
        // 几何契约（R4）：装不下 ⇒ 四边对称内移，绝不截断（唯一实现 = SurfaceChromeGeometry）。
        if (!SurfaceChromeClip.TryFit(ring, card, clip, out var fit)) return;
        if (fit.Inset > 0)
        {
            // 目标面装不下外环（父级 Region / 贴图门只留卡矩形）：旧实现会画出右/下被截断的半环。
            // 现由几何契约改为内移（宽度 = 原 pad，四边对称），并显式记账（07 B6）。
            SurfaceAmbientLog.RecordCarrierOutOfBounds(
                "chrome",
                string.Create(CultureInfo.InvariantCulture,
                    $"ring={ring.Width}x{ring.Height}+{ring.X},{ring.Y} card={card.Width}x{card.Height}+{card.X},{card.Y} clip={clip.Width}x{clip.Height}+{clip.X},{clip.Y} inset={fit.Inset}"));
            ring = fit.Ring;
            card = fit.Card;
        }

        var chrome = EnsureChrome(hostId, viewport, ring, card, material, context);
        if (chrome is null) return;
        // 位图尺寸必须与落笔矩形逐像素一致；不一致（缓存/参数漂移）时旧实现会把环整体错位，禁静默。
        if (chrome.Image.Width != ring.Width || chrome.Image.Height != ring.Height)
        {
            SurfaceAmbientLog.RecordCarrierOutOfBounds(
                "chrome",
                string.Create(CultureInfo.InvariantCulture,
                    $"bitmap={chrome.Image.Width}x{chrome.Image.Height} ring={ring.Width}x{ring.Height}"));
            return;
        }

        var begin = SkinRenderProfile.Begin();
        graphics.DrawImageUnscaled(chrome.Image, ring.X, ring.Y);
        SkinRenderProfile.RecordLayer("decor:chrome", begin);
    }

    private static SceneSnapshot? EnsureScene(
        SurfaceViewport viewport, string hostId, SurfaceFrameLightContext? context = null)
    {
        if (!Enabled) return null;
        var dpi = BorderUnits.NormalizeDpi(viewport.HostDpi);
        var size = new Size(viewport.HostWidth, viewport.HostHeight);
        if (size.Width <= 0 || size.Height <= 0) return null;

        // 壁纸模式与光框架解耦：缓存键不含 1Hz 光签名，本分支也不采样光态；玻璃/背板仍走原光链。
        var wallpaper = _params.Wallpaper;
        var state = wallpaper is null
            ? (context is null ? ResolveState(viewport, hostId) : context.Light)
            : null;
        // 装饰层是“静态艺术底”，不跟随 1Hz 光签名抖动：只取量化后的方向/相位（分钟级才换）。
        var generation = context?.Generation ?? 0;
        var token = wallpaper is null
            ? string.Create(CultureInfo.InvariantCulture,
                $"{size.Width}x{size.Height}|{dpi:F0}|{_params.Token}|{LightToken(state)}|g{generation}")
            : string.Create(CultureInfo.InvariantCulture,
                $"{size.Width}x{size.Height}|{dpi:F0}|wp:{wallpaper.Identity}|{_params.Token}");

        lock (Gate)
        {
            if (_scene is { } existing && string.Equals(existing.Token, token, StringComparison.Ordinal))
            {
                return existing;
            }

            // 解码未就绪（切图失败/文件被替换）：保留上一张壁纸场景，不交空白页。
            // 复用旧位图但换新 token —— 否则每帧都会重算同一 token 并重试解码（逐帧抖动）。
            if (wallpaper is not null
                && !SurfaceWallpaperDecoder.TryGet(wallpaper, _params.WallpaperBlur, UiScale.FromDpi(dpi).Scale, out _, out _)
                && _scene is { WallpaperId: not null } kept
                && kept.Width == size.Width
                && kept.Height == size.Height)
            {
                _scene = new SceneSnapshot(kept.Image, token, size.Width, size.Height, kept.WallpaperId);
                return _scene;
            }

            var begin = SkinRenderProfile.Begin();
            // 页面场是全不透明像素：PArgb 让宿主贴图走 SourceCopy 快路径（与目标位图同格式，免逐像素转换）。
            var image = new Bitmap(size.Width, size.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            var wallpaperPainted = false;
            using (var graphics = Graphics.FromImage(image))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                if (wallpaper is null)
                {
                    PaintScene(graphics, size.Width, size.Height, UiScale.FromDpi(dpi).Scale, state);
                }
                else
                {
                    wallpaperPainted = PaintWallpaper(graphics, size.Width, size.Height, UiScale.FromDpi(dpi).Scale, viewport, wallpaper);
                    if (!wallpaperPainted)
                    {
                        // 解码失败 ⇒ 可见回退：同一张位图继续走程序化渐变（不交空白页）。
                        if (_params.GradientFrom is not null && _params.GradientTo is not null)
                        {
                            PaintScene(graphics, size.Width, size.Height, UiScale.FromDpi(dpi).Scale, null);
                        }
                        else
                        {
                            graphics.Clear(Color.FromArgb(255, 24, 28, 34));
                        }
                    }
                }
            }

            // 丝带必须走**像素阶段**：它要读到「刚刚被 GDI+ 画出来的」底色像素，而不是解析模型。
            // 原因见 PaintRibbons 注释；另外 LockBits 要求位图上没有存活的 Graphics，故放在 using 之后。
            // 壁纸模式不叠丝带：壁纸本身就是背板内容，再叠装饰会把「真实图片」变成合成图。
            if (wallpaper is null || !wallpaperPainted)
            {
                PaintRibbons(image, size.Width, size.Height, UiScale.FromDpi(dpi).Scale, state);
            }

            SkinRenderProfile.RecordLayer("decor:scene", begin);
            SceneBuildCount++;

            DisposeScene();
            _scene = new SceneSnapshot(image, token, size.Width, size.Height, wallpaper?.Id);
            return _scene;
        }
    }

    private static void DisposeScene()
    {
        _scene?.Image.Dispose();
        _scene = null;
    }

    /// <summary>页面场绘制项（虚拟矩阵光 → Engine 帧；与 CPU 降级同一组参数）。</summary>
    private static IReadOnlyList<SurfaceDrawItem> BuildSceneItems(
        Rectangle bounds, float scale, SurfaceLightState? light)
    {
        var items = new List<SurfaceDrawItem>(6);
        if (_params.GradientFrom is { } from && _params.GradientTo is { } to)
        {
            items.Add(new SurfaceDrawItem(
                bounds.X, bounds.Y, bounds.Width, bounds.Height,
                _params.CornerRadius * scale, unchecked((uint)from.ToArgb()), 1f, 0,
                SurfaceDrawKind.Gradient, SurfaceDrawFlags.Decor, 45f));
        }

        var sample = ToSample(light);
        if (_params.GlowAlpha > 0f && _params.ShadowTint is { } shadow)
        {
            items.Add(new SurfaceDrawItem(
                bounds.X, bounds.Y, bounds.Width, bounds.Height,
                _params.CornerRadius * scale, unchecked((uint)shadow.ToArgb()),
                Math.Clamp(_params.GlowAlpha, 0f, 1f), 1,
                SurfaceDrawKind.Shadow, SurfaceDrawFlags.Decor, 0f, 0f, _params.GlowRadius * scale));
        }

        if (_params.RadialAlpha > 0f)
        {
            items.Add(new SurfaceDrawItem(
                bounds.X, bounds.Y, bounds.Width, bounds.Height,
                0f, 0xFFFFFFFFu,
                SurfaceAmbientLayoutMath.SpotOpacity(_params.RadialAlpha, sample.Shade), 2,
                SurfaceDrawKind.Spot, SurfaceDrawFlags.Decor));
        }

        if (_params.RibbonAlpha > 0f)
        {
            var ribbon = SurfaceAmbientLayoutMath.Ribbon(
                bounds.Width, bounds.Height, _params.RibbonSpan, HueBudget(), FamilySpan,
                _params.RibbonAmplitude, _params.RibbonWidth, scale);
            items.Add(new SurfaceDrawItem(
                bounds.X, bounds.Y + ribbon.CenterY, bounds.Width, Math.Max(1f, ribbon.BandWidth),
                0f, 0x3377AABB, Math.Clamp(_params.RibbonAlpha, 0f, 1f), 3,
                SurfaceDrawKind.Gradient, SurfaceDrawFlags.Decor, 0f));
        }

        if (_params.EdgeWidth > 0f && _params.GradientTo is { } edge)
        {
            items.Add(new SurfaceDrawItem(
                bounds.X, bounds.Y, bounds.Width, bounds.Height,
                _params.CornerRadius * scale, unchecked((uint)edge.ToArgb()), 1f, 4,
                SurfaceDrawKind.Edge, SurfaceDrawFlags.Decor, 0f, _params.EdgeWidth * scale));
        }

        if (_params.TextureAlpha > 0f)
        {
            items.Add(new SurfaceDrawItem(
                bounds.X, bounds.Y, bounds.Width, bounds.Height,
                0f, 0xFFFFFFFFu, Math.Clamp(_params.TextureAlpha, 0f, 1f), 5,
                SurfaceDrawKind.Noise, SurfaceDrawFlags.Decor));
        }

        return items;
    }

    private static void PaintScene(Graphics graphics, int width, int height, float scale, SurfaceLightState? light)
    {
        var previousSmoothing = graphics.SmoothingMode;
        graphics.SmoothingMode = SmoothingMode.None;
        try
        {
            using var gradient = new LinearGradientBrush(
                new Rectangle(0, 0, width, height), _params.GradientFrom!.Value, _params.GradientTo!.Value, 45f);
            graphics.FillRectangle(gradient, 0, 0, width, height);
        }
        finally
        {
            graphics.SmoothingMode = previousSmoothing;
        }

        // 径向光：以光斑为中心、向外衰减的局部亮度分量（参考 R2：径向梯度 1.5–10 L*/100px）。
        PaintRadialGlow(graphics, width, height, scale, light);

        // 光点（散斑）已删除：1.4–3.2px 的独立色相点在 8bit + 亚像素抗锯齿下不可控，
        // 且每个点都是一个独立色相团块（归因线实测 28 块碎片 / 最大块仅 1.6%）——
        // 违反「团块 ≤6、最大 ≥15%」与「1px 尺度禁止着色」。连续光带本身已由丝带承载。
    }

    /// <summary>
    /// 局部径向光：中心亮、向外衰减（参考 R2：径向梯度 1.5–10 L*/100px）。
    /// <para>光斑在世界（屏幕）上固定：中心 = 光态 <see cref="SurfaceLightState.SpotX"/>/<see cref="SurfaceLightState.SpotY"/>，
    /// 它们是「锚点 − 页面原点」/页面宽高，**故意不夹取到 [0,1]**。锚点落在页面外时中心就落在页面外，
    /// 椭圆被页面自然裁掉或整体不可见——而不是被拽到边缘，造一个不存在的假亮斑。</para>
    /// <para>强度再乘 <see cref="SurfaceLightState.Shade"/>（与 <see cref="SurfaceLightPort"/> 同一份照度权重）：
    /// 锚点超出光斑判定半径即归零，不会在远处硬留一圈亮边。</para>
    /// <para>高光色相中性（白）：页面本身已近白，只有白的光源能在近白底上继续抬升亮度；
    /// 具体强度/半径仍全部来自令牌，代码不做任何主题色分支。</para>
    /// </summary>
    private static void PaintRadialGlow(Graphics graphics, int width, int height, float scale, SurfaceLightState? light)
    {
        if (_params.GradientFrom is null || _params.RadialAlpha <= 0f || _params.RadialRadius <= 0f) return;

        // 几何/强度单源 = Plate.Mathematics（照度阈值与 alpha 取整都在那里）。
        var glow = SurfaceAmbientLayoutMath.RadialGlow(
            width, height, _params.RadialAlpha, _params.RadialRadius, scale,
            light?.Shade ?? 0f, light?.SpotX ?? 0.5f, light?.SpotY ?? 0.5f);
        if (glow.Alpha <= 0) return;

        // 光栅原语在 Share.SurfacePaint.Raster（载体无关）；本层只负责从光态算出中心/半径/强度。
        SurfaceRaster.RadialGlow(
            graphics, width, height, glow.CenterX, glow.CenterY, glow.Radius, glow.Alpha);
    }

    /// <summary>
    /// 图片壁纸页场（**静态艺术底**）：只读壁纸像素 + dim/暗角/颗粒，不采样光态（光框架零耦合）。
    /// <para>世界坐标口径：<see cref="SurfaceWallpaperRuntime.WorldBounds"/>（屏幕 DIP）非空时多窗口共享同一张图的不同切片；
    /// 为空时退回「本窗口 cover」（单窗口正确）。</para>
    /// <para>返回 false = 解码失败（调用方回退程序化渐变）；不抛、不写半张图。</para>
    /// </summary>
    private static bool PaintWallpaper(
        Graphics graphics, int width, int height, float scale, SurfaceViewport viewport, SurfaceWallpaperSpec spec)
    {
        if (!SurfaceWallpaperDecoder.TryGet(spec, _params.WallpaperBlur, scale, out var image, out var average))
        {
            return false;
        }

        if (_params.WallpaperParallax > 0f)
        {
            // 视差需要指针位移，而页场是静态底：本层不实现（P2）。显式记账，不静默当 0。
            SurfaceAmbientLog.RecordWallpaper(
                "parallax-unimplemented", spec.Id,
                _params.WallpaperParallax.ToString("F3", CultureInfo.InvariantCulture));
        }

        var previousInterpolation = graphics.InterpolationMode;
        var previousOffset = graphics.PixelOffsetMode;
        var previousCompositing = graphics.CompositingMode;
        try
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.CompositingMode = CompositingMode.SourceOver;

            var hostX = (float)viewport.HostOriginXDip;
            var hostY = (float)viewport.HostOriginYDip;
            var hostW = Math.Max(1f, (float)viewport.HostWidthDip);
            var hostH = Math.Max(1f, (float)viewport.HostHeightDip);

            switch (_params.WallpaperFit)
            {
                case SurfaceWallpaperFit.Stretch:
                    graphics.DrawImage(image, new RectangleF(0f, 0f, width, height));
                    break;
                case SurfaceWallpaperFit.Contain:
                case SurfaceWallpaperFit.Center:
                    graphics.Clear(average);
                    DrawWallpaperContained(
                        graphics, image, width, height, scale,
                        _params.WallpaperFit == SurfaceWallpaperFit.Contain);
                    break;
                case SurfaceWallpaperFit.Tile:
                    DrawWallpaperTiled(graphics, image, width, height, scale);
                    break;
                default:
                    DrawWallpaperCover(graphics, image, width, height, scale, hostX, hostY, hostW, hostH);
                    break;
            }

            PaintWallpaperOverlays(graphics, width, height, average);
            return true;
        }
        finally
        {
            graphics.InterpolationMode = previousInterpolation;
            graphics.PixelOffsetMode = previousOffset;
            graphics.CompositingMode = previousCompositing;
        }
    }

    /// <summary>cover：世界矩形内等比放大并居中，再换算到本窗口场景像素（多窗口天然连续）。</summary>
    private static void DrawWallpaperCover(
        Graphics graphics, Bitmap image, int width, int height, float scale,
        float hostX, float hostY, float hostW, float hostH)
    {
        var bounds = SurfaceWallpaperRuntime.WorldBounds;
        var worldX = bounds?.X ?? hostX;
        var worldY = bounds?.Y ?? hostY;
        var worldW = Math.Max(1f, bounds?.Width ?? hostW);
        var worldH = Math.Max(1f, bounds?.Height ?? hostH);

        var cover = Math.Max(worldW / image.Width, worldH / image.Height);
        var drawW = image.Width * cover;
        var drawH = image.Height * cover;
        var left = worldX - (drawW - worldW) * 0.5f;
        var top = worldY - (drawH - worldH) * 0.5f;
        graphics.DrawImage(
            image,
            new RectangleF((left - hostX) * scale, (top - hostY) * scale, drawW * scale, drawH * scale));
    }

    /// <summary>contain = 缩放到完整可见；center = 原始像素按宿主 DPI 居中（超出裁掉）。</summary>
    private static void DrawWallpaperContained(
        Graphics graphics, Bitmap image, int width, int height, float scale, bool contain)
    {
        var factor = contain
            ? Math.Min(width / (float)image.Width, height / (float)image.Height)
            : scale;
        var drawW = image.Width * factor;
        var drawH = image.Height * factor;
        graphics.DrawImage(
            image,
            new RectangleF((width - drawW) * 0.5f, (height - drawH) * 0.5f, drawW, drawH));
    }

    /// <summary>tile：按宿主 DPI 缩放后平铺整窗。</summary>
    private static void DrawWallpaperTiled(Graphics graphics, Bitmap image, int width, int height, float scale)
    {
        using var brush = new TextureBrush(image, WrapMode.Tile);
        brush.ResetTransform();
        brush.ScaleTransform(scale, scale);
        graphics.FillRectangle(brush, 0, 0, width, height);
    }

    /// <summary>
    /// 壁纸叠层：dim（浅图提亮/深图压暗）+ 暗角 + 颗粒。
    /// <para>方向由图片平均亮度决定（浅图用白 α、深图用黑 α），不读主题分支——同一张图在两档下的观感一致。</para>
    /// </summary>
    private static void PaintWallpaperOverlays(Graphics graphics, int width, int height, Color average)
    {
        // 自适应压暗（公式单源 = SurfaceWallpaperMetrics.EffectiveDim）：声明值为基 + 有界增量。
        var luma = SurfaceWallpaperMetrics.Luma(average);
        var dim = SurfaceWallpaperMetrics.EffectiveDim(_params.WallpaperDim, luma);
        if (dim > 0f)
        {
            var bright = luma >= 0.55f;
            var alpha = Math.Clamp((int)Math.Round(255f * dim * (bright ? 0.55f : 1f)), 0, 255);
            if (alpha > 0)
            {
                using var dimBrush = new SolidBrush(Color.FromArgb(alpha, bright ? Color.White : Color.Black));
                graphics.FillRectangle(dimBrush, 0, 0, width, height);
            }

            var spread = Math.Max(1f, Math.Max(width, height) * 0.75f);
            using var path = new GraphicsPath();
            path.AddEllipse(width / 2f - spread, height / 2f - spread, spread * 2f, spread * 2f);
            if (path.PointCount > 0)
            {
                var surround = new Color[path.PointCount];
                var edge = Color.FromArgb(Math.Clamp((int)Math.Round(255f * dim * 0.45f), 0, 255), Color.Black);
                for (var i = 0; i < surround.Length; i++) surround[i] = edge;
                using var vignette = new PathGradientBrush(path)
                {
                    CenterColor = Color.FromArgb(0, Color.Black),
                    SurroundColors = surround,
                    CenterPoint = new PointF(width / 2f, height / 2f),
                };
                graphics.FillRectangle(vignette, 0, 0, width, height);
            }
        }

        var grainAlpha = SurfaceAmbientLayoutMath.TextureAlpha(_params.TextureAlpha);
        if (grainAlpha <= 0) return;
        if (_grain is null || Math.Abs(_grainAlpha - grainAlpha) > 0.5f)
        {
            _grain?.Dispose();
            _grain = SurfaceRaster.NoiseTile(grainAlpha);
            _grainAlpha = grainAlpha;
        }

        using var grain = new TextureBrush(_grain, WrapMode.Tile);
        graphics.FillRectangle(grain, 0, 0, width, height);
    }
    /// <summary>
    /// 丝带（整层唯一的装饰形态，**替换掉旧的 <c>RibbonBatch</c>**）。
    /// <para>**单带 + 单族**：旧实现两条带各自 96° 窗口 + 通道错位，叠加后实机测到 115° 连续弧
    /// 并溢出到绿/橙族外；且面积 = 页面 8.8%，超出 6% 预算。现在只保留一条主带，
    /// 掩膜是一个连续色场（团块数 1）。</para>
    /// <para>**色相原点只有一处**：<see cref="FamilyHueBase"/> = 虹彩环声明基色 190°。
    /// 旧实现把 `IridescencePhase`(0..1) 当**度**用（丝带 0.33→0.33°、光点 0..24°），
    /// 而边缘带走 190+phase×360=308.8° —— 同层两套色相原点，实机因此量到 346° 与粉色丝带。
    /// 几何相位仍随光帧变化（形状不僵死），色相族不随 1Hz 光帧漂移。</para>
    /// <para>**为什么必须是逐像素**：装饰只有 3 C*，明度必须钉在<b>这张位图上已经画好的</b>底色。
    /// 只要用「解析模型算底色 + 一块纯色盖一片区域」，就被两件事击穿：
    /// (1) GDI+ 的 45° 渐变是 8bit 抖动渲染，逐像素比解析模型差 ±1 通道 ≈0.18 L*；
    /// (2) 一块纯色内部的底色还在变（径向光最陡 0.035 L*/px，34px 带宽即 1.2 L*）。
    /// 实测旧块状实现大面板 max|ΔL*|=0.37（≈结构层差的 1.8 倍），这正是“丝带压过层差”的像素证据。</para>
    /// </summary>
    private static void PaintRibbons(Bitmap scene, int width, int height, float scale, SurfaceLightState? light)
    {
        if (_params.RibbonAlpha <= 0f || _params.RibbonSpan <= 0f) return;
        var hue0 = FamilyHueBase();
        var ribbon = SurfaceAmbientLayoutMath.Ribbon(
            width, height, _params.RibbonSpan, HueBudget(), FamilySpan,
            _params.RibbonAmplitude, _params.RibbonWidth, scale);
        SurfaceRaster.Ribbon(
            scene, width, height,
            ribbon.CenterX, ribbon.CenterY, ribbon.Amplitude, ribbon.Wavelength, ribbon.BandWidth,
            ShapePhase(light), hue0, ribbon.Span);
    }

    private static ChromeSnapshot? EnsureChrome(
        string hostId, SurfaceViewport viewport, Rectangle outerBounds, Rectangle cardBounds,
        ResolvedMaterial material, SurfaceFrameLightContext? context = null)
    {
        var scene = EnsureScene(viewport, hostId, context);
        if (scene is null || outerBounds.Width <= 0 || outerBounds.Height <= 0
            || cardBounds.Width <= 0 || cardBounds.Height <= 0) return null;

        // 取样原点仍是卡在窗口中的左上角（面内坐标不参与世界坐标）。
        var offset = new Point(viewport.OffsetX, viewport.OffsetY);
        var dpi = BorderUnits.NormalizeDpi(viewport.Dpi);
        var light = context is null ? ResolveState(viewport, hostId) : context.Light;
        var decoration = material.Decoration;
        var key = string.Create(
            CultureInfo.InvariantCulture,
            $"{outerBounds.Width}x{outerBounds.Height}+{cardBounds.X},{cardBounds.Y}x{cardBounds.Width}x{cardBounds.Height}@{offset.X},{offset.Y}|{dpi:F0}|{scene.Token}|{_params.Token}|{(_params.Wallpaper is null ? "-" : LightToken(light))}|{(int)decoration}");

        if (Chromes.TryGetValue(hostId, out var cached)
            && string.Equals(cached.Key, key, StringComparison.Ordinal))
        {
            return cached;
        }

        var built = BuildChrome(outerBounds, cardBounds, offset, dpi, key, scene, light, decoration);
        if (built is null) return null;

        if (cached is not null)
        {
            cached.Image.Dispose();
            Chromes.Remove(hostId);
            Chromes.Add(hostId, built);
            return built;
        }

        Chromes.Add(hostId, built);
        return built;
    }

    /// <summary>构建卡片 chrome 位图（只在缓存键变化时执行；装饰只落卡外环）。</summary>
    private static ChromeSnapshot? BuildChrome(
        Rectangle outerBounds, Rectangle cardBounds, Point offset, float dpi, string key,
        SceneSnapshot scene, SurfaceLightState? light, SurfaceDecoration decoration)
    {
        // 声明里没有任何可画的 chrome 特性 ⇒ 不生成空位图（叶子面本来就不该有装饰）。
        const SurfaceDecoration paintable = SurfaceDecoration.Chrome
                                             | SurfaceDecoration.EdgeBand
                                             | SurfaceDecoration.Texture;
        if ((decoration & paintable) == 0) return null;

        var scale = UiScale.FromDpi(dpi).Scale;
        // 尺度归一：装饰语法是**卡片尺度**的语法；最小边不足的控件不消费 chrome（交回材质绘制）。
        // 布局算术单源 = Plate.Mathematics（这里只借用 gutter/radius 的钳制口径）。
        if (!SurfaceAmbientLayoutMath.TryChrome(
                cardBounds.X, cardBounds.Y, cardBounds.Width, cardBounds.Height,
                _params.Gutter, _params.CornerRadius, _params.TextureAlpha, scale, out var chrome))
        {
            return null;
        }

        var gutter = chrome.Gutter;
        var radius = chrome.Radius;

        // PArgb：SourceOver 贴图的 GDI+ 快路径（同像素数下比 Argb 快约 2×）。
        var bitmap = new Bitmap(outerBounds.Width, outerBounds.Height,
            System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.Clear(Color.Transparent);

            using var ringPath = SurfaceRaster.RoundedRect(outerBounds, radius + gutter);
            using var cardPath = SurfaceRaster.RoundedRect(cardBounds, radius);

            // 1) 卡外环（外发光 + 细边带）：裁剪到 outer − card。
            //    为什么必须排除卡内：材质自身的 edge/ring 在卡边界上，任何卡内装饰都会把它擦掉/叠成第二条边。
            if ((decoration & (SurfaceDecoration.Chrome | SurfaceDecoration.EdgeBand)) != 0)
            {
                var saved = graphics.Save();
                try
                {
                    graphics.SetClip(ringPath, CombineMode.Replace);
                    graphics.SetClip(cardPath, CombineMode.Exclude);
                    if ((decoration & SurfaceDecoration.Chrome) != 0)
                        PaintGlow(graphics, cardBounds, radius, scale, light);
                    if ((decoration & SurfaceDecoration.EdgeBand) != 0)
                        PaintEdgeBand(graphics, cardBounds, radius, scale, light, offset, scene.Width, scene.Height);
                }
                finally
                {
                    graphics.Restore(saved);
                }
            }

            // 2) 折射纹理是**卡内材质效果**（不是边界），仍只画在卡矩形内。
            if ((decoration & SurfaceDecoration.Texture) != 0)
            {
                graphics.SetClip(cardPath, CombineMode.Replace);
                PaintTexture(graphics, cardPath, scale);
                graphics.ResetClip();
            }
        }

        return new ChromeSnapshot(bitmap, key, outerBounds.Width, outerBounds.Height);
    }

    /// <summary>
    /// 外发光（向外扩散）：每一步在卡矩形外扩一圈、alpha 递减，裁剪由调用方限定在卡外环。
    /// <para>旧实现沿内层边缘**向内**衰减，视觉上等于在卡内再画一圈边界（「边框森林」的一部分）。</para>
    /// </summary>
    private static void PaintGlow(Graphics graphics, Rectangle card, float radius, float scale, SurfaceLightState? light)
    {
        if (_params.ShadowTint is null || _params.GlowAlpha <= 0f) return;
        var tint = _params.ShadowTint.Value;
        var spread = _params.GlowRadius * scale;
        if (spread <= 0f) return;
        var shadowX = light?.ShadowX ?? SurfaceAmbientLayoutMath.DefaultShadowDirection;
        var shadowY = light?.ShadowY ?? SurfaceAmbientLayoutMath.DefaultShadowDirection;
        const int steps = 4;
        for (var i = 0; i < steps; i++)
        {
            var t = (i + 1) / (float)steps;
            var grow = spread * t;
            var dx = shadowX * spread * 0.35f * t;
            var dy = shadowY * spread * 0.35f * t;
            var rect = new RectangleF(
                card.X - grow + dx, card.Y - grow + dy,
                card.Width + grow * 2f, card.Height + grow * 2f);
            var alpha = Math.Clamp(
                (int)Math.Round(_params.GlowAlpha * 255f * (1f - t * 0.75f)), 0, 255);
            if (alpha <= 0) continue;
            using var path = SurfaceRaster.RoundedRect(rect, Math.Max(0f, radius + grow));
            using var pen = new Pen(Color.FromArgb(alpha, tint), Math.Max(1f, spread / steps));
            graphics.DrawPath(pen, path);
        }
    }

    /// <summary>
    /// 3.6px 细窄彩带：骑在 inner 边界上，外半侧落在留白环、内半侧落在卡面。
    /// <para>**只承载色相**：每段颜色的 L* 取该段底色的 L*（45° 页面渐变 + 径向光），
    /// C* 固定 ≤3，因此细带不会在 1px/3.6px 尺度上引入高彩度描边（旧实现取 S0.85 的虹彩色，
    /// 实测按钮边出现橙 <c>#c48f51</c> C*≈35、蓝 <c>#8ec5de</c> C*≈28）。</para>
    /// <para>色相窗口 = <see cref="FamilySpan"/>（40°），四条直边平分 ⇒ 单边 10°，整圈 40°，
    /// 与丝带/光点同一个族，不再有第二个 96° 窗口（旧宽柔带已删）。</para>
    /// <para>为什么不用 <see cref="PathGradientBrush"/> 描边：GDI+ 把它当 Pen.Brush 时，
    /// 落在 brush 路径**内部**的笔触像素一律取 <c>CenterColor</c>（实测整条边恒色 165.2°），
    /// 无法做“沿边”渐变；按弧长给顶点取色也同样无效。改用每段 <see cref="LinearGradientBrush"/>
    /// 沿边铺色，几何、带宽、色相推进都完全可控。</para>
    /// </summary>
    private static void PaintEdgeBand(
        Graphics graphics, Rectangle inner, float radius, float scale,
        SurfaceLightState? light, Point offset, int worldWidth, int worldHeight)
    {
        var width = _params.EdgeWidth * scale;
        if (width < MinEdgeStroke) return;
        var hueStart = FamilyHueBase();
        var (_, segment) = SurfaceAmbientLayoutMath.EdgeBandWindow(_params.EdgeHueSpan, FamilySpan);

        // 顺时针：上 0→1、右 1→2、下 2→3、左 3→4（4 与 0 在左上角相差一个窗口，是唯一的接缝）。
        foreach (var edge in SurfaceAmbientLayoutMath.EdgeSegments(
                     inner.X, inner.Y, inner.Width, inner.Height, radius))
        {
            PaintEdgeGradient(
                graphics,
                new PointF(edge.A.X, edge.A.Y),
                new PointF(edge.B.X, edge.B.Y),
                offset, worldWidth, worldHeight, scale, light, hueStart,
                edge.From * segment, (edge.From + 1f) * segment, width, EdgeAlpha);
        }

        var r = Math.Max(0f, radius);
        if (r <= 0f) return;
        foreach (var corner in SurfaceAmbientLayoutMath.EdgeCorners(
                     inner.X, inner.Y, inner.Width, inner.Height, radius))
        {
            var rect = new RectangleF(
                corner.Rect.X, corner.Rect.Y, corner.Rect.Width, corner.Rect.Height);
            BackdropLab(
                rect.X + offset.X, rect.Y + offset.Y, worldWidth, worldHeight, scale, light,
                out var lstar, out var baseA, out var baseB);
            using var rim = new Pen(
                DecorColor(lstar, baseA, baseB, hueStart + corner.SegmentIndex * segment, EdgeAlpha),
                width);
            graphics.DrawArc(rim, rect, corner.Start, 90f);
        }
    }

    /// <summary>一段沿边方向的色相渐变（<paramref name="degrees0"/> → <paramref name="degrees1"/> 是相对色相）。</summary>
    private static void PaintEdgeGradient(
        Graphics graphics, PointF a, PointF b, Point offset, int worldWidth, int worldHeight, float scale,
        SurfaceLightState? light, float hueStart, float degrees0, float degrees1, float width, int alpha)
    {
        var line = SurfaceAmbientLayoutMath.EdgeGradientLine(
            new MathematicalAlgorithms.Surface.SurfacePointF(a.X, a.Y),
            new MathematicalAlgorithms.Surface.SurfacePointF(b.X, b.Y));
        var rect = new RectangleF(line.Rect.X, line.Rect.Y, line.Rect.Width, line.Rect.Height);
        // 两端的 L* 取各自位置的底色：沿边线性插值即可匹配 45° 渐变，ΔL* 保持在量化误差量级。
        BackdropLab(a.X + offset.X, a.Y + offset.Y, worldWidth, worldHeight, scale, light, out var l0, out var a0, out var b0);
        BackdropLab(b.X + offset.X, b.Y + offset.Y, worldWidth, worldHeight, scale, light, out var l1, out var a1, out var b1);
        var from = DecorColor(l0, a0, b0, hueStart + degrees0, alpha);
        var to = DecorColor(l1, a1, b1, hueStart + degrees1, alpha);
        using (var brush = new LinearGradientBrush(
            rect, line.Forward ? from : to, line.Forward ? to : from, line.Horizontal ? 0f : 90f))
        using (var pen = new Pen(brush, width) { StartCap = LineCap.Flat, EndCap = LineCap.Flat })
        {
            graphics.DrawLine(pen, a, b);
        }
    }

    private static void PaintTexture(Graphics graphics, GraphicsPath innerPath, float scale)
    {
        if (_params.TextureAlpha <= 0f) return;
        var alpha = SurfaceAmbientLayoutMath.TextureAlpha(_params.TextureAlpha);
        if (_noise is null || Math.Abs(_noiseAlpha - alpha) > 0.5f)
        {
            _noise?.Dispose();
            _noise = SurfaceRaster.NoiseTile(alpha);
            _noiseAlpha = alpha;
        }

        using var brush = new TextureBrush(_noise, WrapMode.Tile);
        graphics.FillPath(brush, innerPath);
    }

    /// <summary>
    /// **单一色族**的宽度（度）：所有装饰色相都落在这一个连续窗口内。
    /// <para>声明的 <c>ambient_hue_budget</c>(150°) 只是上限；旧实现把 96° 丝带 + 96° 宽边带 +
    /// 各自相位叠在一起，实机量到 115° 连续弧且溢出到绿/橙，故把实际使用宽度收到 40°：
    /// 一个族 = 一段连续色相弧，族外 bin 占比按定义为 0。</para>
    /// </summary>
    private const float FamilySpan = SurfaceAmbientMath.FamilySpan;

    /// <summary>装饰描边最小宽度（px）：窄于此的笔触不做色相扫描（「1px 线禁止着色」）。</summary>
    private const float MinEdgeStroke = 2f;

    /// <summary>
    /// 细彩带笔触不透明度：**必须全不透明**。
    /// <para>半透明（旧 245/232）会让下方丝带透 4–9% 上来：装饰色只有 3 C*，Lab 色相在低彩度下
    /// 对混色极敏感，实测单边跨度被抬到 63–69°（即用户看到的「132°」那一类越界）。
    /// 因为笔触的 L* 已锁在该点底色上，不透明也不会留下亮度接缝。</para>
    /// </summary>
    private const int EdgeAlpha = (int)SurfaceAmbientMath.EdgeAlpha;

    /// <summary>
    /// 装饰色：L* 锁定在<b>该点底色</b>的明度上，只叠加 3 C* 的族内色相。
    /// <para>这是“丝带不承载明度”唯一能落地的做法：先用同一份渐变（+径向光）算出该点底色，
    /// 再在 LCh 空间只改 hue，因此叠加前后 ΔL*≈0；8bit 量化误差约 0.1 L*。</para>
    /// </summary>
    private static Color DecorColor(double lstar, double backdropA, double backdropB, float hueDegrees, int alpha)
    {
        // 唯一实现 = Plate.Mathematics（与引擎着色同一份公式；此处只做 ARGB → Color）。
        var argb = SurfaceAmbientMath.DecorColor(lstar, backdropA, backdropB, hueDegrees, alpha);
        return Color.FromArgb((argb >> 24) & 0xFF, (argb >> 16) & 0xFF, (argb >> 8) & 0xFF, argb & 0xFF);
    }

    /// <summary>
    /// 该点**底色**的 Lab（页面 45° 渐变 + 同一份径向光）。
    /// <para>装饰色与验收都基于它：装饰 = 底色 + ≤3 C* 的族内色相（L* 钉死），
    /// 因此「装饰的色相」只能按 Δ(a,b) 判，不能按合成色相判（底色本身是 C*≈9 的蓝）。</para>
    /// </summary>
    private static void BackdropLab(
        float x, float y, int width, int height, float scale, SurfaceLightState? light,
        out double lstar, out double a, out double b)
    {
        if (_params.GradientFrom is not { } from || _params.GradientTo is not { } to)
        {
            lstar = 90.0;
            a = 0.0;
            b = 0.0;
            return;
        }

        // 唯一实现 = Plate.Mathematics（虚拟矩阵光样本驱动；与引擎着色同一份公式）。
        var lab = SurfaceAmbientMath.BackdropLab(
            from.ToArgb(), to.ToArgb(), x, y, width, height, scale,
            _params.RadialAlpha, _params.RadialRadius, ToSample(light));
        lstar = lab.L;
        a = lab.A;
        b = lab.B;
    }

    /// <summary>引擎光态 → 页面装饰数学样本（唯一投影点；无光 = <see cref="AmbientLightSample.None"/>，不做太阳近似）。</summary>
    private static AmbientLightSample ToSample(SurfaceLightState? light)
    {
        if (light is not { HasValue: true } value) return AmbientLightSample.None;
        return new AmbientLightSample(
            value.Angle, value.SpotX, value.SpotY, value.Shade,
            value.ShadowX, value.ShadowY, value.IridescencePhase, value.TintArgb);
    }

    /// <summary>
    /// 装饰层色相原点（度）= 虹彩环的声明基色 190°。
    /// <para>**全层只有一个色相原点**。旧实现有三套：丝带用 `IridescencePhase`(0..1) 当度（≈0.33°）、
    /// 光点用 `(i%9)/8 × span`（0..45°）、边缘用 `IridescenceRamp.HueAt(phase,0,0)=190+phase×360≈308.8°`。
    /// 于是同一帧里同时出现 190° 青族、308° 粉族和 0° 红族；实机整层统计因此量到 346.2°，
    /// 且粉色丝带在浅底上最显眼（浅底上 C*3 的粉比青可见度高），用户看到的就是“粉色贴纸”。
    /// 现在丝带、细边只取这一个原点，族外 bin 按定义为 0。</para>
    /// </summary>
    private static float FamilyHueBase() => SurfaceAmbientMath.FamilyHueBase;

    /// <summary>
    /// 丝带**几何**相位（只影响波形，不影响色相）：随光帧相位缓慢变化，避免形状僵死。
    /// <para>色相与几何解耦——旧实现把同一个 `IridescencePhase` 既当几何相位又当色相（差 360 倍），
    /// 正是“声明一个窗口、实机三个窗口”的来源。</para>
    /// </summary>
    private static float ShapePhase(SurfaceLightState? light) => SurfaceAmbientMath.ShapePhase(ToSample(light));

    /// <summary>整层色相预算（度）：所有彩色分量共用这一个窗口，禁止多条带各自漂移。</summary>
    private static float HueBudget() => SurfaceAmbientMath.HueBudget(_params.HueBudget);

    /// <summary>
    /// 量化光源签名：唯一实现 = Plate.Mathematics（方向 10° / 阴影 0.1 / 相位 0.1 / 光斑位置 0.05）。
    /// </summary>
    private static string LightToken(SurfaceLightState? state)
        => state is { } light ? SurfaceAmbientMath.LightToken(ToSample(light)) : "no-light";

    /// <summary>诊断：最近一次页面场解算实际使用的光态（验收用，不参与绘制）。</summary>
    public static SurfaceLightState? LastState => _state;

    /// <summary>
    /// 同一份光源：整个页面（宿主背景 + 所有卡片 chrome）只按**窗体**探针解算一次，
    /// 以 <see cref="SurfaceLightRegistry"/> 帧对象身份为缓存键，避免每帧重复采样。
    /// </summary>
    private static SurfaceLightState? ResolveState(SurfaceViewport viewport, string hostId)
    {
        System.Threading.Interlocked.Increment(ref _lightSamples);
        var read = SurfaceLightReader.Read();
        var frame = read.Frame;
        if (frame is null)
        {
            if (_fallbackLogged.Add(hostId))
            {
                SurfaceAmbientLog.RecordLightDegraded(read.Reason, "SurfaceLightReader=null");
            }

            return null;
        }

        var dpi = BorderUnits.NormalizeDpi(viewport.HostDpi);
        var screen = new Point(
            (int)Math.Round(viewport.HostOriginXDip), (int)Math.Round(viewport.HostOriginYDip));
        var client = new Size(viewport.HostWidth, viewport.HostHeight);
        var frameToken = frame.Signature;
        if (_stateFrameToken == frameToken
            && _stateDpi == dpi
            && _stateOrigin == screen
            && _stateClient == client)
        {
            return _state;
        }

        var scale = BorderUnits.BaseDpi / dpi;
        var carrierLoc = MathematicalAlgorithms.Surface.SurfaceLocMath.CarrierFromHost(
            viewport.HostOriginXDip, viewport.HostOriginYDip,
            viewport.HostWidth, viewport.HostHeight, scale, dpi);
        var carrier = new SurfaceCarrierFrame(
            carrierLoc.ScreenXDip, carrierLoc.ScreenYDip,
            carrierLoc.WidthDip, carrierLoc.HeightDip, carrierLoc.Dpi);
        var coverage = new global::UiBackend.SurfaceLightCoverage(
            carrier.ScreenXDip, carrier.ScreenYDip, carrier.WidthDip, carrier.HeightDip);
        // B5-1：唯一采样点 = SurfaceLightPointer.Apply（页场与卡片同一份光）。
        var state = global::Share.Conversation.Rendering.Surface.SurfaceLightPointer.Apply(
            frame, coverage, carrier.Dpi,
            global::SurfacePaint.Contracts.SurfacePointerState.Unavailable, carrier.WidthDip, carrier.HeightDip);
        if (state is { HasValue: true })
        {
            // 载体投影走唯一换算入口：inside/detail 必须取投影真实结果，旧实现硬编码 inside=true
            // 会让「锚点在载体外」在日志里显示为在界内。越界只记账（框架语义：不夹取，可见性由 Shade 判定），
            // 但必须显式记为越界/拒绝，不得当作已落界成功。
            var carrierPoint = SurfaceLightCarrierProjection.Project(frame.Anchor, carrier);
            SurfaceAmbientLog.RecordCarrierProjection("carrier:" + hostId, frame.Anchor, carrier, carrierPoint);
            if (!carrierPoint.Inside)
            {
                SurfaceAmbientLog.RecordCarrierOutOfBounds(
                    "carrier:" + hostId, carrierPoint.OutOfBoundsDetail ?? string.Empty);
            }

            // 探针口径可见化：本页场探针用 SurfacePointerState.Unavailable 采样，
            // 样本里只有环境光锚点、没有指针成员 —— 「探针没看到光标光」不等于「光源没亮」。
            SkinDiagnostics.RecordLightProbe(
                "carrier:" + hostId,
                "ambient-anchor",
                0,
                state.Value.PointerWeight,
                FormattableString.Invariant($"({frame.AnchorX:F1},{frame.AnchorY:F1})"));
        }

        _stateFrameToken = frameToken;
        _stateDpi = dpi;
        _stateOrigin = screen;
        _stateClient = client;
        _state = state;
        return _state;
    }

    private sealed class SceneSnapshot
    {
        internal SceneSnapshot(Bitmap image, string token, int width, int height, string? wallpaperId = null)
        {
            Image = image;
            Token = token;
            Width = width;
            Height = height;
            WallpaperId = wallpaperId;
        }

        internal Bitmap Image { get; }
        internal string Token { get; }
        internal int Width { get; }
        internal int Height { get; }

        /// <summary>本场景承载的壁纸 id（null = 程序化渐变）：保留上一张时用于判断「可复用」。</summary>
        internal string? WallpaperId { get; }
    }

    private sealed class ChromeSnapshot
    {
        internal ChromeSnapshot(Bitmap image, string key, int width, int height)
        {
            Image = image;
            Key = key;
            Width = width;
            Height = height;
        }

        internal Bitmap Image { get; }
        internal string Key { get; }
        internal int Width { get; }
        internal int Height { get; }
    }
}

/// <summary>
/// 程序化页场的载体策略（**显式差异，不把载体兼容缺省伪装成同一规则**）。
/// <para>HTML/CSS：必须显式 <c>ambient_enabled=1/true</c>，且两端颜色都可解析；不用页色补起点，
/// 也不把终点回填成起点。GDI：沿用数值开关与「缺省开」的历史行为；显式声明过开关但缺起点时，
/// 允许用已发布页色补起点，缺终点时复制起点。gutter/corner/壁纸等 GDI 几何与内容准入仍由 GDI 侧判断，
/// 不进入这份载体无关的颜色决策。</para>
/// </summary>
public sealed record SurfaceAmbientPageFieldPolicy(
    string Name,
    bool HtmlExplicitSwitch,
    bool BackfillStartFromPublishedPageColor,
    bool BackfillEndFromStart,
    bool RestrictStartBackfillToDeclaredSwitch)
{
    /// <summary>HTML 的显式双 stop 策略；缺失/非法颜色一律不产出渐变。</summary>
    public static SurfaceAmbientPageFieldPolicy HtmlCss { get; } = new(
        "html-css-explicit-v1",
        HtmlExplicitSwitch: true,
        BackfillStartFromPublishedPageColor: false,
        BackfillEndFromStart: false,
        RestrictStartBackfillToDeclaredSwitch: true);

    /// <summary>GDI 的历史缺省/补色策略；数值阈值 0.5，缺失或非法开关沿用缺省开。</summary>
    public static SurfaceAmbientPageFieldPolicy GdiDefaultOn { get; } = new(
        "gdi-numeric-default-on-v1",
        HtmlExplicitSwitch: false,
        BackfillStartFromPublishedPageColor: true,
        BackfillEndFromStart: true,
        RestrictStartBackfillToDeclaredSwitch: true);

    /// <summary>按本策略解析开关与渐变颜色；ARGB 统一来自 <see cref="SurfaceColorParser"/>。</summary>
    public SurfaceAmbientPageDecision Resolve(
        IReadOnlyDictionary<string, string>? tokens,
        int? publishedPageArgb = null)
    {
        if (tokens is null)
        {
            return new SurfaceAmbientPageDecision(false, null, null, "tokens-null");
        }

        var hasSwitch = tokens.TryGetValue("ambient_enabled", out var enabledText);
        bool switchEnabled;
        if (HtmlExplicitSwitch)
        {
            switchEnabled = hasSwitch
                && (string.Equals(enabledText, "1", StringComparison.Ordinal)
                    || string.Equals(enabledText, "true", StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            // 历史 GDI Number(key, 1f)：缺失和无法解析的开关都回落 1，合法数值按 >=0.5 判定。
            switchEnabled = !hasSwitch
                || !float.TryParse(enabledText, NumberStyles.Float, CultureInfo.InvariantCulture, out var numeric)
                || numeric >= 0.5f;
        }

        int? from = tokens.TryGetValue("page_gradient_from", out var fromText)
            && SurfaceColorParser.TryParseArgb(fromText, out var fromArgb)
                ? fromArgb
                : null;
        int? to = tokens.TryGetValue("page_gradient_to", out var toText)
            && SurfaceColorParser.TryParseArgb(toText, out var toArgb)
                ? toArgb
                : null;

        if (from is null
            && BackfillStartFromPublishedPageColor
            && (!RestrictStartBackfillToDeclaredSwitch || hasSwitch)
            && publishedPageArgb is { } pageArgb)
        {
            from = pageArgb;
        }

        if (to is null && BackfillEndFromStart && from is { } start) to = start;

        var reason = !switchEnabled
            ? "disabled"
            : from is null
                ? "gradient-from-missing-or-invalid"
                : to is null
                    ? "gradient-to-missing-or-invalid"
                    : "ready";
        return new SurfaceAmbientPageDecision(switchEnabled, from, to, reason);
    }

    /// <summary>页场开关、双 stop、原因与策略名的规范指纹；供计划升级门闩使用。</summary>
    public string Fingerprint(SurfaceAmbientPageDecision decision)
        => SurfacePlanFingerprint.Compute(
            ("policy", Name),
            ("switch", decision.SwitchEnabled.ToString()),
            ("from", decision.FromArgb?.ToString("X8", CultureInfo.InvariantCulture)),
            ("to", decision.ToArgb?.ToString("X8", CultureInfo.InvariantCulture)),
            ("reason", decision.Reason),
            ("gradient", decision.HasGradient.ToString()));
}

/// <summary>页场渐变的载体无关裁决；<see cref="HasGradient"/> 只表示开关与双 stop 齐备。</summary>
public sealed record SurfaceAmbientPageDecision(
    bool SwitchEnabled,
    int? FromArgb,
    int? ToArgb,
    string Reason)
{
    /// <summary>是否可产出程序化渐变；GDI 的 gutter/corner 与壁纸准入另在 <see cref="SurfaceAmbientTokens.HasScene"/> 判断。</summary>
    public bool HasGradient => SwitchEnabled && FromArgb is not null && ToArgb is not null;
}

/// <summary>
/// 装饰层参数（唯一来源 = 表面令牌；浅/深两档各一值）。
/// <para>壁纸未配置且缺渐变令牌 ⇒ <see cref="HasScene"/>=false，装饰层整体不接管绘制（零回归）。</para>
/// </summary>
public sealed class SurfaceAmbientTokens
{
    public static readonly SurfaceAmbientTokens Empty = new();

    internal Color? GradientFrom { get; private init; }
    internal Color? GradientTo { get; private init; }
    internal Color? SparkleTint { get; private init; }
    internal Color? ShadowTint { get; private init; }
    public float Gutter { get; private init; }
    public float CornerRadius { get; private init; }
    public float RibbonWidth { get; private init; }
    internal float RibbonAlpha { get; private init; }
    internal float RibbonSpan { get; private init; }
    public float HueBudget { get; private init; }
    internal float RibbonAmplitude { get; private init; }
    internal float ChannelOffset { get; private init; }
    internal float SparkleDensity { get; private init; }
    internal float GlowRadius { get; private init; }
    internal float GlowAlpha { get; private init; }
    public float RadialAlpha { get; private init; }
    public float RadialRadius { get; private init; }
    public float EdgeWidth { get; private init; }
    public float EdgeHueSpan { get; private init; }
    public float WideEdgeWidth { get; private init; }
    internal float TextureAlpha { get; private init; }

    /// <summary>壁纸 id（令牌 <c>page_wallpaper</c>；空 ⇒ 不启用，保持程序化渐变）。</summary>
    internal string WallpaperId { get; private init; } = string.Empty;

    /// <summary>壁纸铺放方式（令牌 <c>page_wallpaper_fit</c>）。</summary>
    internal SurfaceWallpaperFit WallpaperFit { get; private init; }

    /// <summary>压暗/提亮强度（令牌 <c>page_wallpaper_dim</c>；0..0.60）。</summary>
    internal float WallpaperDim { get; private init; }

    /// <summary>预处理模糊 DIP（令牌 <c>page_wallpaper_blur</c>；不是玻璃模糊）。</summary>
    internal float WallpaperBlur { get; private init; }

    /// <summary>指针视差幅度（令牌 <c>page_wallpaper_parallax</c>；P0 未实现，>0 时显式记账）。</summary>
    internal float WallpaperParallax { get; private init; }

    /// <summary>已解析的壁纸目录项（装配期回填；null ⇒ 未启用/目录缺项）。</summary>
    internal SurfaceWallpaperSpec? Wallpaper { get; set; }
    public string Token { get; private init; } = "decor-off";

    /// <summary>令牌 → 铺放方式（未知词 ⇒ cover，不抛）。</summary>
    private static SurfaceWallpaperFit ParseWallpaperFit(string? text)
        => text?.Trim().ToLowerInvariant() switch
        {
            "contain" => SurfaceWallpaperFit.Contain,
            "stretch" => SurfaceWallpaperFit.Stretch,
            "center" => SurfaceWallpaperFit.Center,
            "tile" => SurfaceWallpaperFit.Tile,
            _ => SurfaceWallpaperFit.Cover,
        };

    /// <summary>档位显式开关（<c>ambient_enabled</c>）：0 = 该档关闭装饰层，即使配色齐全也不画。</summary>
    internal bool Enabled { get; private init; } = true;

    /// <summary>
    /// 页场是否可用：壁纸是独立背板内容（不受 <c>ambient_enabled</c> 门控——深档装饰关闭时仍要显示壁纸），
    /// 程序化渐变才受装饰开关约束。
    /// </summary>
    public bool HasScene => Wallpaper is not null
        || (Enabled && GradientFrom is not null && GradientTo is not null && Gutter > 0 && CornerRadius > 0);

    /// <summary>令牌表 → 参数（令牌缺失用缺省值；颜色缺失即关闭）。</summary>
    public static SurfaceAmbientTokens FromTokens(IReadOnlyDictionary<string, string>? tokens)
    {
        if (tokens is null) return Empty;
        Color? ParseColor(string key)
            => tokens.TryGetValue(key, out var value) && SurfaceColorParser.TryParseArgb(value, out var argb)
                ? System.Drawing.Color.FromArgb(argb)
                : null;
        float Number(string key, float fallback)
            => tokens.TryGetValue(key, out var value)
               && float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : fallback;

        // GDI 的缺省开、显式开关才允许页色补起点、终点回填均是已批准的历史视觉兼容策略；
        // 与 HTML 显式双 stop 的差异集中在 SurfaceAmbientPageFieldPolicy，颜色解码共用同一入口。
        var pageField = SurfaceAmbientPageFieldPolicy.GdiDefaultOn.Resolve(
            tokens,
            SurfaceMaterialCatalog.PageBackground?.ToArgb());
        Color? gradientFrom = pageField.FromArgb is { } fromArgb ? Color.FromArgb(fromArgb) : null;
        Color? gradientTo = pageField.ToArgb is { } toArgb ? Color.FromArgb(toArgb) : null;
        var sparkle = ParseColor("ambient_sparkle");
        var shadow = ParseColor("ambient_shadow");

        // 开关与渐变颜色取自同一份策略裁决；其余数值缺省仍是 GDI 几何/光学参数，不与 HTML 强行统一。
        var gutter = Number("ambient_gutter", 20f);
        var cornerRadius = Number("panel_radius", 24f);
        var ribbonWidth = Number("ambient_ribbon_width", 34f);
        var ribbonAlpha = Number("ambient_ribbon_alpha", 0.22f);
        var ribbonSpan = Number("ambient_ribbon_span", 96f);
        var hueBudget = Number("ambient_hue_budget", 150f);
        var ribbonAmplitude = Number("ambient_ribbon_amplitude", 0.075f);
        var channelOffset = Number("ambient_channel_offset", 12f);
        var sparkleDensity = Number("ambient_sparkle_density", 0.000062f);
        var glowRadius = Number("ambient_glow_radius", 34f);
        var glowAlpha = Number("ambient_glow_alpha", 0.10f);
        var radialAlpha = Number("ambient_radial_alpha", 0.42f);
        var radialRadius = Number("ambient_radial_radius", 200f);
        var edgeWidth = Number("ambient_edge_width", 3.6f);
        var edgeHueSpan = Number("ambient_edge_span", 11f);
        var wideEdgeWidth = Number("ambient_wide_edge_width", 28f);
        var textureAlpha = Number("ambient_texture_alpha", 0.06f);
        // 壁纸：id 为空 ⇒ 不启用（零回归）；fit/dim/blur/parallax 只在这里读一次，字段与缓存键同源。
        var wallpaperId = tokens.TryGetValue("page_wallpaper", out var wallpaperText) ? wallpaperText.Trim() : string.Empty;
        var wallpaperFit = ParseWallpaperFit(
            tokens.TryGetValue("page_wallpaper_fit", out var fitText) ? fitText : null);
        var wallpaperDim = Math.Clamp(Number("page_wallpaper_dim", 0f), 0f, 0.6f);
        var wallpaperBlur = Math.Clamp(Number("page_wallpaper_blur", 0f), 0f, 64f);
        var wallpaperParallax = Math.Clamp(Number("page_wallpaper_parallax", 0f), 0f, 0.05f);

        return new SurfaceAmbientTokens
        {
            Enabled = pageField.SwitchEnabled,
            GradientFrom = gradientFrom,
            GradientTo = gradientTo,
            SparkleTint = sparkle,
            ShadowTint = shadow,
            Gutter = gutter,
            CornerRadius = cornerRadius,
            RibbonWidth = ribbonWidth,
            RibbonAlpha = ribbonAlpha,
            RibbonSpan = ribbonSpan,
            HueBudget = Math.Clamp(hueBudget, 1f, 360f),
            RibbonAmplitude = ribbonAmplitude,
            ChannelOffset = channelOffset,
            SparkleDensity = sparkleDensity,
            GlowRadius = glowRadius,
            GlowAlpha = glowAlpha,
            RadialAlpha = radialAlpha,
            RadialRadius = radialRadius,
            EdgeWidth = edgeWidth,
            EdgeHueSpan = edgeHueSpan,
            WideEdgeWidth = wideEdgeWidth,
            TextureAlpha = textureAlpha,
            WallpaperId = wallpaperId,
            WallpaperFit = wallpaperFit,
            WallpaperDim = wallpaperDim,
            WallpaperBlur = wallpaperBlur,
            WallpaperParallax = wallpaperParallax,
            Token = string.Create(CultureInfo.InvariantCulture,
                $"{(gradientFrom is { } f ? f.ToArgb().ToString("X8", CultureInfo.InvariantCulture) : "-")}/" +
                $"{(gradientTo is { } t ? t.ToArgb().ToString("X8", CultureInfo.InvariantCulture) : "-")}/" +
                $"{gutter:F1}/{cornerRadius:F1}/" +
                $"{ribbonWidth:F1}/{ribbonAlpha:F2}/" +
                $"{ribbonSpan:F0}/{hueBudget:F0}/" +
                $"{ribbonAmplitude:F3}/" +
                $"{channelOffset:F1}/{sparkleDensity:F5}/" +
                $"{glowRadius:F1}/{glowAlpha:F2}/" +
                $"{radialAlpha:F2}/{radialRadius:F1}/" +
                $"{edgeWidth:F1}/{edgeHueSpan:F0}/" +
                $"{wideEdgeWidth:F1}/{textureAlpha:F2}/" +
                $"{wallpaperId}/{wallpaperFit}/{wallpaperDim:F2}/{wallpaperBlur:F1}/{wallpaperParallax:F2}"),
        };
    }
}
