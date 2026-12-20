#nullable enable

using System;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using Card.Surface.Contract.SurfaceField;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;
using FrontEndDriven.WinForms.Paint.Carrier.Skin;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Common.Diagnostics;
using Common.PlaceholderFramework.Core;
using ContractFramework.Runtime;
using FrameworkAbstractions.ComponentRegistry;
using FrontEndDriven.WinForms.Paint.Ports;
using MathematicalAlgorithms.Surface;
using Modules.Threading;
using Modules.Threading.Orchestration;
using Share.SurfacePaint.Hosting;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Geometry;
using Share.SurfaceVolume;
using Share.SurfaceVolume.Eval;
using Share.SurfaceVolume.Model;
using Strategy.SurfaceHosting.Present;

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
/// <para>呈现账：三条驱动的**每一次上屏尝试**都在 <see cref="PresentLedger"/> 上结一笔（同一写者、同一时点整本替换），
/// 「申请 = 合成 + 未合成」「交付 = 成功 + 空交付」由账本构造保证；只有账本缺席（未挂载/已摘除）时读方才渲染
/// <c>null</c>（绑定期归一为 <see cref="LogAbsent.Token"/>），缺数据不再回填 0。</para>
/// </summary>
internal static class SurfacePresentHost
{
    /// <summary>
    /// 合成提交面（唯一写票点）：本类不再解析/持有 Compose 车道，避免构造第二张同窗口票。
    /// 组合根装配一次；未装配 ⇒ null，走就地合成回退。
    /// </summary>
    private static ISurfaceComposeSubmitter? ResolveComposeSubmitter()
        => AppServiceProvider.Resolve<ISurfaceComposeSubmitter>();

    // 键是 Form、值是每窗口账本；被**多个线程**读（UI 线程落笔、刷新线程发健康/采集行、心跳线程采样），
    // 因此必须是线程安全的映射（与 SurfaceRefreshHost.Hosts 同一选择），不能是普通 Dictionary：
    // 一个窗口的 Attach/Detach 与另一个窗口的读数并发时，普通 Dictionary 会撕裂/抛集合已修改。
    private static readonly ConditionalWeakTable<Form, Hook> Hooks = new();

    /// <summary>属性通道本地基色的采样缓存（键 = 控件；值随合成代次/矩形/DPI 失效）。</summary>
    private static readonly ConditionalWeakTable<Control, CompositeSample> CompositeSamples = new();

    /// <summary>
    /// 取本控件矩形在**当前整窗合成图**上的平均色（属性通道唯一可用的真实局部基色）。
    /// <para>为什么不用页底色常量：WinForms 属性通道无 alpha，用页色当底会让控件变成「白块/灰块」；
    /// 合成图已经包含页场与父卡面，采样它才等于「控件背后的像素」。</para>
    /// <para>只读：不写合成图；仅在 UI 线程调用（属性写入本身就在 UI 线程）。</para>
    /// </summary>
    /// <param name="control">目标控件。</param>
    /// <param name="argb">不透明平均色。</param>
    internal static bool TrySampleComposite(Control control, out int argb)
    {
        argb = 0;
        if (control is null || control.IsDisposed || !control.IsHandleCreated) return false;
        var form = control.FindForm();
        if (form is null || !Hooks.TryGetValue(form, out var hook)) return false;
        var composite = hook.Composite;
        if (composite is null || composite.Width <= 0 || composite.Height <= 0) return false;

        var origin = form.PointToClient(control.PointToScreen(Point.Empty));
        var rect = Rectangle.Intersect(
            new Rectangle(origin, control.ClientSize), new Rectangle(Point.Empty, composite.Size));
        if (rect.Width <= 0 || rect.Height <= 0) return false;

        var cache = CompositeSamples.GetValue(control, static _ => new CompositeSample());
        var generation = hook.CompositeGeneration;
        if (cache.Valid && cache.Generation == generation && cache.Rect == rect && cache.Dpi == control.DeviceDpi)
        {
            argb = cache.Argb;
            return true;
        }

        // 合成图以不透明页底起笔（SourceCopy），因此 A 恒为 255；跨步取样即可，无需逐像素。
        var stride = Math.Max(1, Math.Min(rect.Width, rect.Height) / 12);
        long r = 0, g = 0, b = 0, count = 0;
        for (var y = rect.Top; y < rect.Bottom; y += stride)
        {
            for (var x = rect.Left; x < rect.Right; x += stride)
            {
                var pixel = composite.GetPixel(x, y);
                if (pixel.A == 0) continue;
                r += pixel.R;
                g += pixel.G;
                b += pixel.B;
                count++;
            }
        }

        if (count == 0) return false;
        argb = Color.FromArgb(255, (int)(r / count), (int)(g / count), (int)(b / count)).ToArgb();
        cache.Valid = true;
        cache.Generation = generation;
        cache.Rect = rect;
        cache.Dpi = control.DeviceDpi;
        cache.Argb = argb;
        return true;
    }

    private sealed class CompositeSample
    {
        internal bool Valid;
        internal long Generation = -1;
        internal Rectangle Rect;
        internal int Dpi;
        internal int Argb;
    }

    /// <summary>
    /// 跨窗口累计的空交付次数（**投影**：逐窗口账本 <see cref="PresentLedger.Empty"/> 求和，不是第二本账）。
    /// <para>逐窗口判据必须用 <see cref="FactsOf"/>：进程累计按窗口发布会把其它窗口的量算进本窗口
    /// （单窗口读数因此不可复算）。</para>
    /// </summary>
    internal static long EmptyPresents
    {
        get
        {
            var total = 0L;
            foreach (var pair in Hooks) total += pair.Value.Ledger.Empty;
            return total;
        }
    }

    /// <summary>
    /// 该窗口的呈现账（**唯一账本**：每个事实只由本窗口的上屏段写入）。
    /// <para>返回 <c>null</c> = 本窗口**当前没有账本**（未挂载，或已 Detach 摘除）。这与「账本存在但计数为 0」
    /// 是两个不同事实，调用方**必须各自分支**，不得用 <c>?? default</c> / <c>GetValueOrDefault()</c>
    /// 把缺失压回 0（那会把「窗口已摘除」渲染成测量值，2026-11-14 实证：emptyPresents 4 → 0）。</para>
    /// <para>账本由 UI 线程的上屏段整本替换（每笔一次），不存在第二写者；读数只反映该账本生命周期内的事实，
    /// 账本摘除后不再有任何读数（只有"无账本"这一状态）。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    internal static PresentFacts? FactsOf(Form? form)
        => form is not null && Hooks.TryGetValue(form, out var hook) ? hook.Facts : null;

    /// <summary>
    /// 该窗口「有合成图可上屏」的次数（未挂载 ⇒ 0；0 与「账本缺席」不是同一事实，
    /// 需要区分时先读 <see cref="FactsOf"/> 是否为 null）。
    /// </summary>
    internal static long DeliveredPresentsOf(Form? form)
        => FactsOf(form) is { } facts ? facts.Delivered : 0;

    /// <summary>
    /// 呈现计数的**唯一文本投影**：有账本 ⇒ 数值；无账本 ⇒ <c>null</c>
    /// （由 <see cref="LogAbsent.Coerce"/> 在绑定期统一产出 <see cref="LogAbsent.Token"/>）。
    /// <para>本类**不声明**缺值令牌：令牌只在 <see cref="LogAbsent"/> 一处产出，这里返回可空值即可，
    /// 因此「账本缺席」与「账本存在且为零」在日志上可区分（前者 absent，后者 0）。</para>
    /// <para>消费点仍须**各自分支**产出自己的事实（如心跳行同时改 <c>chain</c>），本类只负责取值。</para>
    /// </summary>
    internal static class PresentCounterText
    {
        /// <summary>有账本的数值文本。</summary>
        internal static string Of(long value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>可空测量值：<c>null</c> ⇒ <c>null</c>（令牌由绑定期归一），<c>0</c> ⇒ <c>"0"</c>。</summary>
        internal static string? Of(long? value) => value is { } known ? Of(known) : null;

        /// <summary>按选择器取字段：无账本时返回 <c>null</c>，不做任何缺省回填。</summary>
        internal static string? Of(PresentFacts? facts, Func<PresentFacts, long> pick)
            => facts is { } f ? Of(pick(f)) : null;
    }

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
        // 用 DrivePresent 而非 RequestPresent：申请口径由账本统一（三条驱动的尝试都结一笔），
        // 心跳/首次可见另记 watchDrives（「本窗口驱动过几拍」），两者不同义、不共用计数器。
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
        // 窗口没了 ⇒ 未闭合的代次永远等不到上屏：显式收口为 Abandoned（禁止靠人眼对差额）。
        SurfaceFrameGenerationLedger.NoteAbandonedOpen(hook.WindowId, "window-detached");
        hook.Dispose();
        Hooks.Remove(form);

        // 工作键的生命期跟着窗口：由提交面统一清理 Surface 各阶段代次账，
        // 避免同 id 新窗口被旧代次判回退（INV-10）。
        ResolveComposeSubmitter()?.ForgetWindow(hook.WindowId);
        // 帧通道与发布方同实例：清理入口只有这一处（禁并行保留第二份 Forget）。
        Share.SurfaceVolume.SurfaceCompositionRoot.Ports.FrameChannel?.Forget(hook.WindowId);
    }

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
    internal static bool DrivePresent(Form? form, bool allowComposed = false)
    {
        if (form is null || form.IsDisposed || !form.IsHandleCreated) return false;
        if (!Hooks.TryGetValue(form, out var hook)) return false;
        // 默认：已生效的窗口由交付驱动；allowComposed 只给「composed 后恢复」用（合成图缺失/落后时补驱动）。
        if (!allowComposed && SurfaceRefreshHost.ComposedWindow(form)) return false;

        var client = form.ClientSize;
        if (client.Width <= 0 || client.Height <= 0) return false;

        // 只申请合成：像素产出在 Compose 车道，完成事件回到 UI 线程后再按新脏区失效。
        EnsureComposite(form, hook, client);
        return true;
    }

    /// <summary>
    /// 按本拍脏区失效窗体（**两条驱动共用**：增量脏矩形优先，整脏才整窗，均不含子控件）。
    /// <para>提到一处，避免「一条驱动补了脏区优化、另一条忘了」这类漂移。</para>
    /// </summary>
    private static void InvalidateForCompose(Form form, Hook hook)
    {
        if (hook.DirtyFull) form.Invalidate(invalidateChildren: false);
        else if (!hook.DirtyPx.IsEmpty) form.Invalidate(hook.DirtyPx, invalidateChildren: false);
    }

    private static void Present(Form form, PaintEventArgs e)
        => PresentTo(form, e.Graphics, form.ClientSize);

    /// <summary>
    /// 帧交付驱动的上屏（**UI 线程**；由 <see cref="SurfaceRefreshHost.Deliver"/> 经 BeginInvoke 调用）。
    /// <para>不依赖 WM_PAINT：合成与呈现模型迁移都在这里发生，随后把重绘分发给窗体露出区与已挂控件。
    /// 没有内容时页底色仍由 <see cref="PresentTo"/> 铺（唯一落笔体），绝不留下无人落笔的真空。</para>
    /// <para>与 <see cref="DrivePresent"/> 共用同一条「合成 → 失效」实现：两条驱动只差「同代复用要不要重绘」这一项
    /// 显式差异，不存在第二份失效/铺底逻辑。本入口**不再自增申请计数**：申请与结论在
    /// <see cref="EnsureComposite"/> 的单一出口同点结账（旧实现先记账后早退，申请可无结论）。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    internal static void RequestPresent(Form? form)
    {
        if (form is null || form.IsDisposed || !form.IsHandleCreated) return;
        if (!Hooks.TryGetValue(form, out var hook)) return;

        var client = form.ClientSize;
        if (client.Width <= 0 || client.Height <= 0)
        {
            // 交付确实申请了上屏，但没有可落笔的像素：显式的空交付出口（合成段之前的拒绝，不参与就绪判据）。
            hook.Record(PresentOutcome.EmptyNoClient);
            return;
        }

        EnsureComposite(form, hook, client);
        // 合成/失效已解耦：本入口只申请合成，完成事件在 UI 线程按**新**脏区失效并上屏。
        // 同代复用/缺帧不失效（屏幕上已有最后一张有效像素）。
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
        // 与上面的零尺寸提前返回一起，是仅有的两条不落笔出口：前者不面向屏幕（铺页底会污染采集背板），
        // 后者没有可落笔的像素。其余所有路径（含无 hook）都必须落笔——无 hook 时回退页底，不再静默留黑。
        if (SurfaceWindowBackdropSource.IsCapturing)
        {
            // 采集重入不是一次上屏申请（屏幕没有被要求改变）：记在采集跳过账（CaptureSkips），
            // 不进呈现账的任何阶段——把差异塞进 emptyPresents 会让「空交付」失去定义。
            if (Hooks.TryGetValue(form, out var capturing)) Interlocked.Increment(ref capturing.CaptureSkipsCount);
            return;
        }

        if (!Hooks.TryGetValue(form, out var hook))
        {
            // 账本缺席（本窗未接整窗合成）：内容归 legacy 自绘，这里仍须铺页面场承接，
            // 否则 AllPaintingInWmPaint 下留纯黑。呈现账在本窗口不可读，读方渲染 absent（不是 0）。
            PaintHostBackground(form, graphics, client);
            return;
        }
        // 呈现账的「交付」= 本拍产出可上屏合成图（PresentOutcomeSemantics），由 EnsureComposite 唯一出口结账；
        // 是否真的贴到屏幕是另一事实，只由 PaintedBlits 计数。两者不可混用。
        EnsureComposite(form, hook, client);
        // R2：缺帧（无快照/几何不一致/贴图暂不可用）先保留上一张**同尺寸**有效图；
        // 只有从未有过可用图时才铺页底。尺寸不符不算有效图（避免拉伸残影）。
        if (!HasUsableComposite(hook, client))
        {
            // 不可用分支必须有受控事实：否则「合成图存在但尺寸/状态不匹配」只能在日志上反推。
            ReportPresentFailedOnce(hook, "window", "composite-unusable");
            PaintHostBackground(form, graphics, client);
            return;
        }

        // 上屏：整窗一次贴图（窗体露出区的唯一落笔点；子控件区由各自拷贝合成图）。
        // 剪裁与失败分类只有一份（ISurfacePresenter）：这里只决定"贴整窗"。
        // 像素提供者唯一（B4）：贴图期间持有租约；出现第二个持有者 ⇒ fail-fast（禁两套模型各画一次）。
        using var lease = PresentLease.Acquire("window");
        PresentLease.NotePresentWindow();
        var presentStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!TryPresentComposed(graphics, hook, client, out var presentReason))
        {
            // R2：贴图失败不改铺页底——屏幕保留上一张有效像素（页底只在「从未有可用图」时落）。
            ReportPresentFailedOnce(hook, "window", presentReason);
        }
        else
        {
            var windowId = SurfaceAmbient.IdOf(form);
            var presentMs = (System.Diagnostics.Stopwatch.GetTimestamp() - presentStarted) * 1000d
                            / System.Diagnostics.Stopwatch.Frequency;
            SurfaceFrameStageAccount.RecordPresentWindow(windowId, presentMs, 4L * client.Width * client.Height);
            // 真实落笔成功：T_interval 只在**实际上屏**处推进（合成完成但未贴图不计入），
            // 与上面的上屏耗时样本同点；落笔计数仍走既有单一账 paintedBlits。
            hook.RecordWindowDelivered();
            Strategy.SurfaceHosting.SurfaceFrameHealth.RecordPaintedBlit();
        }
    }

    /// <summary>已发布合成图是否可用于本尺寸上屏（保留策略只认同尺寸，杜绝拉伸残影）。</summary>
    private static bool HasUsableComposite(Hook hook, Size client)
        => hook.Composite is { } composite
           && composite.Width == client.Width && composite.Height == client.Height;

    /// <summary>
    /// 一次上屏 = 纯已烘整窗图 + 当前有效叠加层（叠加层现压，不写回目标）。
    /// <para>叠加层失败只丢失玻璃高光，已烘基底仍是正确像素，因此不回退页面场。</para>
    /// </summary>
    private static bool TryPresentComposed(Graphics graphics, Hook hook, Size client, out string reason)
    {
        reason = "no-composite";
        if (!HasUsableComposite(hook, client)) return false;

        if (!SurfaceCompositePresenter.Instance.TryPresentWindow(
                graphics, hook.Composite!, client, out reason))
        {
            return false;
        }

        if (hook.EvalOverlay is { } overlay
            && overlay.Width == client.Width && overlay.Height == client.Height
            && !SurfaceCompositePresenter.Instance.TryPresentOverlay(graphics, overlay, client, out var overlayReason))
        {
            ReportPresentFailedOnce(hook, "overlay", overlayReason);
        }

        return true;
    }

    /// <summary>
    /// 无合成图时的窗口底：有环境页场（壁纸/渐变）就直接铺它，否则退回不透明页底色。
    /// <para>启动期与 legacy 呈现模型没有快照页场，若只铺页底色，壁纸永远不会出现在窗体背景上；
    /// 环境场景是页场的唯一像素源（同一缓存/同一光链），此处按窗体视口整窗铺一次即可。</para>
    /// </summary>
    private static void PaintHostBackground(Form form, Graphics graphics, Size client)
    {
        // 先铺不透明页底保证「绝不留黑」，有环境页场再整窗覆盖一次（场景不可用时仍是不透明底）。
        SurfaceWindowComposition.PaintPageBase(graphics, client, form.BackColor);
        if (SurfaceAmbient.Enabled) SurfaceAmbient.PaintHostSurface(form, graphics);
    }

    /// <summary>
    /// 取本窗口**当前代**整窗合成图（唯一读取面：叶子切片/诊断共用；不新增缓存、不复制）。
    /// <para>为什么必须带代次：切片是「上一拍几何」的位图，代次落后时贴上去就是残影
    /// （上一代卡面轮廓/按钮重影）。调用方须自行比较 <paramref name="generation"/> 与快照代次。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    /// <param name="composite">合成图（null ⇒ 未合成）。</param>
    /// <param name="generation">合成图对应的快照代次（-1 ⇒ 无）。</param>
    internal static bool TryGetComposite(Form? form, out Bitmap? composite, out long generation)
    {
        composite = null;
        generation = -1;
        if (form is null || form.IsDisposed) return false;
        if (!Hooks.TryGetValue(form, out var hook)) return false;
        composite = hook.Composite;
        generation = hook.CompositeGeneration;
        return composite is not null && composite.Width > 0 && composite.Height > 0;
    }

    /// <summary>
    /// 取某卡在**已发布合成图**里的矩形（窗体客户区像素；切片裁剪的唯一合法原点）。
    /// <para>为什么不能改用控件的当前屏幕矩形：控件可能在合成之后被布局移动，用当前矩形去旧图上裁
    /// 就会取到相邻区域（透明按钮的错位形态）。切片原点必须与合成时的几何同源。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    /// <param name="key">卡键（<see cref="SurfaceAmbient.IdOf"/>）。</param>
    /// <param name="cardPx">该卡在合成图里的矩形（未找到 ⇒ <see cref="Rectangle.Empty"/>）。</param>
    /// <returns>该键是否在已发布几何中。</returns>
    internal static bool TryGetPublishedCard(Form? form, string key, out Rectangle cardPx)
    {
        cardPx = Rectangle.Empty;
        if (form is null || form.IsDisposed || string.IsNullOrEmpty(key)) return false;
        if (!Hooks.TryGetValue(form, out var hook)) return false;
        return hook.PublishedCardsPx is { } map && map.TryGetValue(key, out cardPx);
    }

    /// <summary>已发布几何的「键 → 矩形」投影（与 <see cref="Hook.PublishedCardsPx"/> 同一事实）。</summary>
    private static Dictionary<string, Rectangle> BuildPublishedCards(IReadOnlyList<SurfaceComposedCard> cards)
    {
        var map = new Dictionary<string, Rectangle>(cards.Count, StringComparer.Ordinal);
        for (var i = 0; i < cards.Count; i++) map[cards[i].Key] = cards[i].CardPx;
        return map;
    }

    /// <summary>本拍面指纹（键 → 指纹；用于判定"同几何但像素变了"）。</summary>
    private static Dictionary<string, string> BuildFaceTokens(SurfaceFrameSnapshot snapshot)
    {
        var map = new Dictionary<string, string>(snapshot.Cards.Count, StringComparer.Ordinal);
        foreach (var pair in snapshot.Cards) map[pair.Key] = pair.Value.Fingerprint;
        return map;
    }

    /// <summary>本拍脏区结论（Full ⇒ 整窗；否则只重画/失效 <see cref="Rect"/>）。</summary>
    internal readonly record struct DirtyResult(bool Full, Rectangle Rect);

    /// <summary>
    /// 计算本拍脏区：几何变化（含移入/移出）∪ 面指纹变化 ∪ 相位卡（旧/新）∪ 页场换代（⇒ 整窗）。
    /// <para>判据必须保守：任一前提无法确认就返回 Full，宁可多画一整幅，不可漏画导致残影。</para>
    /// </summary>
    private static DirtyResult ComputeDirty(
        Hook hook, SurfaceFrameSnapshot snapshot, Dictionary<string, Rectangle> nextCards,
        string? hoverKey, string? pressKey)
    {
        if (hook.PublishedCardsPx is null || hook.PublishedFaceTokens is null)
            return new DirtyResult(true, Rectangle.Empty);

        // 页场换代/首次出现 ⇒ 整窗（其覆盖范围与所有玻璃卡的背板一起变）。
        // 页场位图每帧重建，用版本判等（引用比较恒不等会退化成每帧整窗）。
        if (hook.PublishedBackdropVersion != snapshot.BackdropVersion)
            return new DirtyResult(true, Rectangle.Empty);

        var rect = Rectangle.Empty;
        foreach (var pair in hook.PublishedCardsPx)
        {
            var stillThere = nextCards.TryGetValue(pair.Key, out var now);
            if (stillThere && now == pair.Value) continue;

            // 旧位置无条件进脏区：移动/移出的卡只取新快照里的新矩形时，旧轮廓不会被覆盖（残影）。
            rect = Rectangle.Union(rect, pair.Value);
            if (stillThere)
                rect = Rectangle.Union(rect, FaceRectPx(snapshot, pair.Key, now));
        }

        foreach (var pair in nextCards)
        {
            if (!hook.PublishedCardsPx.TryGetValue(pair.Key, out var before) || before != pair.Value)
                rect = Rectangle.Union(rect, FaceRectPx(snapshot, pair.Key, pair.Value));

            if (snapshot.Cards.TryGetValue(pair.Key, out var face)
                && hook.PublishedFaceTokens.TryGetValue(pair.Key, out var token)
                && !string.Equals(token, face.Fingerprint, StringComparison.Ordinal))
                rect = Rectangle.Union(rect, FaceRectPx(snapshot, pair.Key, pair.Value));
        }

        rect = UnionKey(rect, hook.PublishedHoverKey, nextCards, hook, snapshot);
        rect = UnionKey(rect, hook.PublishedPressKey, nextCards, hook, snapshot);
        rect = UnionKey(rect, hoverKey, nextCards, hook, snapshot);
        rect = UnionKey(rect, pressKey, nextCards, hook, snapshot);

        return new DirtyResult(false, rect);
    }

    private static Rectangle UnionKey(
        Rectangle rect, string? key, Dictionary<string, Rectangle> nextCards, Hook hook, SurfaceFrameSnapshot snapshot)
    {
        if (key is null) return rect;
        if (nextCards.TryGetValue(key, out var now))
            return Rectangle.Union(rect, FaceRectPx(snapshot, key, now));
        if (hook.PublishedCardsPx is { } old && old.TryGetValue(key, out var before))
            return Rectangle.Union(rect, before);
        return rect;
    }

    /// <summary>卡的像素外框（含 pad；键不在本拍 ⇒ 退回旧卡矩形）。</summary>
    private static Rectangle FaceRectPx(SurfaceFrameSnapshot snapshot, string key, Rectangle fallback)
    {
        if (!snapshot.Cards.TryGetValue(key, out var face)) return fallback;
        var scale = snapshot.Viewport.Scale > 0 ? snapshot.Viewport.Scale : 1f;
        var bounds = face.FaceBoundsDip;
        return new Rectangle(
            (int)Math.Floor(bounds.X * scale),
            (int)Math.Floor(bounds.Y * scale),
            Math.Max(1, (int)Math.Ceiling(bounds.Width * scale)),
            Math.Max(1, (int)Math.Ceiling(bounds.Height * scale)));
    }

    private static long _staleSliceRejects;
    private static long _geometryMismatches;

    // 几何不一致是「持续状态」不是「每拍结论」：限频窗口 + 累计计数即可判定是否仍在发生。
    private const int GeometryMismatchLogWindowMs = 5000;

    /// <summary>整窗合成在车道内的执行预算（超时只影响该拍的失败可见性，不阻塞 UI）。</summary>
    private const int ComposeExecutionBudgetMs = 30_000;

    /// <summary>切片代次守卫拒绝次数（落后一代 / 尺寸不符；B2 的可复算载体）。</summary>
    internal static long StaleSliceRejectCount => Interlocked.Read(ref _staleSliceRejects);

    /// <summary>
    /// 发布期几何不一致次数：快照采集的卡片几何 ≠ 合成时控件当前几何（位移不改内容代次，故不能靠代次发现）。
    /// <para>判据：同一张合成图在「另一套几何」下被落笔，切片按当前矩形裁剪就会取到相邻区域（本截图的错位形态）。</para>
    /// </summary>
    internal static long GeometryMismatchCount => Interlocked.Read(ref _geometryMismatches);

    /// <summary>记一次切片代次拒绝（叶子贴面/合成贴片共用同一本账）。</summary>
    internal static void NoteStaleSliceReject() => Interlocked.Increment(ref _staleSliceRejects);

    /// <summary>
    /// composed 路径下控件的**唯一落笔体**：把自己的客户区从整窗合成图里拷上来。
    /// <para>返回 false ⇒ 本拍不该由合成图承接（模型未接管 / 合成图缺失或停滞）：调用方必须回退 legacy 自绘。
    /// 停滞时顺带把事实回报状态机（<see cref="SurfaceRefreshHost.ObservePresent"/>），由它决定是否退回 legacy。</para>
    /// </summary>
    /// <param name="control">已挂控件。</param>
    /// <param name="graphics">控件绘制面。</param>
    /// <returns>是否已从合成图落笔。</returns>
    internal static bool TryPaintComposed(Control control, Graphics graphics, out string reason)
    {
        reason = string.Empty;
        if (control.IsDisposed) { reason = "control-disposed"; return false; }
        var form = control.FindForm();
        if (form is null || !Hooks.TryGetValue(form, out var hook)) { reason = "no-host"; return false; }
        if (!SurfaceRefreshHost.ComposedWindow(form)) { reason = "model-legacy"; return false; }

        var composite = hook.Composite;
        if (composite is null || composite.Width <= 0 || composite.Height <= 0) { reason = "composite-missing"; return false; }

        // R6 落像素契约：本卡缺面时，合成图在该区域只有页场，没有卡面像素。
        // 不能把「页场切片」冒充成本卡像素（那正是 R4 双拍 0 差异的来源）；
        // 返回 false 走既有单一路径自绘（SurfacePaintSession 的模拟面），
        // 只影响本拍本控件，不触发 ObservePresent(composed:false)（见 Attach 的回退原因白名单）。
        var cardKey = SurfaceAmbient.IdOf(control);
        if (SurfaceRefreshHost.LookupSnapshot(form).Snapshot is { } snapshotNow
            && snapshotNow.Cards.TryGetValue(cardKey, out var cardNow)
            && (cardNow.Glass || cardNow.Inherited))
        {
            var faceUnusable = cardNow.Face is null
                || (cardNow.Glass
                    && !SurfaceFaceVisibility.IsPresentable(cardNow, snapshotNow.PageField, snapshotNow.Viewport));

            if (faceUnusable)
            {
                // 像素来源唯一裁决：容器缺面仍贴切片（页场/父面），只有叶子回退自绘。
                var pixelSource = SurfacePixelSourceRules.Decide(
                    faceUnusable: true,
                    hasCoveringFace: HasCoveringFace(snapshotNow, cardNow),
                    isContainer: control.Controls.Count > 0);
                if (pixelSource == SurfacePixelSource.LeafSelfDraw)
                {
                    reason = cardNow.Inherited
                        ? "inherited-face-missing"
                        : cardNow.Face is null ? "composed-face-missing" : "blank-face";
                    return false;
                }

                // 容器/有覆盖祖先：继续贴本区域切片（reason 仅诊断，不改变来源）。
                Interlocked.Increment(ref hook.ContainerSliceCount);
                reason = "container-slice:"
                         + SurfacePixelSourceRules.Of(SurfacePixelSource.CompositeSlice);
            }
        }

        // 代次守卫（B2）：合成图必须与**当前快照代次**同代。落后一代的贴片就是残影（上一代卡面轮廓/按钮重影）；
        // 这里只判「同代/异代」这一条结构事实，不另立新鲜度时钟（是否退回模型仍由 ObservePresentCore 单点裁决）。
        var current = SurfaceRefreshHost.LookupSnapshot(form).Snapshot;
        if (current is not null && hook.CompositeGeneration != current.Generation)
        {
            // 当期性判据单源 = ClassifyCurrency：合成图代次**落后**于当前快照（Composite < Current）⇒ Aged，
            // 此时照常贴旧图——贴最后一张已知正确的整窗像素优于退回 legacy 自绘
            // （否则同一帧多个控件各失败一次就把模型打回 legacy）。
            // 只有非 Aged（合成图比快照更新/无效代次）才拒。
            if (SurfaceFrameSnapshot.ClassifyCurrency(
                    hook.CompositeGeneration, current.Generation, hasImage: true)
                != SurfaceFrameCurrency.Aged)
            {
                NoteStaleSliceReject();
                reason = "stale-generation:" + hook.CompositeGeneration + "->" + current.Generation;
                return false;
            }
        }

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
        catch (Exception ex)
        {
            reason = "coords-exception:" + ex.GetType().Name;
            return false;
        }

        var source = new Rectangle(origin, control.ClientSize);

        // 控件块贴图：剪裁（源裁到复合图、目标裁到客户区）与失败分类只在呈现端口一处。
        // 返回 false（越界/贴图异常）⇒ 调用方回退 legacy 自绘，与本方法修前的失败语义一致。
        var presentStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!SurfaceCompositePresenter.Instance.TryPresentRegion(
                graphics, composite, source, control.ClientRectangle, control.ClientSize, out reason))
        {
            return false;
        }

        var presentMs = (System.Diagnostics.Stopwatch.GetTimestamp() - presentStarted) * 1000d
                        / System.Diagnostics.Stopwatch.Frequency;
        // 叠加层与已烘面同源切片（控件区现压）：失败只丢高光，不让控件退回 legacy。
        if (hook.EvalOverlay is { } overlay
            && overlay.Width == composite.Width && overlay.Height == composite.Height)
        {
            SurfaceCompositePresenter.Instance.TryPresentRegion(
                graphics, overlay, source, control.ClientRectangle, control.ClientSize, out _);
        }

        var windowId = SurfaceAmbient.IdOf(form);
        SurfaceFrameStageAccount.RecordPresentRegion(
            windowId, presentMs,
            4L * control.ClientSize.Width * control.ClientSize.Height);

        // 区域呈现是本进程的实际 on-screen 路径：每个内容代只记一次整帧交付与 interval，
        // 不能每个控件都调 RecordDelivered（否则一帧会被记成几十帧），也不能把旧代重绘记成新帧。
        if (current is not null && hook.CompositeGeneration == current.Generation)
            hook.RecordWindowDelivered();

        Interlocked.Increment(ref hook.CardBlitsCount);
        Strategy.SurfaceHosting.SurfaceFrameHealth.RecordPaintedBlit();
        return true;
    }

    /// <summary>
    /// 继承卡是否有可复用的祖先面：任一非继承卡面已交付且几何覆盖本卡 ⇒ true。
    /// <para>用于区分「继承有效」与「继承链根面缺失」；后者必须回退本卡自绘模拟面，
    /// 否则合成图在缺口处只有页场，会与无卡页逐像素相同。</para>
    /// </summary>
    private static bool HasCoveringFace(SurfaceFrameSnapshot snapshot, SurfaceCardFace card)
    {
        foreach (var candidate in snapshot.Cards.Values)
        {
            if (ReferenceEquals(candidate, card)) continue;
            if (candidate.Inherited || candidate.Face is null) continue;
            if (candidate.Bounds.Contains(card.Bounds)) return true;
        }

        return false;
    }

    /// <summary>
    /// 保证本拍有一张可上屏的合成图（同一快照代次只合成一次）：合成 → 整屏求值 → 覆写。
    /// <para>没有快照/没有内容 ⇒ 回报 <see cref="SurfacePresentModelEvent.ComposeMissing"/> 并返回
    /// <see cref="CompositeOutcome.Missing"/>；屏幕像素由 <see cref="PresentTo"/> 决定（R2：保留上一张同尺寸有效图，
    /// 只有从未有过可用图时才铺页底）。</para>
    /// <para>返回值同时回答两个不同问题：<see cref="CompositeOutcome.Missing"/> 之外 = 有图可贴
    /// （PresentTo 据此选择贴图/铺页底）；<see cref="CompositeOutcome.Composed"/> = 本拍是否**新**合成
    /// （心跳驱动据此决定要不要重绘）。两者由本方法唯一产出，调用方不再用计数前后值旁证。</para>
    /// <para>账本：本方法的每条出口恰调用一次 <see cref="Hook.Record"/>（<see cref="PresentOutcome"/> 互斥穷尽），
    /// 因此「申请 = 合成 + 未合成」由这一个出口保证，不靠调用方自觉。</para>
    /// </summary>
    private static CompositeOutcome EnsureComposite(Form form, Hook hook, Size client)
    {
        // 上屏段入口账：每次进入都记（含下列无宿主/无快照/无内容早退），与「上屏终态」分列。
        // 这样「后台合成过、上屏段从未进入」与「进入了但没贴上屏」成为两种可区分的事实。
        Strategy.SurfaceHosting.SurfaceFrameHealth.RecordPresentationEntry();

        // 就绪计时起点 = **首次合成尝试**（含下方「无宿主/无快照」的早退：尝试过就算有机会）。
        // 不以挂载为起点：挂载后 UI 被长任务占住时管线没有任何机会，那段阻塞不能算成「申请未兑现」。
        SurfaceRefreshHost.MarkPresentAttempt(form);

        var lookup = SurfaceRefreshHost.LookupSnapshot(form);
        if (lookup.Kind == SurfaceRefreshHost.SurfaceSnapshotKind.NoHost)
        {
            ReportNoHostOnce(form, hook);
            hook.DirtyFull = true;
            hook.Record(PresentOutcome.EmptyNoHost);
            SurfaceRefreshHost.ObservePresent(form, composed: false);
            return CompositeOutcome.Missing;
        }

        var snapshot = lookup.Snapshot;
        if (snapshot is null)
        {
            hook.DirtyFull = true;
            hook.Record(PresentOutcome.EmptyNoSnapshot);
            SurfaceRefreshHost.ObservePresent(form, composed: false);
            return CompositeOutcome.Missing;
        }

        if (!snapshot.HasContent)
        {
            hook.DirtyFull = true;
            hook.Record(PresentOutcome.EmptyNoContent);
            SurfaceRefreshHost.ObservePresent(form, composed: false);
            return CompositeOutcome.Missing;
        }

        // 有内容可用 = 引擎已给出可上屏的帧：就绪预算从此刻起算（引擎预热期不计入呈现层超时）。
        SurfaceRefreshHost.MarkFrameReady(form);

        // 失败退避：同一失败键在退避窗口内不再发起合成；抑制本身进入账本（不静默）。
        if (!hook.ComposeBackoff.CanStart(Environment.TickCount64))
        {
            // 抑制计数由内核策略产出（唯一来源），本处只把它投影到窗口账字段。
            hook.ComposeBackoff.NoteSuppressed();
            hook.ComposeSuppressedRetries = hook.ComposeBackoff.SuppressedRetries;
            var heldOk = hook.Composite is { } held
                         && held.Width == client.Width && held.Height == client.Height;
            hook.Record(heldOk ? PresentOutcome.Reused : PresentOutcome.EmptyNoContent);
            return heldOk ? CompositeOutcome.Reused : CompositeOutcome.Missing;
        }

        // 交互相位在**呈现时刻**取实时指针（不是合成时刻的快照样本）：悬停/按下是呈现级状态，
        // 等新帧才更新会把「指到按钮」拖到下一帧甚至丢整拍。
        var livePointer = WinFormsPointerSource.Instance.Read();
        var pointer = livePointer.Inside ? livePointer : snapshot.Pointer;
        var hoverKeyNow = SurfacePointerHitState.HoverKeyOf(SurfacePointerHitState.AreasOf(snapshot), pointer);
        // 叶子（customShell）自己落状态墨（SurfaceLeafFace）：整窗合成不再对它叠墨，避免同一状态两层色。
        if (hoverKeyNow is not null && SkinDecorator.LeafOwnsStateInk(form, hoverKeyNow)) hoverKeyNow = null;
        var pressKeyNow = pointer.Down ? hoverKeyNow : null;

        // 顺序**只在这里**执行一次：载体只提供「键 → 几何」查表（SkinDecorator.ComposedCardsByKey），
        // 排序真源是快照的 OrderedKeys（Depth → 面积↓ → Key，由 Composer 唯一产出）。
        // 必须排在「同代复用」之前：否则同代内控件被布局移动时会被当作可复用，几何判据永远看不到（2026-11-30 归因 F）。
        var order = SurfacePresentOrder.Of(snapshot, SkinDecorator.ComposedCardsByKey(form));

        // 几何一致性判据（逐卡、同键集）：快照采集的 DIP 矩形是否仍是控件当前几何。位移不改内容代次，故必须独立比对。
        // 不一致 ⇒ 本拍不出像素（错位图不得照发）：控件按代次守卫回退自绘，下一张同几何快照再合成。
        var geometry = SurfaceGeometryCompare.Compare(snapshot, order.Cards);
        if (geometry.Mismatched > 0)
        {
            var total = Interlocked.Increment(ref _geometryMismatches);
            if (LogEmissionGate.ShouldEmit(
                    "surface.compose.geometry_mismatch|" + hook.WindowId, GeometryMismatchLogWindowMs))
            {
                FrontEndDriven.Diagnostics.FrontEndDrivenLog.Log("surface.compose.geometry_mismatch", new
                {
                    window = hook.WindowId,
                    frame = snapshot.Generation,
                    compared = geometry.Compared,
                    mismatched = geometry.Mismatched,
                    total,
                    cards = order.Cards.Count,
                    samples = DescribeGeometryMismatch(geometry.Samples),
                });
            }

            hook.DirtyFull = true;
            hook.Record(PresentOutcome.EmptyGeometryMismatch);
            SurfaceRefreshHost.ObservePresent(form, composed: false);
            return CompositeOutcome.Missing;
        }

        // 同代同尺寸复用：交付与 Paint 会各调一次，不得因此合成两遍。
        // 复用不是「空交付」（图已在），也不是「本拍合成」：它是账本里独立的一格（未合成·复用）。
        // 复用判据必须含交互相位：同代但 hover/press 变了仍然有新像素，早退会把反馈吞掉。
        if (hook.Composite is { } cached
            && hook.CompositeGeneration == snapshot.Generation
            && cached.Width == client.Width && cached.Height == client.Height
            && string.Equals(hook.PublishedHoverKey, hoverKeyNow, StringComparison.Ordinal)
            && string.Equals(hook.PublishedPressKey, pressKeyNow, StringComparison.Ordinal))
        {
            // 复用 = 有图可上屏（计入交付），但不是本拍新合成；由账本唯一写点同时推进两份账。
            hook.Record(PresentOutcome.Reused);
            // 代次关联账：该代次不会再有新像素上屏，登记为「被复用取代」。
            SurfaceFrameGenerationLedger.NoteSuperseded(snapshot.WindowId, snapshot.Generation);
            return CompositeOutcome.Reused;
        }

        var ink = hoverKeyNow is null && pressKeyNow is null
            ? SurfaceStateInk.None
            : new SurfaceStateInk(hoverKeyNow, pressKeyNow, VisualStateInk.HoverOverlay, VisualStateInk.PressOverlay);
        var request = new ComposeRequest
        {
            Snapshot = snapshot,
            Cards = order.Cards,
            Client = client,
            Ink = ink,
            HoverKey = hoverKeyNow,
            PressKey = pressKeyNow,
            PageBase = form.BackColor,
            Ordered = order.Ordered,
            Unordered = order.Unordered,
        };

        // 合成在车道内进行：同一拍的下一次询问（Paint/交付）不得再排第二张图。
        // 同一请求 ⇒ 视为复用（有图可上屏）；不同请求 ⇒ 只保留最新一张待合成。
        if (hook.ComposeInFlight)
        {
            if (!SameComposeRequest(hook.InFlightCompose, request))
                hook.PendingCompose = request;
            hook.Record(PresentOutcome.Reused);
            return hook.Composite is { } inflightImage
                   && inflightImage.Width == client.Width && inflightImage.Height == client.Height
                ? CompositeOutcome.Reused
                : CompositeOutcome.Missing;
        }

        // 成功合成 = 一次申请走到「合成」阶段：账本在这一出口结账（申请/合成/交付三视图同点推进）。
        hook.Record(PresentOutcome.Composed);
        StartCompose(form, hook, request);
        return CompositeOutcome.Composed;
    }

    private static bool SameComposeRequest(ComposeRequest? current, ComposeRequest next)
        => current is not null
           && current.Snapshot.Generation == next.Snapshot.Generation
           && current.Client == next.Client
           && current.Snapshot.BackdropVersion == next.Snapshot.BackdropVersion
           && string.Equals(current.HoverKey, next.HoverKey, StringComparison.Ordinal)
           && string.Equals(current.PressKey, next.PressKey, StringComparison.Ordinal);
    /// <summary>一次整窗合成请求（UI 线程构造；像素体在 Compose 车道执行）。</summary>
    internal sealed class ComposeRequest
    {
        internal SurfaceFrameSnapshot Snapshot = null!;
        internal List<SurfaceComposedCard> Cards = null!;
        internal Size Client;
        internal SurfaceStateInk Ink;
        internal string? HoverKey;
        internal string? PressKey;
        internal Color PageBase;
        internal int Ordered;
        internal int Unordered;
        internal DirtyResult Dirty;
        internal Bitmap? Target;

        /// <summary>
        /// 页场私有副本（UI 线程在投递车道前创建；归本请求所有）。跨线程合成只读它，
        /// 不读取 <see cref="SurfaceFrameSnapshot.PageField"/>，避免与 UI 采集共享同一 GDI+ 位图。
        /// </summary>
        internal Bitmap? PageField;

        /// <summary>输入快照租约：在飞期间阻止交付线程释放本请求仍在读取的帧位图。</summary>
        internal IDisposable? SnapshotLease;
    }

    /// <summary>
    /// 合成车道不可用时的处置档（声明面 = <c>WF_SURFACE_COMPOSE_LANE_POLICY</c>）：
    /// <c>inline</c>（默认，零回归：就地合成保证不出黑屏）｜<c>fail-fast</c>（只保留上一张有效图并显式报失败）。
    /// <para>两档都记 <see cref="Strategy.SurfaceHosting.SurfaceFrameHealth.RecordComposeLaneFallback"/>，
    /// 因此「回退是否发生」可复算；验收线 composeLaneFallbacks=0 由 fail-fast 档 + 车道可用性判据给出。</para>
    /// </summary>
    private const string ComposeLanePolicyVariable = "WF_SURFACE_COMPOSE_LANE_POLICY";

    private static bool ComposeLaneFailFast
        => string.Equals(
            Environment.GetEnvironmentVariable(ComposeLanePolicyVariable),
            "fail-fast",
            StringComparison.OrdinalIgnoreCase);

    /// <summary>启动一次整窗合成（目标缓冲与脏区在 UI 线程确定，像素在车道产出）。</summary>
    private static void StartCompose(Form form, Hook hook, ComposeRequest request)
    {
        // 尺寸变化必须整窗重画：新租目标的未初始化像素不得被局部合成留下透明缺口。
        var resized = hook.Composite is null || hook.Composite.Size != request.Client;
        var back = hook.ComposeBack;
        if (back is null || back.Size != request.Client)
        {
            back?.Dispose();
            back = SurfaceWindowComposition.Rent(request.Client);
        }

        hook.ComposeBack = null;
        hook.ComposeInFlight = true;
        hook.InFlightCompose = request;
        request.Target = back;
        request.SnapshotLease?.Dispose();
        request.SnapshotLease = request.Snapshot.AcquireLease();
        // 页场所有权跨线程隔离：在 UI 线程复制，车道只读本请求私有副本。
        request.PageField?.Dispose();
        request.PageField = request.Snapshot.ClonePageField();
        // GDI 所有权（B4）：上一张已发布图只供 UI 读，**不得**作为车道基底跨线程共享。
        // 局部合成的种子像素在 UI 线程一次性拷入目标，车道此后只触碰 target。
        if (!resized && hook.Composite is { } published && published.Size == request.Client)
        {
            using var seed = Graphics.FromImage(back);
            seed.CompositingMode = CompositingMode.SourceCopy;
            seed.DrawImageUnscaled(published, 0, 0);
        }

        request.Dirty = resized
            ? new DirtyResult(true, Rectangle.Empty)
            : ComputeDirty(hook, request.Snapshot, BuildPublishedCards(request.Cards), request.HoverKey, request.PressKey);

        var submitter = ResolveComposeSubmitter();
        if (submitter is null || !submitter.IsAvailable(ThreadLane.Compose))
        {
            var failFast = ComposeLaneFailFast;
            Strategy.SurfaceHosting.SurfaceFrameHealth.RecordComposeLaneFallback(failFast ? "fail-fast" : "inline");
            if (failFast)
            {
                // 单一落笔：UI 线程不再同步整窗合成。保留上一张有效图（R2），失败显式可见（非静默）。
                ReportPresentFailedOnce(hook, "compose-lane", "compose.lane-missing");
                try
                {
                    CompleteCompose(form, hook, request, success: false, error: "compose.lane-missing");
                }
                catch (Exception ex)
                {
                    ReportPresentFailedOnce(hook, "compose-lane", "complete:" + ex.GetType().Name);
                }

                return;
            }

            // 车道不可用：就地合成（能力回退，保证「车道坏了不出黑屏」）。策略档见 ComposeLanePolicyVariable。
            try
            {
                ExecuteComposeBody(request, CancellationToken.None);
                CompleteCompose(form, hook, request, success: true, error: null);
            }
            catch (Exception ex)
            {
                CompleteCompose(form, hook, request, success: false, error: ex.GetType().Name + ":" + ex.Message);
            }

            return;
        }

        _ = RunComposeOnLaneAsync(submitter, form, hook, request);
    }

    /// <summary>
    /// 合成体（只在 Compose 车道或容量回退路径执行）：按脏区把目标铺满。
    /// <para>基底像素已在 UI 线程拷入目标（见 <see cref="StartCompose"/>）；本方法不读已发布图，
    /// 因此不存在「UI 读同一张 Bitmap、车道同时 DrawImageUnscaled」的跨线程所有权冲突。</para>
    /// </summary>
    private static void ExecuteComposeBody(ComposeRequest request, CancellationToken token)
    {
        var target = request.Target ?? throw new InvalidOperationException("compose-target-missing");

        token.ThrowIfCancellationRequested();

        var partial = !request.Dirty.Full && !request.Dirty.Rect.IsEmpty;
        if (request.Dirty.Full || partial)
        {
            SurfaceWindowComposition.Compose(
                request.Snapshot, request.Cards, target, request.PageBase, request.Ink,
                partial ? request.Dirty.Rect : null, request.PageField);
        }
    }

    /// <summary>合成车道执行（唯一异步入口）：车道未执行时保留上一张图，由下一次驱动重试。</summary>
    private static async Task RunComposeOnLaneAsync(
        ISurfaceComposeSubmitter submitter, Form form, Hook hook, ComposeRequest request)
    {
        var executed = false;
        string? error = null;
        try
        {
            await submitter.SubmitPresentAsync(
                hook.WindowId,
                hook.WindowId,
                TimeSpan.FromMilliseconds(ComposeExecutionBudgetMs),
                token =>
                {
                    token.ThrowIfCancellationRequested();
                    ExecuteComposeBody(request, token);
                    executed = true;
                    return ValueTask.CompletedTask;
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            error = "cancelled";
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name + ":" + ex.Message;
        }

        PostComposeCompleted(form, hook, request, executed, error);
    }

    /// <summary>把合成完成事件封送回 UI 线程（换钉只在这里发生）。</summary>
    private static void PostComposeCompleted(
        Form form, Hook hook, ComposeRequest request, bool success, string? error)
    {
        try
        {
            form.BeginInvoke((Action)(() => CompleteCompose(form, hook, request, success, error)));
        }
        catch (ObjectDisposedException)
        {
            ReleaseComposeTarget(request);
        }
        catch (InvalidOperationException)
        {
            ReleaseComposeTarget(request);
        }
    }

    /// <summary>
    /// 合成完成（UI 线程）：发布新图 → 重投求值 → 失效 → 释放快照 → 迁移模型。
    /// <para>求值输入恒为**纯已烘面**（目标从未压过叠加层）；叠加层在每次上屏时现压，
    /// 因此旧 tile 不会残留在目标里。</para>
    /// </summary>
    private static void CompleteCompose(
        Form form, Hook hook, ComposeRequest request, bool success, string? error)
    {
        // 已完成/已被摘除的请求：只释放像素，不改账本。
        if (!ReferenceEquals(hook.InFlightCompose, request))
        {
            ReleaseComposeTarget(request);
            return;
        }

        hook.ComposeInFlight = false;
        hook.InFlightCompose = null;

        var mounted = !form.IsDisposed
                      && Hooks.TryGetValue(form, out var current)
                      && ReferenceEquals(current, hook);
        // 车道已结束：页场私有副本与快照租约的使命完成（失败/摘除分支由 ReleaseComposeTarget 释放）。
        var pageFieldCopy = request.PageField;
        request.PageField = null;
        pageFieldCopy?.Dispose();
        var snapshotLease = request.SnapshotLease;
        request.SnapshotLease = null;
        snapshotLease?.Dispose();
        var restart = mounted;
        if (!mounted || !success)
        {
            ReleaseComposeTarget(request);
            if (mounted && !success && error is not null)
            {
                ReportComposeFailedOnce(hook, error);
                // 失败键 = 窗口|阶段|错误类型；同键连续失败才升级退避（换键从 1s 重计）。
                hook.ComposeBackoff.NoteFailure(
                    hook.WindowId + "|present|" + FailureTypeOf(error),
                    Environment.TickCount64);
            }
        }
        else
        {
        hook.ComposeBackoff.NoteSuccess();
        var target = request.Target!;
        request.Target = null;
        var previous = hook.Composite;
        hook.Composite = target;
        hook.CompositeGeneration = request.Snapshot.Generation;
        hook.PublishedCardsPx = BuildPublishedCards(request.Cards);
        hook.PublishedFaceTokens = BuildFaceTokens(request.Snapshot);
        hook.PublishedHoverKey = request.HoverKey;
        hook.PublishedPressKey = request.PressKey;
        hook.PublishedBackdropVersion = request.Snapshot.BackdropVersion;
        hook.DirtyFull = request.Dirty.Full;
        hook.DirtyPx = request.Dirty.Rect;

        // 双缓冲：同尺寸的旧图成为下一拍的合成写入面（局部合成前会被整图拷贝覆盖）。
        if (previous is not null)
        {
            if (previous.Size == target.Size) hook.ComposeBack = previous;
            else previous.Dispose();
        }

        Interlocked.Add(ref hook.OrderedDrawsCount, request.Ordered);
        Interlocked.Add(ref hook.UnorderedDrawsCount, request.Unordered);

        // 求值输入 = 本拍纯已烘面（叠加层从不写进目标）。
        var evalTier = SurfaceCompositionRoot.Mode.ScreenEvalTier;
        if (evalTier != SurfaceEvalDepthTier.PageField)
            RequestScreenEval(form, hook, request.Client, request.Snapshot, target, evalTier);

        InvalidateForCompose(form, hook);
        SkinDecorator.InvalidateComposedWindow(form, hook.DirtyFull ? null : hook.DirtyPx);

        // 单帧单代：本拍所有像素只来自这一份快照（同一窗口不会半新半旧）。
        SurfaceFrameGenerationLedger.NoteDelivered(request.Snapshot.WindowId, request.Snapshot.Generation);
        SurfaceRefreshHost.RecordPaintedGeneration(form, request.Snapshot.Generation);
        SurfaceRefreshHost.ReleaseConsumed(form, request.Snapshot);

        // 证据面：只有「合成真的完成」才允许呈现模型迁移到 composed。
        SurfaceRefreshHost.ObservePresent(form, composed: true);
        }

        // 唯一重投入口（失败分支与成功分支共用；重投必须经退避策略端口）。
        if (restart) StartPendingCompose(form, hook);
    }

    /// <summary>合并期间到达的最新请求：按当前已发布像素重算脏区后再启动（不得沿用旧脏区）。</summary>
    private static void StartPendingCompose(Form form, Hook hook)
    {
        if (hook.ComposeInFlight) return;
        var pending = hook.PendingCompose;
        if (pending is null) return;

        // 退避期保留 pending（不得清空）：到期后的下一拍再启动；抑制已计入 ComposeSuppressedRetries。
        if (!hook.ComposeBackoff.CanStart(Environment.TickCount64)) return;

        hook.PendingCompose = null;

        if (form.IsDisposed || !form.IsHandleCreated) return;
        if (pending.Snapshot.Generation < hook.CompositeGeneration) return;

        // 与已发布图完全相同 ⇒ 不再重复合成。
        if (hook.CompositeGeneration == pending.Snapshot.Generation
            && hook.Composite is { } published && published.Size == pending.Client
            && string.Equals(hook.PublishedHoverKey, pending.HoverKey, StringComparison.Ordinal)
            && string.Equals(hook.PublishedPressKey, pending.PressKey, StringComparison.Ordinal))
        {
            return;
        }

        pending.PageBase = form.BackColor;
        StartCompose(form, hook, pending);
    }

    private static void ReleaseComposeTarget(ComposeRequest request)
    {
        var target = request.Target;
        request.Target = null;
        target?.Dispose();
        var pageField = request.PageField;
        request.PageField = null;
        pageField?.Dispose();
        var lease = request.SnapshotLease;
        request.SnapshotLease = null;
        lease?.Dispose();
    }

    private static void ReportComposeFailedOnce(Hook hook, string reason)
    {
        if (!LogEmissionGate.ShouldEmitOnce(hook.EmissionScope, "surface-compose-lane-failed")) return;
        JudgmentHub.Publish(JudgmentFact.Fail(
            "surface", "present-compose", "surface-compose-lane-failed",
            $"整窗合成车道执行失败：{reason}；保留上一张已知正确像素，下一次驱动重试"));
    }

    /// <summary>失败键的错误类型（去掉消息：同类型不同文本属同一失败键，避免退避被文本抖动重置）。</summary>
    private static string FailureTypeOf(string error)
    {
        var colon = error.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 ? error[..colon] : error;
    }

    /// <summary>
    /// 几何差集样本 → 单行文本（键@采集矩形->当前矩形；两侧均为窗体客户区 DIP）。
    /// <para>只放固定长度样本，不把全量键塞进一条日志；全量以 <c>mismatched</c> 计数承载。</para>
    /// </summary>
    private static string DescribeGeometryMismatch(IReadOnlyList<SurfaceGeometryCompare.CardMismatch> samples)
    {
        if (samples.Count == 0) return "-";
        var text = new System.Text.StringBuilder();
        for (var i = 0; i < samples.Count; i++)
        {
            if (text.Length > 0) text.Append("; ");
            var sample = samples[i];
            text.Append(sample.Key).Append('@')
                .Append(sample.CapturedDip.X).Append(',').Append(sample.CapturedDip.Y).Append(',')
                .Append(sample.CapturedDip.Width).Append(',').Append(sample.CapturedDip.Height)
                .Append("->")
                .Append(sample.LiveDip.X).Append(',').Append(sample.LiveDip.Y).Append(',')
                .Append(sample.LiveDip.Width).Append(',').Append(sample.LiveDip.Height);
        }

        return text.ToString();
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
        if (!LogEmissionGate.ShouldEmitOnce(hook.EmissionScope, "surface-present-no-host")) return;
        JudgmentHub.Publish(JudgmentFact.Fail(
            "surface", "present-host", "surface-present-no-host",
            "整窗上屏已挂载，但该窗口没有 SurfaceRefreshHost（未 EnsureFor 或已释放）：本窗口不会产出任何帧"));
    }

    /// <summary>
    /// 呈现端口贴图失败（每窗口一次）：失败码由 <see cref="ISurfacePresenter"/> 统一给出，
    /// 本方法只负责可见化，不再各调用点各写一个失败出口。
    /// </summary>
    private static void ReportPresentFailedOnce(Hook hook, string stage, string reason)
    {
        // once 键按阶段分账：窗口贴图与叠加层混合是两类失败，共用一键会让后一类永久静默。
        var code = "surface-present-failed:" + stage;
        if (!LogEmissionGate.ShouldEmitOnce(hook.EmissionScope, code)) return;
        JudgmentHub.Publish(JudgmentFact.Fail(
            "surface", "present-blit", code,
            $"上屏贴图失败（{stage}）：{reason}；像素保持上一张已知正确的结果"));
    }

    /// <summary>
    /// 整屏求值的**投递口**（UI 线程；只做便宜决策与输入拷贝，不做像素求值）。
    /// <para>线程归属（本线的结构判据）：
    /// **UI 线程**负责「要不要算、算什么代次、输入副本从哪来」；**求值车道**负责「算出叠加层像素」；
    /// 产物经 <see cref="ApplyScreenEvalProduct"/> 回到 UI 线程安装。三者之间只传
    /// <see cref="SurfaceEvalJob"/>（只读输入）与 <see cref="SurfaceEvalProduct"/>（一次性交付）两个对象。</para>
    /// <para>幂等键 =（内容代次, 档位, 客户区尺寸, 像素/DIP 比）：同键已投递/已交付就不再投递——
    /// 求值是 (体积表, 光参数, 页场, 网格) 的纯函数，重算不产新像素，只会把秒级开销搬回来。</para>
    /// <para>输入必须是**副本**：已烘整窗图会被同代复用覆盖，页场会随帧代次回收；
    /// 求值线程直接读它们就是快照释放后再用。</para>
    /// </summary>
    private static void RequestScreenEval(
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

        // 像素/DIP 只在这里取一次（唯一换算点 SurfaceLocMath）：它决定网格尺寸，所以也是幂等键的一部分。
        var scale = SurfaceLocMath.PixelsPerDip(form.DeviceDpi);
        if (hook.EvalRequestedGeneration == generation
            && hook.EvalRequestedTier == tier
            && hook.EvalRequestedViewport == client
            && hook.EvalRequestedScale.Equals(scale))
        {
            return;
        }

        // 走到这里 ⇒ 内容代次/档位/视口/像素比至少一项变了，上一代叠加层立即作废：
        // 把旧代玻璃像素压到新已烘面上就是「旧玻璃贴新卡」（错缝）。呈现顺序因此是
        // 「先贴已烘面，求值完成后覆写」——这正是审计要求的顺序。
        DropOverlay(hook);

        // 取表/参数本身可能因「代次在两次读取之间被推进」而抛（单发布者在刷新线程）：
        // 这里必须收成降级事实，绝不能让异常冒出 BeginInvoke（那会掀掉整帧上屏）。
        SurfaceVolumeTable? table;
        SurfaceEvalParameters parameters;
        try
        {
            table = source.TableOf(generation);
            parameters = source.ParametersOf(generation);
        }
        catch (Exception ex)
        {
            hook.EvalRequestedGeneration = generation;
            hook.EvalRequestedTier = tier;
            hook.EvalRequestedViewport = client;
            hook.EvalRequestedScale = scale;
            Interlocked.Increment(ref hook.EvalFailureCount);
            LogEvalFailed(hook.WindowId, generation, ex.GetType().Name + ":" + ex.Message);
            return;
        }

        // null = 本代**明确放弃**体积路径（不是空表）：直接走既有整窗合成，不得当 D=0 把卡面抹掉。
        if (table is null)
        {
            hook.EvalRequestedGeneration = generation;
            hook.EvalRequestedTier = tier;
            hook.EvalRequestedViewport = client;
            hook.EvalRequestedScale = scale;
            return;
        }

        // 像素视口取客户区实测（客户区是像素权威）；体积表只保存整数 DIP，由 DIP 反推像素会在
        // 分数缩放下产生 1px 往返误差（837 DIP×1.5=1255.5 ⇒ 1256 vs 客户区 1255）。
        // 因此一致性判据比**同一单位**：两侧都换算到 DIP 再严格相等；像素尺寸仍用实测值落笔。
        var clientWidthDip = SurfaceLocMath.PixelsToDipsRound(client.Width, form.DeviceDpi);
        var clientHeightDip = SurfaceLocMath.PixelsToDipsRound(client.Height, form.DeviceDpi);
        var grid = new SurfaceEvalTileGrid(table, scale, client.Width, client.Height);
        if (grid.ViewportWidthDip != clientWidthDip || grid.ViewportHeightDip != clientHeightDip)
        {
            ReportEvalBlocked(hook, "surface-eval-viewport-mismatch",
                $"体积表视口 {grid.ViewportWidthDip}×{grid.ViewportHeightDip} DIP 与客户区 {clientWidthDip}×{clientHeightDip} DIP（{client.Width}×{client.Height}px）不一致：求值未执行");
            hook.EvalRequestedGeneration = generation;
            hook.EvalRequestedTier = tier;
            hook.EvalRequestedViewport = client;
            hook.EvalRequestedScale = scale;
            return;
        }

        var compositor = ports.Compositor;
        if (tier != SurfaceEvalDepthTier.BakedFaces && compositor is null)
        {
            // Configure 期已强校验；此处只兜「端口被换掉」的装配漂移。
            ReportEvalBlocked(hook, "surface-eval-no-compositor",
                "组合根档位为 D≥2，但没有注入求值端口（ISurfaceVolumeCompositor）：求值未执行");
            return;
        }

        SurfaceEvalJob job;
        try
        {
            var needsComposite = tier != SurfaceEvalDepthTier.BakedFaces;

            // 输入副本：所有权在本行之后转交作业（车道结束时由提交方释放）。
            var bakedCopy = needsComposite ? new Bitmap(baked) : null;
            Bitmap? pageFieldCopy = null;
            PageFieldEvalBackdrop? backdrop = null;
            try
            {
                if (needsComposite && snapshot.ClonePageField() is { } pageFieldCopyReady)
                {
                    pageFieldCopy = pageFieldCopyReady;
                    backdrop = new PageFieldEvalBackdrop(pageFieldCopy, form.BackColor, scale);
                }

                // 保护集与体积表必须**同一次代次**：用本次读到的同一个 generation，绝不重读 FrameSource.Generation。
                // 发布方只在该代次调用期借用 span，所以这里必须复制成独立数组再跨线程。
                job = new SurfaceEvalJob(
                    hook.WindowId,
                    generation,
                    tier,
                    table,
                    in parameters,
                    in grid,
                    bakedCopy,
                    pageFieldCopy,
                    backdrop,
                    needsComposite ? compositor : null,
                    source.ProtectedRegionsOf(generation).ToArray());
            }
            catch
            {
                backdrop?.Dispose();
                pageFieldCopy?.Dispose();
                bakedCopy?.Dispose();
                throw;
            }
        }
        catch (Exception ex)
        {
            hook.EvalRequestedGeneration = generation;
            hook.EvalRequestedTier = tier;
            hook.EvalRequestedViewport = client;
            hook.EvalRequestedScale = scale;
            Interlocked.Increment(ref hook.EvalFailureCount);
            LogEvalFailed(hook.WindowId, generation, ex.GetType().Name + ":" + ex.Message);
            return;
        }

        hook.EvalRequestedGeneration = generation;
        hook.EvalRequestedTier = tier;
        hook.EvalRequestedViewport = client;
        hook.EvalRequestedScale = scale;
        SubmitEval(form, hook, job);
    }

    /// <summary>
    /// 把作业交给求值车道（**唯一投递点**）；没有可用车道 ⇒ 本代不求值（不退回 UI 线程）。
    /// <para>为什么没有 UI 执行出口：整屏求值是秒级同步工作，一旦允许「没车道就地算」，
    /// 「谁在哪个线程产出」就失去唯一答案，而旧实现 10s 阻塞正是这条出口造成的。
    /// 因此求值只有一个线程归属（<see cref="ThreadLane.Background"/>）；车道缺失时保留已烘面 + 可见事实。</para>
    /// </summary>
    private static void SubmitEval(Form form, Hook hook, SurfaceEvalJob job)
    {
        var submitter = ResolveComposeSubmitter();
        if (submitter is null || !submitter.IsAvailable(ThreadLane.Background))
        {
            job.Dispose();
            ReportEvalLaneUnavailableOnce(hook);
            return;
        }

        _ = RunEvalOnLaneAsync(submitter, form, hook, job);
    }

    /// <summary>
    /// 车道侧：执行生产体并把产物封送回 UI 线程（**唯一封送点** = <see cref="Control.BeginInvoke"/>）。
    /// <para>票据刻意**不声明执行截止**（<see cref="WorkTicket.ExecutionDeadline"/> = null）：
    /// 带截止就意味着超界结果被取消/丢弃，而求值的结构要求相反——超过任何预算的产出**仍必须交付**，
    /// 超界只体现为 <see cref="SurfaceEvalProduct.ElapsedMs"/> 这条事实。因此本票声明的成本档是
    /// <see cref="WorkCost.MustDeliver"/>（准入表里的正式档位：禁止声明执行预算，车道不为它建定时器），
    /// 不再借用 Low 的「便宜短活」语义。生产体是同步体，车道不为其做超时等待，也就不会出现「算完了却被判超时丢掉」。</para>
    /// <para>不设新鲜度丢弃（<see cref="WorkTicket.FreshnessDeadline"/> = null）：过代产物由消费侧按内容代次判定，
    /// 判定点只有一处（<see cref="ApplyScreenEvalProduct"/>）。<see cref="WorkTicket.AllowDrop"/> 只为满足
    /// 「带合并键必须可丢」的准入规则——队列满时它确实可能被挤掉，所以未执行必须收成可见事实。</para>
    /// <para>不抛到消息泵：车道拒绝/取代/停止都要收成可见事实（见 <see cref="AbandonScreenEval"/>）。</para>
    /// </summary>
    private static async Task RunEvalOnLaneAsync(
        ISurfaceComposeSubmitter submitter, Form form, Hook hook, SurfaceEvalJob job)
    {
        SurfaceEvalProduct? produced = null;
        WorkResult result;
        try
        {
            result = await submitter.SubmitEvalAsync(
                job.WindowId,
                job.WindowId,
                _ =>
                {
                    produced = SurfaceEvalProducer.Produce(job);
                    return ValueTask.CompletedTask;
                }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            job.Dispose();
            PostEvalAbandoned(form, hook, job.ContentGeneration, "lane-fault:" + ex.GetType().Name);
            return;
        }

        job.Dispose();

        if (produced is null)
        {
            // 未执行（被取代/被丢弃/被拒绝/车道停止）⇒ 本代没有答案，必须让下一次驱动可重投。
            PostEvalAbandoned(form, hook, job.ContentGeneration, result.Outcome.ToString());
            return;
        }

        PostEvalProduct(form, hook, produced);
    }

    /// <summary>把产物封送回 UI 线程安装（句柄已毁 ⇒ 产物就地释放，不泄漏、不贴到别的窗口）。</summary>
    private static void PostEvalProduct(Form form, Hook hook, SurfaceEvalProduct product)
    {
        try
        {
            form.BeginInvoke((Action)(() => ApplyScreenEvalProduct(form, hook, product)));
        }
        catch (ObjectDisposedException)
        {
            product.Dispose();
        }
        catch (InvalidOperationException)
        {
            product.Dispose();
        }
    }

    /// <summary>把「票未执行」封送回 UI 线程处理（请求标记是 UI 线程的字段，不能从车道线程写）。</summary>
    private static void PostEvalAbandoned(Form form, Hook hook, long generation, string reason)
    {
        try
        {
            form.BeginInvoke((Action)(() => AbandonScreenEval(hook, generation, reason)));
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
            // 窗口已销毁：没有账本可复位，事实随窗口消失。
        }
    }

    /// <summary>
    /// 票未执行的收口（UI 线程）：复位幂等键、强制一次重合成（重合成会把纯已烘面重新交给投递口），
    /// 并落一条**每窗口一次**的判据事实。
    /// <para>不复位就等于「本代永远不再求值」——这正是静默放弃，必须显式可见。</para>
    /// <para>为什么要把 <see cref="Hook.CompositeGeneration"/> 打回 -1：混合是**唯一**写进目标位图的动作，
    /// 一旦要作废旧叠加层，目标里已经存在的旧玻璃像素只能靠重新合成清掉（复用分支不会再合成）。
    /// 这与「叠加层只在纯已烘面上混合」是同一条不变量。</para>
    /// </summary>
    private static void AbandonScreenEval(Hook hook, long generation, string reason)
    {
        if (hook.EvalRequestedGeneration == generation) hook.EvalRequestedGeneration = -1;

        if (!hook.Form.IsDisposed)
        {
            hook.CompositeGeneration = -1;
            hook.Form.Invalidate(invalidateChildren: false);
        }

        if (!LogEmissionGate.ShouldEmitOnce(hook.EmissionScope, "surface-eval-lane-abandoned")) return;
        JudgmentHub.Publish(JudgmentFact.Fail(
            "surface", "present-eval", "surface-eval-lane-abandoned",
            $"整屏求值票未执行（{reason}）：本代 generation={generation} 没有产出，保留已烘面并强制一次重合成后重投"));
    }

    /// <summary>
    /// **消费口**（UI 线程；唯一安装点）：校验归属 → 判过期 → 安装叠加层 → 压到当前已烘面 → 失效整窗。
    /// <para>归属校验：窗口已摘除或账本已换 ⇒ 产物无处可去，释放掉（绝不贴到别的窗口）。
    /// 过代校验：产物的内容代次必须仍是本窗口当前请求代次，否则旧玻璃压新帧会出现错缝。</para>
    /// </summary>
    private static void ApplyScreenEvalProduct(Form form, Hook hook, SurfaceEvalProduct product)
    {
        if (form.IsDisposed || !Hooks.TryGetValue(form, out var current) || !ReferenceEquals(current, hook))
        {
            product.Dispose();
            return;
        }

        if (product.BlockedCode is { } blockedCode)
        {
            var detail = product.BlockedDetail ?? string.Empty;
            product.Dispose();
            ReportEvalBlocked(hook, blockedCode, detail);
            return;
        }

        // 档位在飞期间被改掉（运行期配置变更）：产物按旧档位解释已是错的，释放掉，让下一次合成按新档位重投。
        if (product.Tier != SurfaceCompositionRoot.Mode.ScreenEvalTier)
        {
            product.Dispose();
            return;
        }

        if (product.FailureDetail is { } failure)
        {
            product.Dispose();
            DropOverlay(hook);
            Interlocked.Increment(ref hook.EvalFailureCount);
            LogEvalFailed(hook.WindowId, product.ContentGeneration, failure);
            return;
        }

        var overlay = product.TakeOverlay();
        if (overlay is null)
        {
            product.Dispose();
            return;
        }

        if (hook.EvalRequestedGeneration != product.ContentGeneration)
        {
            // 过代产物：像素有效但已不属于当前代次，消费侧显式释放（不贴）。
            product.Dispose();
            return;
        }

        // 所有权转交：叠加层归本窗口账本，product 不再持有它。
        hook.EvalOverlay?.Dispose();
        hook.EvalOverlay = overlay;
        product.Dispose();

        Interlocked.Increment(ref hook.EvalRunCount);
        Interlocked.Add(ref hook.EvalComposedTileCount, product.Ledger.ComposedTiles);

        if (!product.HasPageField)
        {
            ReportEvalDegraded(hook, product.ContentGeneration, "backdrop-uniform",
                "本拍页场缺失：背景退到页底纯色（确定性降级），求值照常执行，玻璃仍由虚拟矩阵产出");
        }

        // 叠加层不再写进整窗目标：上屏时现压（见 TryPresentComposed），
        // 目标图始终是纯已烘面，旧 tile 不会残留在下一次合成的基底里。
        form.Invalidate(invalidateChildren: false);
        SkinDecorator.InvalidateComposedWindow(form);

        if (SurfaceRefreshHost.FrameProfileEnabled)
        {
            FrontEndDriven.Diagnostics.FrontEndDrivenLog.Log("surface.frame.screen_eval", new
            {
                window = product.WindowId,
                generation = product.ContentGeneration,
                tier = product.Tier.ToString().ToLowerInvariant(),
                tiles = product.Ledger.TileCount,
                composed = product.Ledger.ComposedTiles,
                kept = product.Ledger.KeptComposedTiles,
                skipped = product.Ledger.SkippedTiles,
                protectedTiles = product.Ledger.ProtectedTiles,
                backdrop = product.HasPageField ? "page-field" : "page-base",
                seamLevel = product.Ledger.Seam.MaxLevel,
                elapsedMs = product.ElapsedMs,
            });
        }
    }

    private static void LogEvalFailed(string windowId, long generation, string detail)
    {
        FrontEndDriven.Diagnostics.FrontEndDrivenLog.Log("surface.eval.degraded", new
        {
            window = windowId,
            generation,
            reason = "eval-failed",
            detail,
            kept = "baked",
        });
    }

    /// <summary>丢弃求值叠加层（回到纯已烘面像素）。幂等键由调用方决定是否复位，本方法只处置像素。</summary>
    private static void DropOverlay(Hook hook)
    {
        hook.EvalOverlay?.Dispose();
        hook.EvalOverlay = null;
    }

    /// <summary>「求值车道不可用」事实（每窗口一次）：本代不求值，像素停在已烘面，不得静默。</summary>
    private static void ReportEvalLaneUnavailableOnce(Hook hook)
    {
        if (!LogEmissionGate.ShouldEmitOnce(hook.EmissionScope, "surface-eval-lane-unavailable")) return;
        JudgmentHub.Publish(JudgmentFact.Fail(
            "surface", "present-eval", "surface-eval-lane-unavailable",
            "线程编排运行时缺失/已释放/退化为内联：整屏求值没有可用的后台车道，本代不求值（像素保持已烘面）"));
    }

    /// <summary>求值接线事实（每窗口一次；失败事实必须可见，不得压平成「没有体积」）。</summary>
    /// <param name="hook">该窗口挂载状态。</param>
    /// <param name="code">事实码。</param>
    /// <param name="message">事实说明。</param>
    private static void ReportEvalBlocked(Hook hook, string code, string message)
    {
        // 口径与原单标志一致：同一窗口只放出第一条接线事实（不同 code 也不重复刷），故键取固定事实码。
        if (!LogEmissionGate.ShouldEmitOnce(hook.EmissionScope, "surface-eval-blocked")) return;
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

    /// <summary>每窗口挂载状态与合成/求值缓存（**只由 UI 线程读写**；跨线程只经作业/产物交接）。</summary>
    private sealed class Hook : IDisposable
    {
        internal Form Form { get; }

        /// <summary>窗口标识（挂载时解析一次；后台线程只读这段字符串，绝不触碰控件）。</summary>
        internal string WindowId { get; }

        internal Hook(Form form)
        {
            Form = form;
            WindowId = SurfaceAmbient.IdOf(form);
        }

        internal PaintEventHandler? Handler { get; set; }

        /// <summary>窗体首次可见的处理器（摘除时解绑；这是与交付并行的第二个上屏请求点）。</summary>
        internal EventHandler? ShownHandler { get; set; }

        /// <summary>窗体销毁的处理器（摘除时解绑；匿名 lambda 摘不掉，重复挂载即重复订阅）。</summary>
        internal EventHandler? DisposedHandler { get; set; }

        /// <summary>本窗口**专属**的整窗合成图（所有权在本账本；尺寸变化或摘除时随 <see cref="SurfaceWindowComposition.Return"/> 释放）。</summary>
        internal Bitmap? Composite { get; set; }

        /// <summary><see cref="Composite"/> 对应的快照代次。</summary>
        internal long CompositeGeneration { get; set; } = -1;

        /// <summary>已写入阶段交付账的合成代次；-2 = 尚未记账。仅 UI 线程访问。</summary>
        internal long DeliveredAccountGeneration { get; set; } = -2;

        /// <summary>
        /// 与 <see cref="Composite"/> 同源发布的「卡键 → 矩形（窗体客户区像素）」。
        /// <para>切片裁剪的唯一原点：控件当前矩形可能已被布局移动，任一「按当前矩形裁旧图」都会取到相邻区域。</para>
        /// </summary>
        internal Dictionary<string, Rectangle>? PublishedCardsPx { get; set; }

        /// <summary>与合成图同拍的面指纹（判定"同几何但像素变了"的唯一依据）。</summary>
        internal Dictionary<string, string>? PublishedFaceTokens { get; set; }

        /// <summary>与合成图同拍的悬停卡 / 按下卡（脏区必须包含旧、新两张）。</summary>
        internal string? PublishedHoverKey { get; set; }

        internal string? PublishedPressKey { get; set; }

        /// <summary>与合成图同拍的页场版本（变化 ⇒ 整窗重画；-1 = 无页场）。</summary>
        internal long PublishedBackdropVersion { get; set; } = -1;

        /// <summary>本拍脏区（像素）：Full ⇒ 整窗；否则只重画/失效该矩形。</summary>
        internal Rectangle DirtyPx { get; set; } = Rectangle.Empty;

        /// <summary>本拍是否整窗脏（首次合成/尺寸变化/页场换代/无历史几何）。</summary>
        internal bool DirtyFull { get; set; } = true;

        /// <summary>下一张整窗合成的写入面（双缓冲）：UI 线程换钉，像素由车道写入。</summary>
        internal Bitmap? ComposeBack { get; set; }

        /// <summary>整窗合成是否在车道内进行（UI 线程读写；完成事件回到 UI 后换钉）。</summary>
        internal bool ComposeInFlight { get; set; }

        /// <summary>在途合成请求（完成时按引用判定是否仍属于本窗口）。</summary>
        internal ComposeRequest? InFlightCompose { get; set; }

        /// <summary>合成期间到达的最新请求（只留一张；启动前按当前已发布像素重算脏区）。</summary>
        internal ComposeRequest? PendingCompose { get; set; }

        // —— 本窗口的呈现账（唯一写入者 = 本窗口上屏段；不再用进程静态计数冒充窗口事实）——
        // 账本 = 不可变快照，写入 = 整本替换：读方只会看到「同一时点」的整本账（申请/合成/交付同时推进）。
        private PresentLedger _ledger = PresentLedger.Zero;

        // 其余出口自己的计数（不属于「申请/合成/交付」三视图，不参与恒等式）。
        internal long CaptureSkipsCount;
        internal long OrderedDrawsCount;
        internal long UnorderedDrawsCount;
        internal long CardBlitsCount;
        internal long EvalRunCount;
        internal long EvalComposedTileCount;
        internal long EvalFailureCount;
        internal long ContainerSliceCount;
        internal long ComposeSuppressedRetries;

        /// <summary>整窗上屏合成的失败退避（UI 线程独占写；跨线程只读抑制计数）。</summary>
        internal SurfaceComposeBackoff ComposeBackoff;

        /// <summary>本窗口账本当前快照（跨线程读；写者唯一 = UI 线程，故整本替换即保证同一时点）。</summary>
        internal PresentLedger Ledger => Volatile.Read(ref _ledger);

        /// <summary>
        /// 结账（**唯一写点**）：一次上屏尝试恰调用一次，申请/合成/交付三视图同时推进。
        /// <para>写者唯一（UI 线程），读-改-写无竞争；<see cref="Volatile.Write{T}(ref T, T)"/> 只负责让
        /// 刷新线程/心跳读到完整快照，而不是半拍组合。</para>
        /// </summary>
        /// <param name="outcome">本次尝试的终态（互斥穷尽）。</param>
        internal void Record(PresentOutcome outcome)
        {
            // 交付账唯一出口：窗口账与进程账在同一写点推进；出口处不得再各记一次（审计 X2/D2）。
            Volatile.Write(ref _ledger, _ledger.Record(outcome, Environment.TickCount64));
            Strategy.SurfaceHosting.SurfaceFrameHealth.RecordPresent(outcome);
        }

        /// <summary>整窗/区域共用的阶段交付账：同一有效合成代只记一次，避免两条呈现路径同代双计。</summary>
        internal void RecordWindowDelivered()
        {
            if (CompositeGeneration < 0 || DeliveredAccountGeneration == CompositeGeneration) return;
            DeliveredAccountGeneration = CompositeGeneration;
            SurfaceFrameStageAccount.RecordDelivered(WindowId);
        }

        /// <summary>
        /// 本窗口呈现账的只读快照：账本一次读齐（同一时点），其余计数逐字段各读一次。
        /// 绝不混入别的窗口，也不拼「本拍 vs 上一拍」。
        /// </summary>
        internal PresentFacts Facts => new(
            Volatile.Read(ref _ledger),
            Interlocked.Read(ref CaptureSkipsCount),
            Interlocked.Read(ref OrderedDrawsCount),
            Interlocked.Read(ref UnorderedDrawsCount),
            Interlocked.Read(ref CardBlitsCount),
            Interlocked.Read(ref EvalRunCount),
            Interlocked.Read(ref EvalComposedTileCount),
            Interlocked.Read(ref EvalFailureCount),
            Interlocked.Read(ref ComposeSuppressedRetries));

        /// <summary>
        /// 本挂载实例的发射作用域（「每窗口一次」事实的唯一一次性状态寄存在发射闸里；
        /// 一挂载一作用域，摘除即回收 ⇒ 重新挂载可再报一次，与旧布尔标志「新实例即新标志」等价）。
        /// </summary>
        internal string EmissionScope { get; } = "present-host|" + Interlocked.Increment(ref _scopeSequence);

        private static long _scopeSequence;

        /// <summary>求值降级事实对应的代次（同代只落一条）。</summary>
        internal long EvalDegradedGeneration { get; set; } = -1;

        // —— 求值幂等键（UI 线程独占写；同键不重投：求值是内容代次的纯函数）——
        /// <summary>已投递/已交付的体积**内容代次**（-1 = 从未投递）。</summary>
        internal long EvalRequestedGeneration { get; set; } = -1;

        /// <summary>该代次投递时的档位（档位翻转必须重投，否则永不求值）。</summary>
        internal SurfaceEvalDepthTier EvalRequestedTier { get; set; } = SurfaceEvalDepthTier.PageField;

        /// <summary>该代次投递时的客户区尺寸（视口变化必须重投）。</summary>
        internal Size EvalRequestedViewport { get; set; }

        /// <summary>该代次投递时的像素/DIP 比（DPI 变化但客户区像素不变时也必须重投）。</summary>
        internal float EvalRequestedScale { get; set; }

        /// <summary>求值叠加层（透明底；只有 D≥2 覆写的 tile 有像素）。所有权在本账本。</summary>
        internal Bitmap? EvalOverlay { get; set; }

        public void Dispose()
        {
            LogEmissionGate.ReleaseScope(EmissionScope);
            EvalOverlay?.Dispose();
            EvalOverlay = null;
            ComposeBack?.Dispose();
            ComposeBack = null;
            // 在途像素归合成任务所有（完成事件会看到本 Hook 已摘除并释放）；这里只断开引用。
            InFlightCompose = null;
            PendingCompose = null;
            ComposeInFlight = false;
            SurfaceWindowComposition.Return(Composite);
            Composite = null;
            PublishedCardsPx = null;
            PublishedFaceTokens = null;
            PublishedBackdropVersion = -1;
            DirtyFull = true;
            DirtyPx = Rectangle.Empty;
        }
    }
}
