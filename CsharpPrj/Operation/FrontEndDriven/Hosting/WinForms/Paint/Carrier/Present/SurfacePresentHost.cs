#nullable enable

using System;
using System.Diagnostics;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;
using FrontEndDriven.WinForms.Paint.Carrier.Skin;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using ContractFramework.Runtime;
using MathematicalAlgorithms.Surface;
using Share.SurfacePaint.Hosting;
using Share.Conversation.Rendering.Surface;
using Share.SurfaceVolume;
using Share.SurfaceVolume.Eval;
using Share.SurfaceVolume.Model;

namespace FrontEndDriven.WinForms.Paint.Carrier.Present;

/// <summary>
/// 整窗上屏阶段（**窗口像素唯一生产点**）：一次合成 + 只贴一次图，与控件数无关。
/// <para>驱动有三条，共用同一个 <see cref="EnsureComposite"/>：
/// ①帧交付（<see cref="RequestPresent"/>，UI 线程消息）——**主驱动**；
/// ②窗体自身 Paint（<see cref="PresentTo"/>）——只负责窗体自己的露出区；
/// ③心跳（<see cref="DrivePresent"/>，<see cref="SurfacePresentWatch"/> 按拍调用）——不依赖「有帧」，
/// 让「申请进入 composed」与「就绪超时求值」都不再寄生在交付上。
/// 为什么必须以①为主：窗体客户区被 <c>Dock=Fill</c> 的根容器整块覆盖，窗体更新区恒为空，
/// <c>Invalidate</c> 不产生 WM_PAINT；把迁移挂在 Paint 上等于让它永不发生（2026-11-13 实证）。</para>
/// <para>为什么控件也要参与：子控件是独立 HWND，各自持有像素面，窗体的贴图压不到它们之上。
/// 迁移后控件不再自绘，只把**同一张**合成图里属于自己的那块拷贝上来（见 <see cref="TryPaintComposed"/>），
/// 因此像素仍只有一个生产者。</para>
/// <para>层级：窗体贴图在底（露出区），原生控件（属性通道）自绘于其上。</para>
/// </summary>
internal static class SurfacePresentHost
{
    // 键是 Form、值是每窗口账本；被**多个线程**读（UI 线程落笔、刷新线程发健康/采集行、心跳线程采样），
    // 因此必须是线程安全的映射（与 SurfaceRefreshHost.Hosts 同一选择），不能是普通 Dictionary：
    // 一个窗口的 Attach/Detach 与另一个窗口的读数并发时，普通 Dictionary 会撕裂/抛集合已修改。
    private static readonly ConditionalWeakTable<Form, Hook> Hooks = new();

    /// <summary>
    /// 跨窗口累计的无内容上屏次数（**投影**：逐窗口账本求和，不是第二本账）。
    /// <para>逐窗口判据必须用 <see cref="FactsOf"/>：进程累计按窗口发布会把其它窗口的量算进本窗口
    /// （单窗口读数因此不可复算）。</para>
    /// </summary>
    internal static long EmptyPresents
    {
        get
        {
            var total = 0L;
            foreach (var pair in Hooks) total += Interlocked.Read(ref pair.Value.EmptyPresentsCount);
            return total;
        }
    }

    /// <summary>
    /// 该窗口的呈现账（**唯一账本**：每个事实只由本窗口的上屏段写入）。
    /// <para>未挂载 ⇒ 全 0：调用方按窗口取增量，缺失即无事实（不拿别的窗口补）。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    internal static PresentFacts FactsOf(Form? form)
        => form is not null && Hooks.TryGetValue(form, out var hook) ? hook.Facts : default;

    /// <summary>
    /// 一个窗口的呈现计数集合。
    /// <para><see cref="ComposedPresents"/>：成功合成并落笔次数（判据 S1：每帧恰 +1，与控件数无关）；
    /// <see cref="OrderedDraws"/>/<see cref="UnorderedDraws"/>：判据 A 分子/分母（后者稳态必须 0）。</para>
    /// </summary>
    internal readonly record struct PresentFacts(
        long PresentRequests,
        long ComposedPresents,
        long EmptyPresents,
        long CaptureSkips,
        long OrderedDraws,
        long UnorderedDraws,
        long CardBlits,
        long EvalRuns,
        long EvalTiles,
        long EvalFailures);

    /// <summary>挂载整窗上屏（同一窗体幂等）。</summary>
    /// <param name="form">窗口根。</param>
    internal static void Attach(Form form)
    {
        ArgumentNullException.ThrowIfNull(form);
        if (Hooks.TryGetValue(form, out _)) return;

        var hook = new Hook(form);
        hook.Handler = (_, e) => Present(form, e);
        form.Paint += hook.Handler;

        // 首次真正可见 = 第三个驱动点：显式推进一次合成，不再只在「有帧交付」时才推进。
        // 用 DrivePresent 而非 RequestPresent：presentRequests 的口径保持「交付驱动的上屏请求」，
        // 心跳/首次可见的驱动单独记 watchDrives（同一事实不设两个写者）。
        hook.ShownHandler = (_, _) => DrivePresent(form);
        form.Shown += hook.ShownHandler;

        // 命名处理器：Detach 能成对解绑。匿名 lambda 摘不掉，重复挂载即重复订阅（每多一次就多一条 Detach 链）。
        hook.DisposedHandler = (_, _) => Detach(form);
        form.Disposed += hook.DisposedHandler;
        Hooks.Add(form, hook);

        // 观测/驱动心跳：挂载即首拍（已可见窗口在此完成首次驱动，Shown 尚未发生时由 Shown 补）。
        SurfacePresentWatch.Start(form);
    }

    /// <summary>摘除整窗上屏（幂等）。</summary>
    /// <param name="form">窗口根。</param>
    internal static void Detach(Form form)
    {
        if (!Hooks.TryGetValue(form, out var hook)) return;
        if (hook.Handler is not null && !form.IsDisposed) form.Paint -= hook.Handler;
        if (hook.ShownHandler is not null && !form.IsDisposed) form.Shown -= hook.ShownHandler;
        if (hook.DisposedHandler is not null && !form.IsDisposed) form.Disposed -= hook.DisposedHandler;
        hook.Handler = null;
        hook.ShownHandler = null;
        hook.DisposedHandler = null;
        SurfacePresentWatch.Stop(form);
        hook.Dispose();
        Hooks.Remove(form);
    }

    /// <summary>窗体当前是否挂着整窗上屏。</summary>
    internal static bool IsAttached(Form? form) => form is not null && Hooks.TryGetValue(form, out _);

    /// <summary>
    /// 心跳驱动的上屏尝试（**UI 线程**；不依赖帧交付，也不为空内容整窗失效）。
    /// <para>存在理由：唯一的旧驱动点 <see cref="RequestPresent"/> 只由交付分支经 BeginInvoke 调用；
    /// 交付不发生则「申请进入 composed」永不推进，连「没合成」的证据也产不出来（2026-11-14 实证）。</para>
    /// <para>空内容只记账并回报状态机（页底承接即可），**不失效**：否则每秒一次整窗重绘；
    /// 同代复用同样不失效（像素没变）——「本拍是否新合成」由 <see cref="EnsureComposite"/> 自己回答，
    /// 不再用计数前后值旁证。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    /// <returns>是否真的尝试过（false = 未挂载 / 已生效 / 客户区为 0，不构成本拍驱动）。</returns>
    internal static bool DrivePresent(Form? form)
    {
        if (form is null || form.IsDisposed || !form.IsHandleCreated) return false;
        if (!Hooks.TryGetValue(form, out var hook)) return false;
        if (SurfaceRefreshHost.ComposedWindow(form)) return false;

        var client = form.ClientSize;
        if (client.Width <= 0 || client.Height <= 0) return false;

        if (EnsureComposite(form, hook, client) != CompositeOutcome.Composed) return true;

        form.Invalidate(invalidateChildren: false);
        SkinDecorator.InvalidateComposedWindow(form);
        return true;
    }

    private static void Present(Form form, PaintEventArgs e)
        => PresentTo(form, e.Graphics, form.ClientSize);

    /// <summary>
    /// 帧交付驱动的上屏（**UI 线程**；由 <see cref="SurfaceRefreshHost.Deliver"/> 经 BeginInvoke 调用）。
    /// <para>不依赖 WM_PAINT：合成与呈现模型迁移都在这里发生，随后把重绘分发给窗体露出区与已挂控件。
    /// 没有内容时页底色仍由 <see cref="PresentTo"/> 铺（唯一落笔体），绝不留下无人落笔的真空。</para>
    /// <para>与 <see cref="DrivePresent"/> 共用同一条「合成 → 失效」实现：两条驱动只差「是否为本拍记一次交付请求」
    /// 与「同代复用要不要重绘」这两项显式差异，不存在第二份失效/铺底逻辑。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    internal static void RequestPresent(Form? form)
    {
        if (form is null || form.IsDisposed || !form.IsHandleCreated) return;
        if (!Hooks.TryGetValue(form, out var hook)) return;

        Interlocked.Increment(ref hook.PresentRequestsCount);
        var client = form.ClientSize;
        if (client.Width <= 0 || client.Height <= 0) return;

        var outcome = EnsureComposite(form, hook, client);
        // 露出区由窗体 Paint 落笔（PresentTo 统一决定贴合成图还是铺页底）；已 composed 的控件各自拷贝对应区域。
        form.Invalidate(invalidateChildren: false);
        if (outcome != CompositeOutcome.Missing) SkinDecorator.InvalidateComposedWindow(form);
    }

    /// <summary>
    /// 上屏段的**唯一落笔体**（Paint 事件只做转发，像素判据用例调同一入口）。
    /// <para>不变式：本方法返回后窗体客户区一定有不透明像素——有合成就贴整窗合成图，
    /// 没有就铺页底色。<c>return</c> 前必须已经落过笔，否则窗体在 <c>AllPaintingInWmPaint</c> 下
    /// 直接停在双缓冲初值（纯黑），这正是「合成没产出 ⇒ 整窗大面积纯黑」的结构成因。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    /// <param name="graphics">窗体绘制面（Paint 事件给出的 Graphics）。</param>
    /// <param name="client">客户区像素尺寸。</param>
    internal static void PresentTo(Form form, Graphics graphics, Size client)
    {
        if (client.Width <= 0 || client.Height <= 0) return;

        // 窗口级背板采集会以 WM_PRINT 重入；此时留空（父级背景即「背后」），防递归。
        // 这一条是**唯一**允许不落笔的出口：它不面向屏幕（采集读的是「背后」，铺页底会污染背板）。
        if (SurfaceWindowBackdropSource.IsCapturing)
        {
            if (Hooks.TryGetValue(form, out var capturing)) Interlocked.Increment(ref capturing.CaptureSkipsCount);
            return;
        }

        if (!Hooks.TryGetValue(form, out var hook)) return;
        if (EnsureComposite(form, hook, client) == CompositeOutcome.Missing)
        {
            SurfaceWindowComposition.PaintPageBase(graphics, client, form.BackColor);
            return;
        }

        // 上屏：整窗一次贴图（窗体露出区的唯一落笔点；子控件区由各自拷贝合成图）。
        graphics.DrawImageUnscaled(hook.Composite!, 0, 0);
    }

    /// <summary>
    /// composed 路径下控件的**唯一落笔体**：把自己的客户区从整窗合成图里拷上来。
    /// <para>返回 false ⇒ 本拍不该由合成图承接（模型未接管 / 合成图缺失或停滞）：调用方必须回退 legacy 自绘。
    /// 停滞时顺带把事实回报状态机（<see cref="SurfaceRefreshHost.ObservePresent"/>），由它决定是否退回 legacy。</para>
    /// </summary>
    /// <param name="control">已挂控件。</param>
    /// <param name="graphics">控件绘制面。</param>
    /// <returns>是否已从合成图落笔。</returns>
    internal static bool TryPaintComposed(Control control, Graphics graphics)
    {
        if (control.IsDisposed) return false;
        var form = control.FindForm();
        if (form is null || !Hooks.TryGetValue(form, out var hook)) return false;
        if (!SurfaceRefreshHost.ComposedWindow(form)) return false;

        var composite = hook.Composite;
        if (composite is null || composite.Width <= 0 || composite.Height <= 0) return false;

        // 注：**不以「合成图是否新鲜」决定退回**。已接管后，上一帧合成图是最后一张已知正确的整窗像素，
        // 贴它永远优于退回逐控件自绘（两套模型的像素会来回翻，实测会 composed→legacy→composed 抖动）。
        // 「新鲜度」只有一个判据：SurfaceRefreshHost.ObservePresentCore 的同一只合成时钟
        // （_lastComposeMs + StallTimeoutMs）决定模型是否退回 legacy；本方法只消费模型结论，不另立时钟。
        // 静止但不空白：像素仍是最后一张好帧，不存在「谁都不画」。

        Point origin;
        try
        {
            origin = form.PointToClient(control.PointToScreen(Point.Empty));
        }
        catch (Exception)
        {
            return false;
        }

        var source = Rectangle.Intersect(
            new Rectangle(origin, control.ClientSize),
            new Rectangle(0, 0, composite.Width, composite.Height));
        if (source.Width <= 0 || source.Height <= 0) return false;

        var destination = new Rectangle(source.X - origin.X, source.Y - origin.Y, source.Width, source.Height);
        graphics.DrawImage(composite, destination, source, GraphicsUnit.Pixel);
        Interlocked.Increment(ref hook.CardBlitsCount);
        return true;
    }

    /// <summary>
    /// 保证本拍有一张可上屏的合成图（同一快照代次只合成一次）：合成 → 整屏求值 → 覆写。
    /// <para>没有快照/没有内容 ⇒ 回报 <see cref="SurfacePresentModelEvent.ComposeMissing"/> 并返回
    /// <see cref="CompositeOutcome.Missing"/>（页底色承接，绝不留真空）。</para>
    /// <para>返回值同时回答两个不同问题：<see cref="CompositeOutcome.Missing"/> 之外 = 有图可贴
    /// （PresentTo 据此选择贴图/铺页底）；<see cref="CompositeOutcome.Composed"/> = 本拍是否**新**合成
    /// （心跳驱动据此决定要不要重绘）。两者由本方法唯一产出，调用方不再用计数前后值旁证。</para>
    /// </summary>
    private static CompositeOutcome EnsureComposite(Form form, Hook hook, Size client)
    {
        var lookup = SurfaceRefreshHost.LookupSnapshot(form);
        if (lookup.Kind == SurfaceRefreshHost.SurfaceSnapshotKind.NoHost)
        {
            ReportNoHostOnce(form, hook);
            Interlocked.Increment(ref hook.EmptyPresentsCount);
            SurfaceRefreshHost.ObservePresent(form, composed: false);
            return CompositeOutcome.Missing;
        }

        var snapshot = lookup.Snapshot;
        if (snapshot is null || !snapshot.HasContent)
        {
            Interlocked.Increment(ref hook.EmptyPresentsCount);
            SurfaceRefreshHost.ObservePresent(form, composed: false);
            return CompositeOutcome.Missing;
        }

        // 同代同尺寸复用：交付与 Paint 会各调一次，不得因此合成两遍。
        if (hook.Composite is { } cached
            && hook.CompositeGeneration == snapshot.Generation
            && cached.Width == client.Width && cached.Height == client.Height)
        {
            return CompositeOutcome.Reused;
        }

        // 顺序**只在这里**执行一次：载体只提供「键 → 几何」查表（SkinDecorator.ComposedCardsByKey），
        // 排序真源是快照的 OrderedKeys（Depth → 面积↓ → Key，由 Composer 唯一产出）。
        var order = SurfacePresentOrder.Of(snapshot, SkinDecorator.ComposedCardsByKey(form));

        var target = SurfaceWindowComposition.Rent(client);
        SurfaceWindowComposition.Compose(snapshot, order.Cards, target, form.BackColor);
        Interlocked.Add(ref hook.OrderedDrawsCount, order.Ordered);
        Interlocked.Add(ref hook.UnorderedDrawsCount, order.Unordered);

        // ④ 整屏求值：唯一决策源是组合根。默认 D=0 ⇒ 本段不执行，像素与 legacy 逐像素一致。
        var evalTier = SurfaceCompositionRoot.Mode.ScreenEvalTier;
        if (evalTier != SurfaceEvalDepthTier.PageField)
        {
            RunScreenEval(form, hook, client, snapshot, target, evalTier);
            if (hook.EvalOverlay is { } overlay && overlay.Width == target.Width && overlay.Height == target.Height)
            {
                using var overlayGraphics = Graphics.FromImage(target);
                overlayGraphics.CompositingMode = CompositingMode.SourceOver;
                overlayGraphics.DrawImageUnscaled(overlay, 0, 0);
            }
        }

        hook.Composite = target;
        hook.CompositeGeneration = snapshot.Generation;
        // 成功合成计数：一次成功合成 = 一帧窗口像素已产出（与控件数无关）。
        // 不再另记「重新合成次数」——同一自增点上的第二个计数只是同一事实的第二本账。
        Interlocked.Increment(ref hook.ComposedPresentsCount);

        // 单帧单代：本拍所有像素只来自这一份快照（同一窗口不会半新半旧）。
        SurfaceRefreshHost.RecordPaintedGeneration(form, snapshot.Generation);
        SurfaceRefreshHost.ReleaseConsumed(form, snapshot);

        // 证据面：只有「合成真的完成」才允许呈现模型迁移到 composed。
        SurfaceRefreshHost.ObservePresent(form, composed: true);
        return CompositeOutcome.Composed;
    }

    /// <summary>
    /// 一次 <see cref="EnsureComposite"/> 的三种结论（调用方按需取一个，不再用计数前后值旁证）。
    /// <para>未产生合成图 ⇒ <see cref="Missing"/>；有图但与上一拍同代同尺寸 ⇒ <see cref="Reused"/>；
    /// 本拍真的合成了 ⇒ <see cref="Composed"/>。</para>
    /// </summary>
    private enum CompositeOutcome
    {
        Missing,
        Reused,
        Composed,
    }

    /// <summary>
    /// 整窗上屏已挂载却查不到宿主 ⇒ 本窗口永远不会产出帧：同一窗口只发一次判据事实（不逐帧刷）。
    /// <para>这正是 D1 要保留的区分：旧 <c>?? Empty</c> 把它记成「首帧前的空上屏」，接线缺失因此永久不可见。</para>
    /// </summary>
    private static void ReportNoHostOnce(Form form, Hook hook)
    {
        if (hook.NoHostReported) return;
        hook.NoHostReported = true;
        JudgmentHub.Publish(JudgmentFact.Fail(
            "surface", "present-host", "surface-present-no-host",
            "整窗上屏已挂载，但该窗口没有 SurfaceRefreshHost（未 EnsureFor 或已释放）：本窗口不会产出任何帧"));
    }

    /// <summary>
    /// 整屏求值（组合根第④道闸）：D≤1 零写，只有 D≥2 覆写到叠加层。
    /// <para>结果按**体积内容代次**缓存：同代同视口 ⇒ 求值是 (体积表, 光参数, 页场, 网格) 的纯函数，
    /// 逐帧重算不会产出新像素，只会把秒级开销搬到每一帧（这也是旧实现从未执行到的原因之一）。</para>
    /// <para>背景口径：页场底图（<see cref="SurfaceEvalBackdropSource.PageFieldOnly"/>）。页场缺失时退到
    /// 「页底纯色」并记一条降级事实——它是一个确定的、可观测的结果，绝不把 null 交给端口（那会被拒绝）。</para>
    /// <para>任何异常都在这里收敛为「保留已烘面 + 事实」，不抛到 Paint（抛出去会连整帧上屏一起丢掉）。</para>
    /// </summary>
    private static void RunScreenEval(
        Form form, Hook hook, Size client, SurfaceFrameSnapshot snapshot, Bitmap baked, SurfaceEvalDepthTier tier)
    {
        var ports = SurfaceCompositionRoot.Ports;
        var source = ports.FrameSource;
        if (source is null)
        {
            ReportEvalBlocked(hook, "surface-eval-no-frame-source",
                "组合根档位 > D=0，但没有体积表来源（ISurfaceEvalFrameSource）：求值未执行，像素保持已烘面结果");
            return;
        }

        // 代次取**内容代次**（只在体积输入变化时 +1）；快照代次逐帧递增，拿它查表会几乎每帧都「陈旧」。
        var generation = source.Generation;
        if (generation == 0) return;

        if (hook.EvalGeneration != generation)
        {
            // 取表/参数本身可能因「代次在两次读取之间被推进」而抛（单发布者在刷新线程）：
            // 这里必须收成降级事实，绝不能让异常冒出 BeginInvoke（那会掀掉整帧上屏）。
            try
            {
                hook.EvalTable = source.TableOf(generation);
                hook.EvalParameters = source.ParametersOf(generation);
                hook.PlanGeneration = -1;
                hook.EvalGeneration = generation;
            }
            catch (Exception ex)
            {
                DropOverlay(hook);
                Interlocked.Increment(ref hook.EvalFailureCount);
                FrontEndDriven.Diagnostics.FrontEndDrivenLog.Log("surface.eval.degraded", new
                {
                    window = Glyph(form),
                    generation,
                    reason = "eval-failed",
                    detail = ex.GetType().Name + ":" + ex.Message,
                    kept = "baked",
                });
                return;
            }
        }

        // null = 本代**明确放弃**体积路径（不是空表）：直接走既有整窗合成，不得当 D=0 把卡面抹掉。
        var table = hook.EvalTable;
        if (table is null)
        {
            DropOverlay(hook);
            return;
        }

        var grid = new SurfaceEvalTileGrid(table, SurfaceLocMath.PixelsPerDip(form.DeviceDpi));
        if (grid.PixelWidth != client.Width || grid.PixelHeight != client.Height)
        {
            ReportEvalBlocked(hook, "surface-eval-viewport-mismatch",
                $"体积表视口 {grid.PixelWidth}×{grid.PixelHeight}px 与客户区 {client.Width}×{client.Height}px 不一致：求值未执行");
            DropOverlay(hook);
            return;
        }

        if (tier == SurfaceEvalDepthTier.BakedFaces)
        {
            // 本档不求值：清掉可能残留的上一代叠加层，避免把旧代玻璃像素贴到新帧上。
            DropOverlay(hook);
            // 同代复用：规划清单只随内容代次变化，代次没变就不重算（规划是 tile×体积 的开销）。
            if (hook.PlanGeneration == generation) return;

            // D≤1 上限：清单只要出现 D≥2 tile，就是「档位说不能算、几何说必须算」——立即失败，禁静默按 D≤1 出图。
            SurfaceVolumeEvalPlanner.Build(grid, table, hook.Plan);
            hook.PlanGeneration = generation;
            for (var i = 0; i < hook.Plan.Count; i++)
            {
                var entry = hook.Plan[i];
                if (entry.Tier != SurfaceEvalDepthTier.Composite) continue;

                ReportEvalBlocked(hook, "surface-eval-tier-overflow",
                    $"档位上限定为 D≤1，但 tile {entry.TileIndex}（{entry.Reason}，深度上界 {entry.DepthUpperBound}）必须走 D≥2");
                return;
            }

            return;
        }

        var compositor = ports.Compositor;
        if (compositor is null)
        {
            // Configure 期已强校验；此处只兜「端口被换掉」的装配漂移。
            ReportEvalBlocked(hook, "surface-eval-no-compositor",
                "组合根档位为 D≥2，但没有注入求值端口（ISurfaceVolumeCompositor）：求值未执行");
            return;
        }

        // 同代且同视口：叠加层已由上一拍算过，直接复用。
        if (hook.EvalOverlay is { } existing
            && hook.EvalOverlayGeneration == generation
            && existing.Width == client.Width && existing.Height == client.Height)
        {
            return;
        }

        hook.Evaluator ??= new SurfaceVolumeScreenEvaluator(compositor);
        hook.EvalOverlay?.Dispose();
        hook.EvalOverlay = new Bitmap(client.Width, client.Height, PixelFormat.Format32bppPArgb);
        hook.EvalOverlayGeneration = generation;
        using (var clear = Graphics.FromImage(hook.EvalOverlay))
        {
            clear.CompositingMode = CompositingMode.SourceCopy;
            clear.Clear(Color.Transparent);
        }

        var scale = SurfaceLocMath.PixelsPerDip(form.DeviceDpi);
        var evalStarted = Stopwatch.GetTimestamp();
        try
        {
            using var overlayGraphics = Graphics.FromImage(hook.EvalOverlay);
            overlayGraphics.CompositingMode = CompositingMode.SourceCopy;
            using var surface = new BakedEvalSurface(overlayGraphics, hook.EvalOverlay, baked, grid);

            // 保护集与体积表必须**同一次代次**：用本拍读到的同一个 generation，绝不重读 FrameSource.Generation。
            var protectedRegions = source.ProtectedRegionsOf(generation);
            using var backdrop = new PageFieldEvalBackdrop(snapshot.PageField, form.BackColor, scale);
            if (!backdrop.HasPageField)
            {
                ReportEvalDegraded(hook, generation, "backdrop-uniform",
                    "本拍页场缺失：背景退到页底纯色（确定性降级），求值照常执行，玻璃仍由虚拟矩阵产出");
            }

            var ledger = hook.Evaluator.Evaluate(
                grid, table, surface, backdrop, hook.EvalParameters, protectedRegions, tier);

            Interlocked.Increment(ref hook.EvalRunCount);
            Interlocked.Add(ref hook.EvalComposedTileCount, ledger.ComposedTiles);
            FrontEndDriven.Diagnostics.FrontEndDrivenLog.Log("surface.frame.screen_eval", new
            {
                window = Glyph(form),
                generation,
                tier = tier.ToString().ToLowerInvariant(),
                tiles = ledger.TileCount,
                composed = ledger.ComposedTiles,
                kept = ledger.KeptComposedTiles,
                skipped = ledger.SkippedTiles,
                protectedTiles = ledger.ProtectedTiles,
                backdrop = backdrop.HasPageField ? "page-field" : "page-base",
                seamLevel = ledger.Seam.MaxLevel,
                elapsedMs = Math.Round(
                    (Stopwatch.GetTimestamp() - evalStarted) * 1000.0 / Stopwatch.Frequency, 2),
            });
        }
        catch (Exception ex)
        {
            // 求值失败 ≠ 整帧失败：清空叠加层（避免半张旧像素）并保留已烘面像素。
            DropOverlay(hook);
            Interlocked.Increment(ref hook.EvalFailureCount);
            FrontEndDriven.Diagnostics.FrontEndDrivenLog.Log("surface.eval.degraded", new
            {
                window = Glyph(form),
                generation,
                reason = "eval-failed",
                detail = ex.GetType().Name + ":" + ex.Message,
                kept = "baked",
            });
        }
    }

    /// <summary>丢弃求值叠加层（回到纯已烘面像素；代次置 -1 以便同代可重算）。</summary>
    private static void DropOverlay(Hook hook)
    {
        hook.EvalOverlay?.Dispose();
        hook.EvalOverlay = null;
        hook.EvalOverlayGeneration = -1;
    }

    /// <summary>求值接线事实（每窗口一次；失败事实必须可见，不得压平成「没有体积」）。</summary>
    /// <param name="hook">该窗口挂载状态。</param>
    /// <param name="code">事实码。</param>
    /// <param name="message">事实说明。</param>
    private static void ReportEvalBlocked(Hook hook, string code, string message)
    {
        if (hook.EvalReported) return;
        hook.EvalReported = true;
        JudgmentHub.Publish(JudgmentFact.Fail("surface", "present-eval", code, message));
    }

    /// <summary>求值降级事实（按代次去重：同一代次只落一条，不逐帧刷）。</summary>
    private static void ReportEvalDegraded(Hook hook, long generation, string reason, string detail)
    {
        if (hook.EvalDegradedGeneration == generation) return;
        hook.EvalDegradedGeneration = generation;
        FrontEndDriven.Diagnostics.FrontEndDrivenLog.Log("surface.eval.degraded", new
        {
            window = Glyph(hook.Form),
            generation,
            reason,
            detail,
            kept = "baked+evaluated",
        });
    }

    private static string Glyph(Form? form)
        => form is null ? "none" : SurfaceAmbient.IdOf(form);

    /// <summary>
    /// 已烘面落笔面：把整屏求值编排的落笔口接到**求值叠加层**上。
    /// <para>叠加层独立于已烘整窗图：同代求值只算一次，之后每帧把叠加层直接压在已烘图上，
    /// 不会因为「重算已烘图」而让 D≥2 的玻璃像素消失。</para>
    /// <para>D≤1 是零写（<see cref="KeepComposed"/>）：已烘图已含页场与卡面。</para>
    /// <para>D≥2 只接受已编码 <see cref="SurfaceEvalPixelFormat.SrgbRgba8"/>：线性 f32 的色彩空间编码
    /// 属求值端口（<c>PenetrationContract</c> 的唯一解码口径），载体侧不再写第二份。</para>
    /// <para>缝测量与落笔读的是两块内存：贴边内侧取自 <paramref name="result"/>，相邻已烘像素取自 <c>_baked</c>。</para>
    /// </summary>
    private sealed class BakedEvalSurface : ISurfaceEvalSurface, IDisposable
    {
        private readonly Graphics _graphics;
        private readonly Bitmap _baked;
        private readonly SurfaceEvalTileGrid _grid;
        private Bitmap? _scratch;
        private byte[]? _row;

        internal BakedEvalSurface(Graphics graphics, Bitmap overlay, Bitmap baked, in SurfaceEvalTileGrid grid)
        {
            _graphics = graphics;
            _baked = baked;
            _grid = grid;
            _ = overlay;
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
        /// （取自已烘整窗图，位于本 tile 之外的紧邻像素）。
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

    /// <summary>每窗口挂载状态与合成/求值缓存（只由 UI 线程读写）。</summary>
    private sealed class Hook : IDisposable
    {
        internal Form Form { get; }

        internal Hook(Form form) => Form = form;

        internal PaintEventHandler? Handler { get; set; }

        /// <summary>窗体首次可见的处理器（摘除时解绑；这是与交付并行的第二个上屏请求点）。</summary>
        internal EventHandler? ShownHandler { get; set; }

        /// <summary>窗体销毁的处理器（摘除时解绑；匿名 lambda 摘不掉，重复挂载即重复订阅）。</summary>
        internal EventHandler? DisposedHandler { get; set; }

        /// <summary>本拍可上屏的整窗合成图（池化缓冲；不要 Dispose）。</summary>
        internal Bitmap? Composite { get; set; }

        /// <summary><see cref="Composite"/> 对应的快照代次。</summary>
        internal long CompositeGeneration { get; set; } = -1;

        // —— 本窗口的呈现账（唯一写入者 = 本窗口上屏段；不再用进程静态计数冒充窗口事实）——
        internal long PresentRequestsCount;
        internal long ComposedPresentsCount;
        internal long EmptyPresentsCount;
        internal long CaptureSkipsCount;
        internal long OrderedDrawsCount;
        internal long UnorderedDrawsCount;
        internal long CardBlitsCount;
        internal long EvalRunCount;
        internal long EvalComposedTileCount;
        internal long EvalFailureCount;

        /// <summary>
        /// 本窗口呈现账的只读快照：每字段各读一次（单调累计，跨字段不保证同一瞬间；
        /// 但绝不混入别的窗口，也不拼「本拍 vs 上一拍」）。
        /// </summary>
        internal PresentFacts Facts => new(
            Interlocked.Read(ref PresentRequestsCount),
            Interlocked.Read(ref ComposedPresentsCount),
            Interlocked.Read(ref EmptyPresentsCount),
            Interlocked.Read(ref CaptureSkipsCount),
            Interlocked.Read(ref OrderedDrawsCount),
            Interlocked.Read(ref UnorderedDrawsCount),
            Interlocked.Read(ref CardBlitsCount),
            Interlocked.Read(ref EvalRunCount),
            Interlocked.Read(ref EvalComposedTileCount),
            Interlocked.Read(ref EvalFailureCount));

        /// <summary>NoHost 事实是否已上报（每窗口一次）。</summary>
        internal bool NoHostReported { get; set; }

        /// <summary>求值接线事实是否已上报（每窗口一次；接线缺失不逐帧刷）。</summary>
        internal bool EvalReported { get; set; }

        /// <summary>求值降级事实对应的代次（同代只落一条）。</summary>
        internal long EvalDegradedGeneration { get; set; } = -1;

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

        /// <summary>求值叠加层（透明底；只有 D≥2 覆写的 tile 有像素）。</summary>
        internal Bitmap? EvalOverlay { get; set; }

        /// <summary><see cref="EvalOverlay"/> 对应的内容代次。</summary>
        internal long EvalOverlayGeneration { get; set; } = -1;

        public void Dispose()
        {
            EvalOverlay?.Dispose();
            EvalOverlay = null;
            Composite = null;
        }
    }
}
