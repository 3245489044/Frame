#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using ContractFramework.Runtime;
using Share.SurfacePaint.Hosting;
using Share.SurfaceVolume;
using Share.SurfaceVolume.Eval;
using Share.SurfaceVolume.Model;

namespace FrontEndDriven.WinForms.Paint;

/// <summary>
/// 整窗上屏阶段（**窗口像素唯一上屏点**）：一次合成 + 一次贴图，与控件数无关。
/// <para>仅在构造期选择整窗合成（<see cref="SurfaceCompositionOptions.ComposedPresent"/>）的宿主上挂载；
/// 默认路径仍由各控件 <see cref="SkinDecorator"/> 自绘贴图，两路径不共存于同一窗口。</para>
/// <para>层级：窗体自身 Paint 先于子控件，故合成层在底；原生控件（属性通道）仍自绘于其上，与现状一致。</para>
/// </summary>
internal static class SurfacePresentHost
{
    private static readonly Dictionary<Form, Hook> Hooks = new();

    private static long _presents;
    private static long _emptyPresents;
    private static long _capturedSkips;
    private static long _orderedDraws;
    private static long _unorderedDraws;

    /// <summary>上屏次数（判据 S1：每窗口每帧恰 +1，与控件数无关）。</summary>
    internal static long PresentCount => Interlocked.Read(ref _presents);

    /// <summary>
    /// 按声明顺序落笔的卡数（判据 A 分子）：累计 = 每次上屏传入合成的卡片条目数，
    /// 且**每一条**都来自 <see cref="SurfaceFrameSnapshot.OrderedKeys"/>。
    /// </summary>
    internal static long OrderedDrawCount => Interlocked.Read(ref _orderedDraws);

    /// <summary>
    /// 不在声明顺序里的卡片条目数（判据 A 分母；**稳态必须为 0**）。
    /// <para>它只可能在「载体有卡、快照声明表没有该键」时增长：那是顺序出现第二根
    /// （弱表枚举序/控件 z 序）的**唯一可观测痕迹**，因此计数而不是静默追加。</para>
    /// </summary>
    internal static long UnorderedDrawCount => Interlocked.Read(ref _unorderedDraws);

    /// <summary>无快照时跳过的上屏次数（诊断；稳态应只在首帧前出现）。</summary>
    internal static long EmptyPresents => Interlocked.Read(ref _emptyPresents);

    /// <summary>背板采集期跳过次数（防止 WM_PRINT 重入）。</summary>
    internal static long CaptureSkips => Interlocked.Read(ref _capturedSkips);

    /// <summary>挂载整窗上屏（同一窗体幂等）。</summary>
    /// <param name="form">窗口根。</param>
    internal static void Attach(Form form)
    {
        ArgumentNullException.ThrowIfNull(form);
        if (Hooks.ContainsKey(form)) return;

        var hook = new Hook();
        hook.Handler = (_, e) => Present(form, e);
        form.Paint += hook.Handler;
        form.Disposed += (_, _) => Detach(form);
        Hooks.Add(form, hook);
    }

    /// <summary>摘除整窗上屏（幂等）。</summary>
    /// <param name="form">窗口根。</param>
    internal static void Detach(Form form)
    {
        if (!Hooks.TryGetValue(form, out var hook)) return;
        if (hook.Handler is not null && !form.IsDisposed) form.Paint -= hook.Handler;
        hook.Handler = null;
        Hooks.Remove(form);
    }

    /// <summary>窗体当前是否挂着整窗上屏。</summary>
    internal static bool IsAttached(Form? form) => form is not null && Hooks.ContainsKey(form);

    private static void Present(Form form, PaintEventArgs e)
    {
        // 窗口级背板采集会以 WM_PRINT 重入；此时留空（父级背景即「背后」），防递归。
        if (SurfaceWindowBackdropSource.IsCapturing)
        {
            Interlocked.Increment(ref _capturedSkips);
            return;
        }

        // 四态查找（D1）：NoHost 是「接线缺失」，与「首帧未产出」的处置不同，不得压平成一个空快照。
        var lookup = SurfaceRefreshHost.LookupSnapshot(form);
        if (lookup.Kind == SurfaceRefreshHost.SurfaceSnapshotKind.NoHost)
        {
            ReportNoHostOnce(form);
            Interlocked.Increment(ref _emptyPresents);
            return;
        }

        var snapshot = lookup.Snapshot;
        if (snapshot is null || !snapshot.HasContent)
        {
            Interlocked.Increment(ref _emptyPresents);
            return;
        }

        var client = form.ClientSize;
        if (client.Width <= 0 || client.Height <= 0) return;

        // 顺序**只在这里**执行一次：载体只提供「键 → 几何」查表（SkinDecorator.ComposedCardsByKey），
        // 排序真源是快照的 OrderedKeys（Depth → 面积↓ → Key，由 Composer 唯一产出）。
        // 旧实现把弱表枚举序直接交给合成器 ⇒ 同一窗口的「谁压谁」随挂载/哈希序漂移（03 §2.3）。
        var order = SurfacePresentOrder.Of(snapshot, SkinDecorator.ComposedCardsByKey(form));

        var target = SurfaceWindowComposition.Rent(client);
        // 页底取窗体实际底色（SurfaceHostCompositor.EnsurePageBackground 落的同一个值）：
        // 整窗合成替换了 WinForms 的背景绘制，这一层不显式铺就是透明的 —— 上屏 alpha 被丢弃后呈纯黑。
        SurfaceWindowComposition.Compose(snapshot, order.Cards, target, form.BackColor);

        // ④ 整屏求值：唯一决策源是组合根。默认 D=0 ⇒ 本段不执行，像素与 legacy 逐像素一致。
        var evalTier = SurfaceCompositionRoot.Mode.ScreenEvalTier;
        if (evalTier != SurfaceEvalDepthTier.PageField)
        {
            RunScreenEval(form, client, target, evalTier);
        }

        // 上屏：整窗一次贴图（唯一落笔点）。
        e.Graphics.DrawImageUnscaled(target, 0, 0);
        Interlocked.Add(ref _orderedDraws, order.Ordered);
        Interlocked.Add(ref _unorderedDraws, order.Unordered);
        Interlocked.Increment(ref _presents);

        // 单帧单代：本拍所有像素只来自这一份快照（同一窗口不会半新半旧）。
        SurfaceRefreshHost.RecordPaintedGeneration(form, snapshot.Generation);
        SurfaceRefreshHost.ReleaseConsumed(form, snapshot);
    }

    /// <summary>
    /// 整窗上屏已挂载却查不到宿主 ⇒ 本窗口永远不会产出帧：同一窗口只发一次判据事实（不逐帧刷）。
    /// <para>这正是 D1 要保留的区分：旧 <c>?? Empty</c> 把它记成「首帧前的空上屏」，接线缺失因此永久不可见。</para>
    /// </summary>
    private static void ReportNoHostOnce(Form form)
    {
        if (!Hooks.TryGetValue(form, out var hook) || hook.NoHostReported) return;
        hook.NoHostReported = true;
        JudgmentHub.Publish(JudgmentFact.Fail(
            "surface",
            "present-host",
            "surface-present-no-host",
            "整窗上屏已挂载，但该窗口没有 SurfaceRefreshHost（未 EnsureFor 或已释放）：本窗口不会产出任何帧"));
    }

    /// <summary>
    /// 整屏求值（组合根第④道闸）：只在 composed 路径、且档位 &gt; D=0 时进入。
    /// <para>D=1：只用既有清单入口校验「不存在必须 D≥2 的 tile」——像素已由已烘面合成给出（等价定理 E-a/E-b/E-c），
    /// 重搬只会是同像素自拷贝，故不落笔。</para>
    /// <para>D≥2：调用 <see cref="SurfaceVolumeScreenEvaluator"/>.Evaluate，三条支路全部落在
    /// <see cref="BakedEvalSurface"/> 上；D=0/D=1 tile 仍是「已烘面即结果」。</para>
    /// <para>接线缺失（无输入源/无端口/网格与视口不一致）按结构事实上报一次，随后保持已烘面像素（不伪造求值结果）。</para>
    /// </summary>
    /// <param name="form">窗口根（取 Hook 缓存与事实去重）。</param>
    /// <param name="client">客户区像素尺寸。</param>
    /// <param name="baked">已烘面合成结果（页场 + 深度序卡面，即 D≤1 的像素真源）。</param>
    /// <param name="tier">组合根给定的档位上限。</param>
    private static void RunScreenEval(
        Form form, Size client, Bitmap baked, SurfaceEvalDepthTier tier)
    {
        if (!Hooks.TryGetValue(form, out var hook)) return;

        var ports = SurfaceCompositionRoot.Ports;
        var source = ports.FrameSource;
        if (source is null)
        {
            ReportEvalOnce(hook, "surface-eval-no-frame-source",
                "组合根档位 > D=0，但没有体积表来源（ISurfaceEvalFrameSource）：求值未执行，像素保持已烘面结果");
            return;
        }

        // 代次取**内容代次**（只在体积输入变化时 +1）；快照代次逐帧递增，拿它查表会几乎每帧都「陈旧」。
        // 输入按代次缓存（同代不重查）；D≤1 的规划清单同代复用，内容代次推进才重规划。
        // 注：D≥2 的清单由编排器 Evaluate 内部生成（现有入口不接受外部清单，见 SurfaceVolumeScreenEvaluator.LastPlan）。
        var generation = source.Generation;
        if (generation == 0) return;

        if (hook.EvalGeneration != generation)
        {
            hook.EvalTable = source.TableOf(generation);
            hook.EvalParameters = source.ParametersOf(generation);
            hook.PlanGeneration = -1;
            hook.EvalGeneration = generation;
        }

        // null = 本代**明确放弃**体积路径（不是空表）：直接走既有整窗合成，不得当 D=0 把卡面抹掉。
        var table = hook.EvalTable;
        if (table is null) return;

        var grid = new SurfaceEvalTileGrid(table, form.DeviceDpi / 96f);
        if (grid.PixelWidth != client.Width || grid.PixelHeight != client.Height)
        {
            ReportEvalOnce(hook, "surface-eval-viewport-mismatch",
                $"体积表视口 {grid.PixelWidth}×{grid.PixelHeight}px 与客户区 {client.Width}×{client.Height}px 不一致：求值未执行");
            return;
        }

        if (tier == SurfaceEvalDepthTier.BakedFaces)
        {
            // 同代复用：规划清单只随内容代次变化，代次没变就不重算（规划是 tile×体积 的开销）。
            if (hook.PlanGeneration == generation) return;

            // D≤1 上限：清单只要出现 D≥2 tile，就是「档位说不能算、几何说必须算」——立即失败，禁静默按 D≤1 出图。
            SurfaceVolumeEvalPlanner.Build(grid, table, hook.Plan);
            hook.PlanGeneration = generation;
            for (var i = 0; i < hook.Plan.Count; i++)
            {
                var entry = hook.Plan[i];
                if (entry.Tier != SurfaceEvalDepthTier.Composite) continue;

                ReportEvalOnce(hook, "surface-eval-tier-overflow",
                    $"档位上限定为 D≤1，但 tile {entry.TileIndex}（{entry.Reason}，深度上界 {entry.DepthUpperBound}）必须走 D≥2");
                return;
            }

            return;
        }

        var compositor = ports.Compositor;
        if (compositor is null)
        {
            // Configure 期已强校验；此处只兜「端口被换掉」的装配漂移。
            ReportEvalOnce(hook, "surface-eval-no-compositor",
                "组合根档位为 D≥2，但没有注入求值端口（ISurfaceVolumeCompositor）：求值未执行");
            return;
        }

        hook.Evaluator ??= new SurfaceVolumeScreenEvaluator(compositor);
        using var graphics = Graphics.FromImage(baked);
        graphics.CompositingMode = CompositingMode.SourceCopy;
        using var surface = new BakedEvalSurface(graphics, baked, grid);

        // 保护集与体积表必须**同一次代次**：用本拍读到的同一个 generation，绝不重读 FrameSource.Generation
        // （中途若发布新一代，会拿 B 代保护矩形去判 A 代体积表）。span 原样透传，不在这里判相交、不反算 DIP。
        var protectedRegions = source.ProtectedRegionsOf(generation);
        _ = hook.Evaluator.Evaluate(
            grid, table, surface, null, hook.EvalParameters, protectedRegions, tier);
    }

    /// <summary>求值接线事实（每窗口一次；失败事实必须可见，不得压平成「没有体积」）。</summary>
    /// <param name="hook">该窗口挂载状态。</param>
    /// <param name="code">事实码。</param>
    /// <param name="message">事实说明。</param>
    private static void ReportEvalOnce(Hook hook, string code, string message)
    {
        if (hook.EvalReported) return;
        hook.EvalReported = true;
        JudgmentHub.Publish(JudgmentFact.Fail("surface", "present-eval", code, message));
    }

    /// <summary>
    /// 已烘面落笔面：把整屏求值编排的落笔口接到**同一张已烘合成位图**上。
    /// <para>D≤1 是零写（<see cref="KeepComposed"/>）：<see cref="SurfaceWindowComposition.Compose"/> 刚把页场与
    /// 深度序卡面写进本图，再搬一次只会把已烘像素抹掉。</para>
    /// <para>D≥2 只接受已编码 <see cref="SurfaceEvalPixelFormat.SrgbRgba8"/>：线性 f32 的色彩空间编码
    /// 属求值端口（<c>PenetrationContract</c> 的唯一解码口径），载体侧不再写第二份。</para>
    /// <para>缝测量与落笔同一块内存：<see cref="MeasureBoundaryDelta"/> 读 <c>_baked</c> 上刚被覆写的邻边，
    /// 编码域 = sRGB 8 位（与出屏同域），不做任何线性↔sRGB 转换。</para>
    /// </summary>
    private sealed class BakedEvalSurface : ISurfaceEvalSurface, IDisposable
    {
        private readonly Graphics _graphics;
        private readonly Bitmap _baked;
        private readonly SurfaceEvalTileGrid _grid;
        private Bitmap? _scratch;
        private byte[]? _row;

        internal BakedEvalSurface(Graphics graphics, Bitmap baked, in SurfaceEvalTileGrid grid)
        {
            _graphics = graphics;
            _baked = baked;
            _grid = grid;
        }

        /// <summary>本 tile 保留已烘像素（零写；调用只为账本与诊断）。</summary>
        /// <param name="tileIndex">tile 下标（行主序）。</param>
        public void KeepComposed(int tileIndex)
        {
            // 保留已烘像素：本图已是页场 + 深度序卡面，任何重搬都会抹掉已烘内容。
        }

        public void BlitComposed(
            int tileIndex, SurfaceEvalPixelRect pixelBounds, in SurfaceEvalTileResult result)
        {
            if (result.Status != SurfaceEvalTileStatus.Composed)
            {
                throw new InvalidOperationException(
                    $"BakedEvalSurface:BlitComposed 收到非 Composed 结果（{result.Status}）");
            }

            if (result.Format != SurfaceEvalPixelFormat.SrgbRgba8)
            {
                throw new NotSupportedException(
                    "surface-eval:format-unsupported:" + result.Format + "（载体只接受 SrgbRgba8）");
            }

            if (result.Width != pixelBounds.Width || result.Height != pixelBounds.Height)
            {
                throw new InvalidOperationException(
                    $"surface-eval:size-mismatch:{result.Width}×{result.Height} vs {pixelBounds.Width}×{pixelBounds.Height}");
            }

            var width = Math.Max(result.Width, _scratch?.Width ?? 0);
            var height = Math.Max(result.Height, _scratch?.Height ?? 0);
            if (_scratch is null || _scratch.Width < result.Width || _scratch.Height < result.Height)
            {
                _scratch?.Dispose();
                _scratch = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            }

            var rowBytes = result.Width * 4;
            if (_row is null || _row.Length < rowBytes) _row = new byte[rowBytes];
            var row = _row;
            var pixels = result.Pixels;
            var data = _scratch.LockBits(
                new Rectangle(0, 0, result.Width, result.Height),
                ImageLockMode.WriteOnly,
                PixelFormat.Format32bppPArgb);
            try
            {
                for (var y = 0; y < result.Height; y++)
                {
                    // SrgbRgba8（R,G,B,A）→ GDI+ 32bpp 内存序（B,G,R,A）：只换通道序，不做色彩空间转换。
                    var sourceRow = pixels.Span.Slice(y * result.StrideBytes, rowBytes);
                    for (var x = 0; x < result.Width; x++)
                    {
                        var o = x * 4;
                        row[o] = sourceRow[o + 2];
                        row[o + 1] = sourceRow[o + 1];
                        row[o + 2] = sourceRow[o];
                        row[o + 3] = sourceRow[o + 3];
                    }

                    Marshal.Copy(row, 0, data.Scan0 + (y * data.Stride), rowBytes);
                }
            }
            finally
            {
                _scratch.UnlockBits(data);
            }

            _graphics.DrawImage(
                _scratch,
                new Rectangle(pixelBounds.X, pixelBounds.Y, result.Width, result.Height),
                new Rectangle(0, 0, result.Width, result.Height),
                GraphicsUnit.Pixel);
        }

        /// <summary>
        /// 缝测量：本 tile **内侧贴边**的一列/行（取自刚写出的 <paramref name="result"/>）对**相邻已烘区贴边**的一列/行
        /// （取自同一张 <c>_baked</c>，位于本 tile 之外的紧邻像素）。
        /// <para>返回该边全部像素、R/G/B（α 非全 255 时含 α）的最大级差 0..255。α 两侧都为 255 时不参与。</para>
        /// <para>任一前提不成立（格式不支持 / 非 Composed / 方位无边 / tile 越界 / 邻带越出位图）⇒ -1：
        /// 「没测」与「测了没有缝（0）」是两个事实，禁压平。</para>
        /// </summary>
        /// <param name="tileIndex">求值 tile 下标（行主序）。</param>
        /// <param name="result">该 tile 的已合成结果（读取其贴边像素）。</param>
        /// <param name="direction">须测量的边（相对本 tile）。</param>
        public int MeasureBoundaryDelta(
            int tileIndex, in SurfaceEvalTileResult result, SurfaceEvalSeamDirection direction)
        {
            if (direction == SurfaceEvalSeamDirection.None) return -1;
            if (result.Status != SurfaceEvalTileStatus.Composed) return -1;
            if (result.Format != SurfaceEvalPixelFormat.SrgbRgba8) return -1;
            if ((uint)tileIndex >= (uint)_grid.TileCount) return -1;

            var bounds = _grid.PixelBoundsOf(tileIndex);
            if (bounds.Width <= 0 || bounds.Height <= 0) return -1;
            if (result.Width != bounds.Width || result.Height != bounds.Height) return -1;

            var column = tileIndex % _grid.TilesX;
            var row = tileIndex / _grid.TilesX;
            switch (direction)
            {
                case SurfaceEvalSeamDirection.Left when column == 0: return -1;
                case SurfaceEvalSeamDirection.Right when column + 1 >= _grid.TilesX: return -1;
                case SurfaceEvalSeamDirection.Top when row == 0: return -1;
                case SurfaceEvalSeamDirection.Bottom when row + 1 >= _grid.TilesY: return -1;
            }

            // 已烘侧取样带 = 本 tile 之外、紧邻的一列/行（不跨 tile、不越界）。
            int bandX, bandY, bandW, bandH;
            switch (direction)
            {
                case SurfaceEvalSeamDirection.Left:
                    bandX = bounds.X - 1;
                    bandY = bounds.Y;
                    bandW = 1;
                    bandH = bounds.Height;
                    break;
                case SurfaceEvalSeamDirection.Right:
                    bandX = bounds.X + bounds.Width;
                    bandY = bounds.Y;
                    bandW = 1;
                    bandH = bounds.Height;
                    break;
                case SurfaceEvalSeamDirection.Top:
                    bandX = bounds.X;
                    bandY = bounds.Y - 1;
                    bandW = bounds.Width;
                    bandH = 1;
                    break;
                default:
                    bandX = bounds.X;
                    bandY = bounds.Y + bounds.Height;
                    bandW = bounds.Width;
                    bandH = 1;
                    break;
            }

            if (bandX < 0 || bandY < 0 || bandX + bandW > _baked.Width || bandY + bandH > _baked.Height)
            {
                return -1;
            }

            // 落笔与读取必须同一块内存：先把 GDI+ 已提交的绘制刷到目标位图再读。
            _graphics.Flush(FlushIntention.Sync);

            var vertical = direction is SurfaceEvalSeamDirection.Left or SurfaceEvalSeamDirection.Right;
            var length = vertical ? bounds.Height : bounds.Width;
            var pixels = result.Pixels;
            var stride = result.StrideBytes;
            var data = _baked.LockBits(
                new Rectangle(bandX, bandY, bandW, bandH),
                ImageLockMode.ReadOnly,
                PixelFormat.Format32bppPArgb);
            try
            {
                var max = 0;
                for (var i = 0; i < length; i++)
                {
                    // tile 内侧贴边像素（sRGB8 直序 R,G,B,A）。
                    var tileOffset = direction switch
                    {
                        SurfaceEvalSeamDirection.Left => i * stride,
                        SurfaceEvalSeamDirection.Right => (i * stride) + ((bounds.Width - 1) * 4),
                        SurfaceEvalSeamDirection.Top => i * 4,
                        _ => ((bounds.Height - 1) * stride) + (i * 4),
                    };

                    // 已烘邻边像素（GDI+ 32bpp 内存序 B,G,R,A）。
                    var bakedPixel = vertical
                        ? data.Scan0 + (i * data.Stride)
                        : data.Scan0 + (i * 4);

                    var b = Marshal.ReadByte(bakedPixel, 0);
                    var g = Marshal.ReadByte(bakedPixel, 1);
                    var r = Marshal.ReadByte(bakedPixel, 2);
                    var a = Marshal.ReadByte(bakedPixel, 3);

                    var src = pixels.Span.Slice(tileOffset, 4);
                    max = Math.Max(max, Math.Abs(src[0] - r));
                    max = Math.Max(max, Math.Abs(src[1] - g));
                    max = Math.Max(max, Math.Abs(src[2] - b));

                    // α：两侧都 255 时跳过（不透明区的 α 没有缝可言）。
                    if (a != 255 || src[3] != 255) max = Math.Max(max, Math.Abs(src[3] - a));

                    if (max >= 255) break;
                }

                return max;
            }
            finally
            {
                _baked.UnlockBits(data);
            }
        }

        public void Dispose()
        {
            // 只释放自建的临时缓冲；目标位图归合成器池（禁止 Dispose）。
            _scratch?.Dispose();
            _scratch = null;
        }
    }

    /// <summary>每窗口挂载状态与求值缓存（只由 UI 线程读写）。</summary>
    private sealed class Hook
    {
        internal PaintEventHandler? Handler { get; set; }

        /// <summary>NoHost 事实是否已上报（每窗口一次）。</summary>
        internal bool NoHostReported { get; set; }

        /// <summary>求值接线事实是否已上报（每窗口一次；接线缺失不逐帧刷）。</summary>
        internal bool EvalReported { get; set; }

        /// <summary>整屏求值编排器（端口注入后构造一次；清单缓冲随之复用）。</summary>
        internal SurfaceVolumeScreenEvaluator? Evaluator { get; set; }

        /// <summary>D≤1 上限校验用清单（与编排器内部清单分开，互不干扰）。</summary>
        internal List<SurfaceEvalTilePlan> Plan { get; } = new();

        /// <summary>已缓存的体积**内容代次**（-1 = 从未取过；代次从 0 起算，0 单独表示尚未发布）。</summary>
        internal long EvalGeneration { get; set; } = -1;

        /// <summary>该代次的体积表（<c>null</c> = 本代明确放弃体积路径）。</summary>
        internal SurfaceVolumeTable? EvalTable { get; set; }

        /// <summary>该代次的光学参数（同代同值）。</summary>
        internal SurfaceEvalParameters EvalParameters { get; set; }

        /// <summary><see cref="Plan"/> 对应的内容代次（同代不重规划）。</summary>
        internal long PlanGeneration { get; set; } = -1;
    }
}

/// <summary>
/// 整窗合成前的**唯一排序执行点**：把「键 → 几何」按快照声明顺序排成落笔序列。
/// <para>为什么必须有这一层：<see cref="SurfaceWindowComposition.Compose"/> 只按传入列表的先后落笔，
/// 而载体侧的卡片表来自弱表/控件树（枚举序未定义）。声明顺序的唯一真源是
/// <see cref="SurfaceFrameSnapshot.OrderedKeys"/>，因此排序只能发生在这里一次，
/// 下游（合成器）继续不自算排序，载体侧也不再提供任何顺序（只给几何）。</para>
/// <para>判据（可失败）：<see cref="Unordered"/> 必须为 0。它只在「载体有卡、声明表里没有该键」时增长，
/// 也就是顺序出现第二根的唯一痕迹；把它计数而不是静默追加，是为了让「又绕回枚举序」可被读数抓到。</para>
/// </summary>
internal static class SurfacePresentOrder
{
    /// <summary>按声明顺序排好的落笔序列 + 两条判据计数。</summary>
    /// <param name="Cards">落笔序列（声明序的子序列；声明表里没有的卡不进入）。</param>
    /// <param name="Ordered">来自声明表的条目数。</param>
    /// <param name="Unordered">不在声明表里的条目数（必须为 0）。</param>
    internal readonly record struct Result(List<SurfaceComposedCard> Cards, int Ordered, int Unordered);

    /// <summary>按 <see cref="SurfaceFrameSnapshot.OrderedKeys"/> 排序（每键只落一次）。</summary>
    /// <param name="snapshot">窗口帧快照（提供声明顺序）。</param>
    /// <param name="byKey">载体侧几何（键 → 合成输入；不含顺序）。</param>
    internal static Result Of(
        SurfaceFrameSnapshot snapshot, IReadOnlyDictionary<string, SurfaceComposedCard> byKey)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(byKey);

        var keys = snapshot.OrderedKeys;
        var cards = new List<SurfaceComposedCard>(Math.Min(keys.Count, byKey.Count));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ordered = 0;
        for (var i = 0; i < keys.Count; i++)
        {
            var key = keys[i];
            if (!seen.Add(key)) continue;
            if (!byKey.TryGetValue(key, out var card)) continue;
            cards.Add(card);
            ordered++;
        }

        // 声明表外的键：计数但不落笔（落笔等于承认载体枚举序是第二套顺序真源）。
        var unordered = 0;
        foreach (var key in byKey.Keys)
        {
            if (!seen.Contains(key)) unordered++;
        }

        return new Result(cards, ordered, unordered);
    }
}
