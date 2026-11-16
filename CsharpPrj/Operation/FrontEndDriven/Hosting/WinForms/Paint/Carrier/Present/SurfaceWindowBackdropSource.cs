#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;
using FrontEndDriven.WinForms.Paint.Carrier.Skin;
using MathematicalAlgorithms.Surface;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Hosting;
using SurfacePaint.Contracts;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Carrier.Present;

/// <summary>
/// 窗口级背板采集（**唯一 producer**）：每窗口 ≤1 次/<see cref="CaptureIntervalMs"/>，
/// 产出 <see cref="SurfaceTextureFrame"/>（ParentSnapshot）。
/// <para>
/// <b>采样内容</b> = 页背景 + **非玻璃控件的内容层**（文字/色块），玻璃卡自身的像素被排除。
/// 为什么必须含内容：对平坦渐变做 blur/refract/dispersion 的结果仍是平坦——参考图的玻璃感来自背后压着内容，
/// 只采「不含子控件的纯窗口背景」会让三个效应全部退化为恒等变换。
/// </para>
/// <para>
/// <b>成功判据（唯一处）</b>：<see cref="SurfaceBackdropCodes.IsSuccess"/> —— 必须有**可核对的像素事实**：
/// 整窗跨步采样两次（页底铺完 / 子控件画完），只有 <c>differing &gt; 0</c> 才算内容层成立。
/// 「控件都尝试过」不算成立（尝试数 ≠ 产出数）；零像素差分一律 <see cref="SurfaceCaptureReason.ContentFlat"/>。
/// </para>
/// <para>
/// <b>切片采集（不阻塞消息泵）</b>：<c>WM_PRINT</c> 只能在其所属 UI 线程执行，因此不能搬线程；
/// 改为把一次整窗采集拆成「pass + 单片 ≤<see cref="SliceControlBudget"/> 控件 / ≤<see cref="SliceBudgetMs"/>ms」，
/// 片与片之间用 <see cref="Control.BeginInvoke(Delegate)"/> 交还消息泵。时间语义因此确定：
/// <list type="bullet">
/// <item><c>window-content-in-progress</c>：本拍拿到的是进行中的 pass（旧帧或显式占位），不是本拍新采；</item>
/// <item><c>window-content-pass-invalidated</c> / <c>-pass-expired</c>：pass 作废，下一拍重采；</item>
/// <item>宿主侧封送超时从此只意味着「UI 线程根本没进入采集」，不再与「采集很慢」混淆。</item>
/// </list>
/// </para>
/// <para>
/// <b>前景遮挡</b>：按绘制序扁平化控件时，凡与**已经落笔**的玻璃面矩形相交、且不在该玻璃面内部的控件，
/// 都是压在卡片上方的前景，整棵子树不入背板（<c>occluded</c> 计数）——它们会由合成层画在卡片之上，
/// 采进背板就是穿过卡片看到背面内容。
/// </para>
/// <para>
/// <b>生命周期</b>：<see cref="SurfaceTextureFrame.Content"/> 是**源持有的借用位图**（发布后不再写入）。
/// 源替换帧时把它放进「退休队列」保留 <see cref="RetiredRetention"/> 代再释放，
/// 避免后台合成线程读到已释放位图。
/// </para>
/// </summary>
internal static class SurfaceWindowBackdropSource
{
    /// <summary>采集间隔（毫秒；单源 = <see cref="Share.SurfacePaint.Hosting.SurfacePaintSession.BackdropRefreshMs"/>）。</summary>
    internal const int CaptureIntervalMs = Share.SurfacePaint.Hosting.SurfacePaintSession.BackdropRefreshMs;

    /// <summary>退休帧保留代数：当前帧之外再多留 2 代（最坏 3 张整窗位图 ≈ 42 MiB @2560×1440）。</summary>
    private const int RetiredRetention = 2;

    /// <summary>单片最多落笔的控件数（上界；真实耗时还受 <see cref="SliceBudgetMs"/> 约束）。</summary>
    private const int SliceControlBudget = 8;

    /// <summary>单片墙钟预算（ms）：只在两个控件之间检查，单片最坏 = 一个控件的 WM_PRINT 时长。</summary>
    private const double SliceBudgetMs = 4.0;

    /// <summary>一个 pass 最多消耗的切片数（防病态控件把 pass 拖成无限）。</summary>
    private const int MaxPassSlices = 32;

    /// <summary>一个 pass 的总时限（ms）：超过即作废（<c>window-content-pass-expired</c>），保证有界推进。</summary>
    private const int PassDeadlineMs = 1500;

    /// <summary>像素签名的采样点上限（跨步抽稀；55k 点 ≈ 0.2 MiB 签名，读两次整窗 ≈ 2×1.2 MiB）。</summary>
    private const int MaxSamples = 65536;

    private const int WM_PRINT = 0x0317;
    private const int PRF_CLIENT = 0x04;
    private const int PRF_ERASEBKGND = 0x08;

    private static readonly ConditionalWeakTable<Form, CaptureState> States = new();

    /// <summary>帧版本序列（单一采集通道；只服务缓存键与引擎帧 token）。</summary>
    private static long _version;

    /// <summary>正在执行**整窗基线** WM_PRINT 的深度（装饰层重入闸：&gt;0 时控件自绘留白）。</summary>
    private static int _captureDepth;

    /// <summary>
    /// 当前是否处于采集（装饰层重入闸：为 true 时控件自绘留白）。
    /// <para>口径 = 「此刻正有一张**整窗基线** WM_PRINT 在重入」；逐控件落笔与切片间隙均为 false。</para>
    /// <para>为什么逐控件落笔必须为 false：基线要的是「页底 + 页场」，控件要的是「内容层」——
    /// 若在落笔期间仍为 true，<c>SkinDecorator.PaintControl</c> 会把所有持会话控件画成空白，
    /// 内容层就恒空、<c>differing</c> 恒 0（<c>window-content-flat</c> 的第二个成因）。</para>
    /// </summary>
    internal static bool IsCapturing => Volatile.Read(ref _captureDepth) > 0;

    private static readonly HashSet<string> UnsupportedCaptureLogged = new(StringComparer.Ordinal);

    /// <summary>落一条「该控件所属载体不可采集」（每种类型只一条，避免逐控件刷屏）。</summary>
    /// <param name="control">控件。</param>
    private static void NoteUnsupportedCapture(Control control)
    {
        var type = control.GetType().Name;
        lock (UnsupportedCaptureLogged)
        {
            if (!UnsupportedCaptureLogged.Add(type)) return;
        }

        Share.SurfacePaint.Compat.SurfaceCompatLog.Log("surface-capture-unsupported", new
        {
            type,
            slot = SkinDecorator.SlotOf(control),
            reason = "unsupported-capture",
        });
    }

    /// <summary>采集一帧**内容层**（UI 线程；节流 + 切片）。</summary>
    /// <param name="form">窗口根。</param>
    internal static SurfaceTextureFrame CaptureContentLayer(Form form) => Drive(form, out _);

    /// <summary>清空缓存（卸载/测试）：释放缓存位图并重置版本。</summary>
    internal static void Reset()
    {
        foreach (var pair in States)
        {
            var state = pair.Value;
            lock (state.Sync)
            {
                DisposeFrame(state.Content.Frame);
                state.Content.Frame = null;
                DisposeFrame(state.Content.Failure);
                state.Content.Failure = null;
                while (state.Retired.Count > 0) DisposeFrame(state.Retired.Dequeue());
            }

            state.Pass?.Dispose();
            state.Pass = null;
        }

        States.Clear();
        Volatile.Write(ref _captureDepth, 0);
        Interlocked.Exchange(ref _version, 0);
    }

    /// <summary>
    /// 通知「本窗口背后内容变了」（版式/主题/尺寸无关的内容变化）：下一拍捕获必须换帧，不再等节流窗。
    /// <para>缓存键含内容版本；版本与内容同源（唯一写入点在本类），捕获帧记录它取自哪一版。</para>
    /// </summary>
    /// <param name="form">窗口根（null/已释放 ⇒ 忽略）。</param>
    internal static void NotifyContentChanged(Form? form)
    {
        if (form is null || form.IsDisposed) return;
        var state = States.GetValue(form, static _ => new CaptureState());
        Interlocked.Increment(ref state.ContentVersion);
    }

    /// <summary>
    /// 让**所有**窗口的内容版本前移（壁纸/主题切换：玻璃不得继续折射旧背景）。
    /// <para>与 <see cref="NotifyContentChanged"/> 同一计数器、同一写入语义，仅批量作用于已登记窗口。</para>
    /// </summary>
    internal static void NotifyAllContentChanged()
    {
        foreach (var pair in States)
        {
            if (pair.Key.IsDisposed) continue;
            Interlocked.Increment(ref pair.Value.ContentVersion);
        }
    }

    /// <summary>
    /// 上一次内容层捕获距现在多少毫秒（未捕获过 ⇒ -1，不得填 0）。
    /// </summary>
    /// <param name="form">窗口根。</param>
    internal static long LastAgeMs(Form? form)
    {
        if (form is null || !States.TryGetValue(form, out var state)) return -1;
        lock (state.Sync)
        {
            return state.Content.At == 0 ? -1 : Environment.TickCount64 - state.Content.At;
        }
    }

    /// <summary>上一次内容层捕获使用的版本（与内容版本同源；未捕获过 ⇒ 0）。</summary>
    /// <param name="form">窗口根。</param>
    internal static long LastVersion(Form? form)
    {
        if (form is null || !States.TryGetValue(form, out var state)) return 0;
        lock (state.Sync)
        {
            return state.Content.Version;
        }
    }

    /// <summary>
    /// 当前**内容层事实**（只读投影；不做任何采集推进）。
    /// <para>为什么复用拍必须读这里：背板事实的唯一 producer 是本类，复用拍不驱动采集，
    /// 但「沿用」仍要交付源此刻的事实——从输入里的旧引用拷贝会让复用拍与源的版本脱钩。</para>
    /// <para>未捕获过 ⇒ <see cref="SurfaceTextureFrame.Unavailable"/>（显式不可用，不是 null、不是 0）。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    internal static SurfaceTextureFrame Current(Form? form)
    {
        if (form is null || !States.TryGetValue(form, out var state))
        {
            return SurfaceTextureFrame.Unavailable;
        }

        lock (state.Sync)
        {
            return state.Content.Frame ?? state.Content.Failure ?? SurfaceTextureFrame.Unavailable;
        }
    }

    /// <summary>
    /// 当前**声明页场**位图（只读借用；与上屏合成同一张图）。
    /// <para>用途：背板内容层不可用（空/平坦）时，属性面磨砂仍可退到页场做低通采样——
    /// 这是「磨砂页场」而不是「磨砂内容」，不得据此把页场记成 <c>window-content</c>。</para>
    /// <para>借用期与 <see cref="ResolvePageField"/> 相同：只在下一次刷新前有效，调用方必须同步采样完。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    internal static Bitmap? CurrentPageField(Form? form)
    {
        if (form is null || form.IsDisposed) return null;
        return SurfaceRefreshHost.LookupSnapshot(form).Snapshot?.PageField;
    }

    /// <summary>
    /// 采集帧的坐标契约（**唯一实现**）。
    /// <para>
    /// <b>口径</b>：<c>OriginX/Y</c> 与 <c>Coverage</c> 一律<b>屏幕 DIP</b>；位图（<c>Content</c>）保持
    /// <b>物理像素</b>，且像素尺寸不进帧 —— 消费方用 <c>Bitmap.Width/Height</c> 或传输层的显式像素宽高，
    /// 再按「像素 ÷ Coverage(DIP)」求 DPI 比（见 <c>SurfaceFaceGeometry.BackdropRequestPixels</c>）。
    /// </para>
    /// <para>
    /// 把物理像素写进 Coverage 会让 150% 下取样区域只剩 2/3、偏移随距离放大（2026-11-11 实机证实）。
    /// </para>
    /// </summary>
    /// <param name="clientPx">客户区尺寸（物理像素）。</param>
    /// <param name="dpi">窗口 DPI。</param>
    /// <param name="screenOriginPx">客户区左上角的屏幕坐标（物理像素）。</param>
    public static SurfaceCarrierLoc FrameGeometry(Size clientPx, int dpi, Point screenOriginPx)
    {
        var scale = SurfaceLocMath.DipsPerPixel(dpi);
        // 换算单源在 SurfaceLocMath（宿主 px + 屏幕 px 原点 → DIP 载体帧），这里不再自乘自除。
        return SurfaceLocMath.CarrierOf(
            screenOriginPx.X, screenOriginPx.Y, clientPx.Width, clientPx.Height, scale, dpi);
    }

    /// <summary>
    /// 采集主驱动：节流命中 → 返帧；无在飞 pass → 起 pass；有 pass → 推进一片。
    /// <para>本方法单次调用最多执行**一片**；未完则投递续片并返回「进行中」帧。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    /// <param name="completed">本次调用是否让 pass 走完（并已产出帧）。</param>
    private static SurfaceTextureFrame Drive(Form form, out bool completed)
    {
        completed = false;
        if (form is null || form.IsDisposed || !form.IsHandleCreated)
        {
            return BuildUnavailable(SurfaceCaptureReason.NotReady);
        }

        var size = form.ClientSize;
        if (size.Width <= 0 || size.Height <= 0)
        {
            return BuildUnavailable(SurfaceCaptureReason.EmptyWindow);
        }

        var dpi = form.DeviceDpi > 0 ? form.DeviceDpi : 96;
        Point origin;
        try
        {
            origin = form.PointToScreen(Point.Empty);
        }
        catch (Exception ex)
        {
            return BuildUnavailable(SurfaceCaptureReason.GeometryFailed, ex);
        }

        var state = States.GetValue(form, static _ => new CaptureState());
        var now = Environment.TickCount64;

        // 同线程重入（WM_PRINT 里再次要求采集）：返回已成立的帧，绝不重入 pass 状态机。
        // 重入闸必须在 StartPass 之前置位——StartPass 里就有一次整窗 WM_PRINT。
        if (Interlocked.Exchange(ref state.Driving, 1) == 1)
        {
            return Pending(state, state.Pass, now, SurfaceCaptureReason.Reentrant);
        }

        try
        {
            var pass = state.Pass;
            if (pass is null)
            {
                // 节流键必须覆盖 FrameGeometry 的三个输入（size / dpi / 屏幕原点）+ 内容版本 + 时间。
                if (TryReuse(state, size, dpi, origin, Volatile.Read(ref state.ContentVersion), now, out var reused))
                {
                    return reused;
                }

                pass = StartPass(form, state, size, dpi, origin, Volatile.Read(ref state.ContentVersion), now, out var startFailure);
                if (pass is null) return startFailure ?? BuildUnavailable(SurfaceCaptureReason.Failed);
            }

            var outcome = RunSlice(pass, now);
            switch (outcome)
            {
                case SliceOutcome.Completed:
                    completed = true;
                    return Finish(state, pass, now);

                case SliceOutcome.Invalidated:
                    state.Pass = null;
                    pass.Dispose();
                    return StoreFailure(state, pass.Size, pass.Dpi, pass.OriginPx, pass.ContentVersion, now,
                        BuildUnavailable(SurfaceCaptureReason.PassInvalidated, pass));

                case SliceOutcome.Expired:
                    state.Pass = null;
                    pass.Dispose();
                    return StoreFailure(state, pass.Size, pass.Dpi, pass.OriginPx, pass.ContentVersion, now,
                        BuildUnavailable(SurfaceCaptureReason.PassExpired, pass));

                default:
                    ScheduleContinuation(form, state);
                    return Pending(state, pass, now, SurfaceCaptureReason.InProgress);
            }
        }
        finally
        {
            Volatile.Write(ref state.Driving, 0);
        }
    }

    /// <summary>节流命中判定（键 = 尺寸 / DPI / 屏幕原点 / 内容版本 / 时间窗）。</summary>
    private static bool TryReuse(
        CaptureState state, Size size, int dpi, Point origin, long contentVersion, long now,
        out SurfaceTextureFrame frame)
    {
        lock (state.Sync)
        {
            var slot = state.Content;
            if (slot.At != 0
                && slot.Width == size.Width && slot.Height == size.Height && slot.Dpi == dpi
                && slot.ScreenOriginPx == origin
                && slot.ContentVersionAt == contentVersion
                && now - slot.At < CaptureIntervalMs)
            {
                frame = slot.Frame ?? slot.Failure ?? BuildUnavailable(SurfaceCaptureReason.NotReady);
                return true;
            }
        }

        frame = SurfaceTextureFrame.Unavailable;
        return false;
    }

    /// <summary>
    /// 起一个 pass：铺页底 → 整窗 WM_PRINT（客户区）→ 取页底签名 → 扁平化落笔序。
    /// <para>失败 ⇒ 位图已释放、返回 null 并给出**带原因**的失败帧。</para>
    /// </summary>
    private static CapturePass? StartPass(
        Form form, CaptureState state, Size size, int dpi, Point origin, long contentVersion, long now,
        out SurfaceTextureFrame? failure)
    {
        failure = null;
        Bitmap? bitmap = null;
        try
        {
            bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                // ① 页底 L0：不透明页色（声明推导；落笔单源 = SurfaceWindowComposition.PaintPageBase）。
                Share.SurfacePaint.Hosting.SurfaceWindowComposition.PaintPageBase(graphics, size, form.BackColor);
                var hdc = graphics.GetHdc();
                Interlocked.Increment(ref _captureDepth);
                try
                {
                    // 整窗 WM_PRINT：只画客户区自身（present 在采集期留白，见 SurfacePresentHost.PresentTo）。
                    SendMessage(form.Handle, WM_PRINT, hdc, (IntPtr)PRF_CLIENT);
                }
                finally
                {
                    Interlocked.Decrement(ref _captureDepth);
                    graphics.ReleaseHdc(hdc);
                }
            }

            var pass = new CapturePass(form, bitmap, size, dpi, origin, contentVersion, now);

            // ② 页底 L1：声明页场（真实像素，取自**已生产**的帧快照；不是合成出来的渐变/噪声）。
            //    必须在整窗 WM_PRINT 之后落笔：WM_PRINT 会用 BackColor 擦底，先画会被抹掉。
            var pageField = ResolvePageField(form, size, out var pageFieldState);
            pass.Counts.PageField = pageFieldState;
            pass.Counts.PageDiffering = -1;
            if (pageField is null)
            {
                pass.Baseline = Sample(bitmap, pass.SampleStride);
            }
            else
            {
                var beforePage = Sample(bitmap, pass.SampleStride);
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.DrawImageUnscaled(pageField, 0, 0);
                }

                pass.Baseline = Sample(bitmap, pass.SampleStride);
                pass.Counts.PageDiffering = CountDifferences(beforePage, pass.Baseline);
            }

            CollectNodes(pass, form, form, new Rectangle(Point.Empty, size), insideGlass: false);
            state.Pass = pass;
            return pass;
        }
        catch (Exception ex)
        {
            bitmap?.Dispose();
            var facts = new SurfaceBackdropFacts(
                SurfaceBackdropCodes.Token(SurfaceCaptureVerdict.Unavailable, SurfaceCaptureReason.Failed),
                0, 0, 0, 0, 0, 1, ex.GetType().Name, 0, 0, 0);
            failure = StoreFailure(state, size, dpi, origin, contentVersion, now, Build(facts));
            return null;
        }
    }

    /// <summary>
    /// 取本窗口的**声明页场**（真实像素层）。
    /// <para>来源 = 帧生产已产出的 <c>SurfaceFrameSnapshot.PageField</c>（与上屏合成同一张图）；
    /// 只读借用，落笔在一次同步调用内完成，不跨切片持有。</para>
    /// <para>为什么不用 <c>form.BackColor</c> 代替：那只是**不透明页色**，会把页场渐变/径向光/丝带整层抹平
    /// （<c>blur(flat)=flat</c> 的第一个成因）；但页场本身仍是低频背景，不能算作「内容」——它只进基线，
    /// 由 <c>pagediff</c> 单独证明该层落成，不计入成功判据的 <c>differing</c>。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    /// <param name="size">客户区像素尺寸（与页场位图必须一致）。</param>
    /// <param name="state">来源事实：<c>applied</c> / <c>absent</c> / <c>no-host</c> / <c>size-mismatch</c>。</param>
    private static Bitmap? ResolvePageField(Form form, Size size, out string state)
    {
        var lookup = SurfaceRefreshHost.LookupSnapshot(form);
        if (lookup.Snapshot?.PageField is not { } pageField)
        {
            state = SurfaceReasonCode.PageFieldText(
                lookup.Kind == SurfaceRefreshHost.SurfaceSnapshotKind.NoHost
                    ? SurfacePageFieldState.NoHost
                    : SurfacePageFieldState.Absent);
            return null;
        }

        if (pageField.Width != size.Width || pageField.Height != size.Height)
        {
            state = SurfaceReasonCode.PageFieldText(SurfacePageFieldState.SizeMismatch);
            return null;
        }

        state = SurfaceReasonCode.PageFieldText(SurfacePageFieldState.Applied);
        return pageField;
    }

    /// <summary>
    /// 按**屏幕叠放顺序**把控件扁平化成一维落笔序（页背景已由调用方铺好）。
    /// <para>排除规则：玻璃面自身不入背板但递归其子控件（文字是卡片子控件，必须进背板）；
    /// 压在玻璃面**上方**的控件（与已落笔玻璃面相交且不在其内部）整棵子树不入背板。</para>
    /// <para>为什么「已落笔」就够：本遍历序 == 绘制序，先收集的必然先画（= 在下面），
    /// 因此与已收集玻璃面相交的当前控件一定是**前景**，不需要额外 z 序比较。</para>
    /// </summary>
    private static void CollectNodes(CapturePass pass, Form form, Control parent, Rectangle clip, bool insideGlass)
    {
        var children = parent.Controls;
        // Controls[0] 是 z 序最前；背板要按屏幕上「谁压在谁上面」落笔 ⇒ 从最底（末项）往前画。
        for (var index = children.Count - 1; index >= 0; index--)
        {
            var child = children[index];
            if (child is null || child.IsDisposed || !child.Visible || !child.IsHandleCreated) continue;
            if (child.Width <= 0 || child.Height <= 0) continue;

            Point origin;
            try
            {
                // 用屏幕坐标换算而不是累加 Location：滚动容器/嵌套容器的显示偏移都由此一次算对。
                origin = form.PointToClient(child.PointToScreen(Point.Empty));
            }
            catch (Exception ex)
            {
                pass.Counts.Failed++;
                pass.Counts.FirstFailure ??= ex.GetType().Name;
                continue;
            }

            var rect = new Rectangle(origin, child.ClientSize);
            var visible = Rectangle.Intersect(clip, rect);
            if (visible.Width <= 0 || visible.Height <= 0)
            {
                pass.Counts.Skipped++;
                continue;
            }

            if (SkinDecorator.CaptureAdmissionOf(child) == Card.Contract.Plan.UiCarrierAdmission.Unsupported)
            {
                // 载体的结构事实：WM_PRINT 采不到像素（如 WebView2 承载面）。跳过自身落笔但递归子控件；
                // 该控件不计入「已落内容」，避免把「采不到」算成「采到但平坦」（window-content-flat 的假红）。
                NoteUnsupportedCapture(child);
                CollectNodes(pass, form, child, visible, insideGlass);
                continue;
            }

            if (SkinDecorator.IsGlassSurface(child))
            {
                // 自采样防护：玻璃卡自身不入背板；文字等子控件仍要进（它们不是玻璃面）。
                pass.Counts.Excluded++;
                pass.GlassRects.Add(rect);
                CollectNodes(pass, form, child, visible, insideGlass: true);
                continue;
            }

            if (!insideGlass && IntersectsGlass(pass.GlassRects, rect))
            {
                // 前景遮挡：它画在卡片之上，采进背板 = 穿过卡片看到正面内容。子树同理。
                pass.Counts.Occluded++;
                continue;
            }

            pass.Nodes.Add(new CaptureNode(child, visible));
            CollectNodes(pass, form, child, visible, insideGlass);
        }
    }

    /// <summary>当前控件矩形是否与已落笔的玻璃面相交（= 该控件压在卡片上方）。</summary>
    private static bool IntersectsGlass(List<Rectangle> glassRects, Rectangle rect)
    {
        for (var index = 0; index < glassRects.Count; index++)
        {
            if (glassRects[index].IntersectsWith(rect)) return true;
        }

        return false;
    }

    /// <summary>
    /// 推进一个切片：落笔至多 <see cref="SliceControlBudget"/> 个控件或 <see cref="SliceBudgetMs"/> 毫秒。
    /// <para>切片间窗口几何变化 ⇒ <see cref="SliceOutcome.Invalidated"/>（扁平化结果与页底签名都已失真）。</para>
    /// </summary>
    private static SliceOutcome RunSlice(CapturePass pass, long now)
    {
        if (now - pass.StartedAt > PassDeadlineMs || pass.Slices >= MaxPassSlices)
        {
            return SliceOutcome.Expired;
        }

        Size size;
        Point origin;
        try
        {
            size = pass.Form.ClientSize;
            origin = pass.Form.PointToScreen(Point.Empty);
        }
        catch (Exception ex)
        {
            // 句柄已失效：几何事实不可得 ⇒ 本 pass 作废（原因码 + 首个异常类型随帧可见）。
            pass.Counts.Failed++;
            pass.Counts.FirstFailure ??= ex.GetType().Name;
            return SliceOutcome.Invalidated;
        }

        if (size.Width != pass.Size.Width || size.Height != pass.Size.Height || origin != pass.OriginPx)
        {
            return SliceOutcome.Invalidated;
        }

        pass.Slices++;
        var started = SurfaceFrameTiming.Timestamp();
        var processed = 0;
        using (var graphics = Graphics.FromImage(pass.Bitmap))
        {
            var hdc = graphics.GetHdc();
            try
            {
                while (pass.Index < pass.Nodes.Count
                       && processed < SliceControlBudget
                       && SurfaceFrameTiming.ElapsedMs(started) < SliceBudgetMs)
                {
                    PaintNode(pass, hdc, pass.Nodes[pass.Index]);
                    pass.Index++;
                    processed++;
                }
            }
            finally
            {
                graphics.ReleaseHdc(hdc);
            }
        }

        return pass.Index >= pass.Nodes.Count ? SliceOutcome.Completed : SliceOutcome.Progressed;
    }

    /// <summary>落笔一个控件（落笔前重新校验存活/可见/句柄，计算几何失败只记失败，不拖垮整帧）。</summary>
    private static void PaintNode(CapturePass pass, IntPtr hdc, CaptureNode node)
    {
        var control = node.Control;
        if (control.IsDisposed || !control.Visible || !control.IsHandleCreated)
        {
            pass.Counts.Vanished++;
            return;
        }

        Point origin;
        try
        {
            origin = pass.Form.PointToClient(control.PointToScreen(Point.Empty));
        }
        catch (Exception ex)
        {
            pass.Counts.Failed++;
            pass.Counts.FirstFailure ??= ex.GetType().Name;
            return;
        }

        var visible = Rectangle.Intersect(node.Clip, new Rectangle(origin, control.ClientSize));
        if (visible.Width <= 0 || visible.Height <= 0)
        {
            pass.Counts.Vanished++;
            return;
        }

        try
        {
            PrintControl(hdc, control, origin, visible);
            pass.Counts.Painted++;
            pass.LastPaintedControl = control;
        }
        catch (Exception ex)
        {
            pass.Counts.Failed++;
            pass.Counts.FirstFailure ??= ex.GetType().Name;
        }
    }

    /// <summary>
    /// 收口：取内容签名 → 判成功/不可用 → 成功帧持有位图，不可用帧释放位图。
    /// </summary>
    private static SurfaceTextureFrame Finish(CaptureState state, CapturePass pass, long now)
    {
        var after = Sample(pass.Bitmap, pass.SampleStride);
        var differing = CountDifferences(pass.Baseline, after);
        // 判定与内容态同源：同一张表给出「能不能交付」与「该摘哪些光学项」。
        var verdict = VerdictOf(pass.Counts, differing);
        var facts = new SurfaceBackdropFacts(
            SurfaceBackdropCodes.Token(verdict.Verdict, verdict.Reason),
            pass.Counts.Painted, pass.Counts.Excluded, pass.Counts.Occluded,
            pass.Counts.Skipped, pass.Counts.Vanished, pass.Counts.Failed,
            pass.Counts.FirstFailure ?? string.Empty,
            pass.Baseline.Length, differing, pass.Slices)
        {
            PageField = pass.Counts.PageField ?? string.Empty,
            PageDiffering = pass.Counts.PageDiffering,
        };

        state.Pass = null;
        if (pass.LastPaintedControl is { } painted) state.LastPaintedControl = painted;

        if (!SurfaceBackdropCodes.IsSuccess(verdict.Verdict))
        {
            pass.Dispose();
            // 不可交付也要带内容态：Flat/Empty 是「摘光学项」的依据，不是「帧可用」的依据。
            return StoreFailure(
                state, pass.Size, pass.Dpi, pass.OriginPx, pass.ContentVersion, now,
                Build(facts) with { ContentState = verdict.Content });
        }

        // 坐标契约：Origin / Coverage 一律屏幕 DIP（位图仍是物理像素，见 FrameGeometry）。
        var geometry = FrameGeometry(pass.Size, pass.Dpi, pass.OriginPx);
        var frame = new SurfaceTextureFrame(
            SurfaceTextureKind.ParentSnapshot,
            new SurfaceLightCoverage(0f, 0f, geometry.WidthDip, geometry.HeightDip),
            geometry.Dpi,
            geometry.ScreenXDip,
            geometry.ScreenYDip,
            NextVersion(),
            pass.Bitmap,
            "bitmap",
            string.Empty,
            facts.Format())
        {
            // 内容事实单写者：与采集判定同一张表（低频谱 ⇒ 保留 blur，帧仍可交付像素）。
            ContentState = verdict.Content,
        };

        pass.HandedOff = true;
        lock (state.Sync)
        {
            var slot = state.Content;
            if (slot.Frame is { } previous) Retire(state, previous);
            DisposeFrame(slot.Failure);
            slot.Frame = frame;
            slot.Failure = null;
            slot.Width = pass.Size.Width;
            slot.Height = pass.Size.Height;
            slot.Dpi = pass.Dpi;
            slot.ScreenOriginPx = pass.OriginPx;
            // 本帧取自哪一版内容：版本与内容同源（缓存的命中条件与这里读的是同一个计数器）。
            slot.ContentVersionAt = pass.ContentVersion;
            slot.Version = frame.Version;
            slot.At = now;
        }

        return frame;
    }

    /// <summary>
    /// 成功判据（**转调唯一分类器** <see cref="SurfaceBackdropContentClassifier"/>）：
    /// 像素事实优先，结构事实只用于归因。分类表见该类文档（含 <c>LowFrequency</c> 行）。
    /// </summary>
    private static SurfaceContentVerdict VerdictOf(in ContentPass counts, int differing)
        => SurfaceBackdropContentClassifier.Classify(
            new SurfaceContentEvidence(counts.Painted, counts.Failed, differing, counts.PageDiffering));

    /// <summary>投递续片（每 pass 至多一片在队列里；窗口已释放则放弃）。</summary>
    private static void ScheduleContinuation(Form form, CaptureState state)
    {
        if (Interlocked.Exchange(ref state.ContinuationScheduled, 1) == 1) return;
        try
        {
            form.BeginInvoke((Action)(() => Continue(form, state)));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // 窗口已不能排队（句柄销毁/正在析构）：pass 作废并留带原因的失败帧，下一拍重采。
            Volatile.Write(ref state.ContinuationScheduled, 0);
            var pass = state.Pass;
            state.Pass = null;
            pass?.Dispose();
            if (pass is null) return;
            var facts = new SurfaceBackdropFacts(
                SurfaceBackdropCodes.Of(SurfaceCaptureReason.Failed),
                0, 0, 0, 0, 0, 1, ex.GetType().Name, 0, 0, pass.Slices);
            StoreFailure(state, pass.Size, pass.Dpi, pass.OriginPx, pass.ContentVersion,
                Environment.TickCount64, Build(facts));
        }
    }

    /// <summary>
    /// 续片回调（消息泵调度，UI 线程）：推进一片；走完则通知合成层重取背板。
    /// <para>pass 走完必须主动踢一拍：起 pass 的那一拍拿到的是「进行中」帧，没有新 tick 就不会有帧更新。</para>
    /// </summary>
    private static void Continue(Form form, CaptureState state)
    {
        Volatile.Write(ref state.ContinuationScheduled, 0);
        if (form.IsDisposed || form.Disposing || !form.IsHandleCreated)
        {
            state.Pass?.Dispose();
            state.Pass = null;
            return;
        }

        try
        {
            Drive(form, out var completed);
            if (!completed) return;
            if (state.LastPaintedControl is { } control && !control.IsDisposed && control.IsHandleCreated)
            {
                SurfaceRefreshHost.MarkControlGeometry(control);
            }
        }
        catch (Exception ex)
        {
            // 续片异常不得穿透消息泵（BeginInvoke 里抛出会结束进程）；转为带原因的失败帧，下一拍可见。
            state.Pass?.Dispose();
            state.Pass = null;
            var facts = new SurfaceBackdropFacts(
                SurfaceBackdropCodes.Of(SurfaceCaptureReason.Failed),
                0, 0, 0, 0, 0, 1, ex.GetType().Name, 0, 0, 0);
            lock (state.Sync)
            {
                DisposeFrame(state.Content.Failure);
                state.Content.Failure = Build(facts);
                state.Content.At = Environment.TickCount64;
            }
        }
    }

    /// <summary>
    /// 进行中帧：优先返回已成立的旧帧（**显式标注** <c>in-progress/ageMs</c>，不冒充本拍新采）；
    /// 没有任何已成立帧时返回带原因的占位帧。
    /// </summary>
    private static SurfaceTextureFrame Pending(CaptureState state, CapturePass? pass, long now, SurfaceCaptureReason reason)
    {
        SurfaceTextureFrame? frame;
        long age;
        lock (state.Sync)
        {
            frame = state.Content.Frame;
            age = state.Content.At == 0 ? -1 : now - state.Content.At;
        }

        var facts = pass is null
            ? new SurfaceBackdropFacts(
                SurfaceBackdropCodes.Of(reason == SurfaceCaptureReason.Reentrant
                    ? SurfaceCaptureReason.Reentrant
                    : SurfaceCaptureReason.InProgress),
                0, 0, 0, 0, 0, 0, string.Empty, 0, 0, 0)
            : new SurfaceBackdropFacts(
                SurfaceBackdropCodes.Of(reason == SurfaceCaptureReason.Reentrant
                    ? SurfaceCaptureReason.Reentrant
                    : SurfaceCaptureReason.InProgress),
                pass.Counts.Painted, pass.Counts.Excluded, pass.Counts.Occluded,
                pass.Counts.Skipped, pass.Counts.Vanished, pass.Counts.Failed,
                pass.Counts.FirstFailure ?? string.Empty,
                pass.Baseline.Length, 0, pass.Slices)
            {
                PageField = pass.Counts.PageField ?? string.Empty,
                PageDiffering = pass.Counts.PageDiffering,
            };

        if (frame is null) return BuildPending(facts);

        return frame with
        {
            Detail = frame.Detail
                     + (pass is null ? ";in-progress=0/0" : ";in-progress=" + pass.Index + "/" + pass.Nodes.Count)
                     + (pass is null ? string.Empty : ";passAgeMs=" + (now - pass.StartedAt))
                     + ";ageMs=" + age,
        };
    }

    /// <summary>不可用帧写入缓存槽（同时退役旧成功帧：失败不得让旧帧继续冒充当前背板）。</summary>
    private static SurfaceTextureFrame StoreFailure(
        CaptureState state, Size size, int dpi, Point origin, long contentVersion, long now, SurfaceTextureFrame failure)
    {
        lock (state.Sync)
        {
            var slot = state.Content;
            if (slot.Frame is { } previous)
            {
                Retire(state, previous);
                slot.Frame = null;
            }

            DisposeFrame(slot.Failure);
            slot.Failure = failure;
            slot.Width = size.Width;
            slot.Height = size.Height;
            slot.Dpi = dpi;
            slot.ScreenOriginPx = origin;
            slot.ContentVersionAt = contentVersion;
            slot.At = now;
        }

        return failure;
    }

    /// <summary>
    /// 把一个控件的**自身**内容画进背板（不含子控件：子控件由扁平化序列逐项处理）。
    /// <para>用 <c>SaveDC/RestoreDC</c> 隔离视口原点与裁剪，避免逐控件状态互相污染。</para>
    /// </summary>
    /// <param name="hdc">背板位图的设备上下文。</param>
    /// <param name="control">目标控件（有句柄、可见、未释放）。</param>
    /// <param name="origin">控件客户区左上角在窗体客户区中的物理像素坐标。</param>
    /// <param name="visible">祖先可见裁剪（窗体客户区物理像素）。</param>
    private static void PrintControl(IntPtr hdc, Control control, Point origin, Rectangle visible)
    {
        var saved = SaveDC(hdc);
        if (saved == 0) throw new InvalidOperationException("content-capture-save-dc");

        try
        {
            // 视口原点移到控件左上：逻辑 (0,0,w,h) 即控件自身矩形，WM_PRINT 按客户区坐标绘制。
            SetViewportOrgEx(hdc, origin.X, origin.Y, IntPtr.Zero);
            IntersectClipRect(hdc, 0, 0, control.Width, control.Height);
            IntersectClipRect(
                hdc, visible.X - origin.X, visible.Y - origin.Y,
                visible.Right - origin.X, visible.Bottom - origin.Y);
            SendMessage(control.Handle, WM_PRINT, hdc, (IntPtr)(PRF_CLIENT | PRF_ERASEBKGND));
        }
        finally
        {
            RestoreDC(hdc, saved);
        }
    }

    /// <summary>取下一个版本号（单通道单调递增）。</summary>
    private static long NextVersion() => Interlocked.Increment(ref _version);

    /// <summary>隐式不可用（无 pass 事实可归因的就绪/空窗出口）。</summary>
    private static SurfaceTextureFrame BuildUnavailable(SurfaceCaptureReason reason)
        => Build(SurfaceBackdropFacts.TokenOnly(SurfaceBackdropCodes.Of(reason)));

    /// <summary>几何换算类不可用：把异常类型作为结构事实带出。</summary>
    private static SurfaceTextureFrame BuildUnavailable(SurfaceCaptureReason reason, Exception ex)
        => Build(new SurfaceBackdropFacts(
            SurfaceBackdropCodes.Of(reason), 0, 0, 0, 0, 0, 1, ex.GetType().Name, 0, 0, 0));

    /// <summary>pass 作废类不可用：带上作废时已积累的事实。</summary>
    private static SurfaceTextureFrame BuildUnavailable(SurfaceCaptureReason reason, CapturePass pass)
        => Build(new SurfaceBackdropFacts(
            SurfaceBackdropCodes.Of(reason),
            pass.Counts.Painted, pass.Counts.Excluded, pass.Counts.Occluded,
            pass.Counts.Skipped, pass.Counts.Vanished, pass.Counts.Failed,
            pass.Counts.FirstFailure ?? string.Empty,
            pass.Baseline.Length, 0, pass.Slices)
        {
            PageField = pass.Counts.PageField ?? string.Empty,
            PageDiffering = pass.Counts.PageDiffering,
        });

    /// <summary>
    /// 显式不可用：<c>Reason</c> 是受控原因码，<c>Detail</c> 是「判定码;结构事实」——
    /// 日志只投影 Detail，因此降级必须在这里把「为什么」写全，不能与「采到平坦背景」不可区分。
    /// </summary>
    private static SurfaceTextureFrame Build(SurfaceBackdropFacts facts)
        => new(
            SurfaceTextureKind.None,
            new SurfaceLightCoverage(0f, 0f, 1f, 1f),
            96, 0f, 0f, 0L, null, string.Empty, facts.Token, facts.Format());

    /// <summary>
    /// 采集**进行中**的帧：种类仍是 None（没有像素），但原因码必须是等待 token
    /// （<see cref="SurfaceSourceStateRules.TokenPending"/>），否则会被推导成「不可用」并据此扣档
    /// ——「还没采到」与「采不到」是两件事，前者只能等。
    /// <para>只用于确实在途的出口；pass 作废/过期仍走 <see cref="BuildUnavailable"/>（fail-closed，不猜成待）。</para>
    /// </summary>
    private static SurfaceTextureFrame BuildPending(SurfaceBackdropFacts facts)
        => new(
            SurfaceTextureKind.None,
            new SurfaceLightCoverage(0f, 0f, 1f, 1f),
            96, 0f, 0f, 0L, null, string.Empty,
            SurfaceSourceStateRules.TokenPending,
            facts.Format());

    /// <summary>退休一帧：超出保留代数才实际释放（窗口未重采时不会释放仍在借用的帧）。</summary>
    private static void Retire(CaptureState state, SurfaceTextureFrame frame)
    {
        state.Retired.Enqueue(frame);
        while (state.Retired.Count > RetiredRetention)
        {
            DisposeFrame(state.Retired.Dequeue());
        }
    }

    private static void DisposeFrame(SurfaceTextureFrame? frame)
    {
        if (frame?.Content is not IDisposable disposable) return;
        disposable.Dispose();
    }

    /// <summary>
    /// 跨步采样整窗像素，得到内容签名（≤<see cref="MaxSamples"/> 点）。
    /// <para>两次签名（页底 / 内容层）+ 逐点比较 = 「内容层是否真的落成了像素」这一可核对事实的唯一来源。</para>
    /// </summary>
    /// <param name="bitmap">背板位图（32bppArgb）。</param>
    /// <param name="stride">跨步像素数。</param>
    private static int[] Sample(Bitmap bitmap, int stride)
    {
        var width = bitmap.Width;
        var height = bitmap.Height;
        var columns = (width + stride - 1) / stride;
        var rows = (height + stride - 1) / stride;
        var signature = new int[columns * rows];
        var data = bitmap.LockBits(
            new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[width * 4];
            for (var y = 0; y < height; y += stride)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                var target = (y / stride) * columns;
                for (var x = 0; x < width; x += stride)
                {
                    signature[target + (x / stride)] = BitConverter.ToInt32(row, x * 4);
                }
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        return signature;
    }

    /// <summary>跨步像素数：把采样点数压到 ≤ <see cref="MaxSamples"/>。</summary>
    private static int StrideOf(int width, int height)
    {
        var stride = 1;
        while (((width + stride - 1) / stride) * ((height + stride - 1) / stride) > MaxSamples)
        {
            stride++;
        }

        return stride;
    }

    /// <summary>两版签名里发生变化的采样点数（= 内容层真实落成的像素证据）。</summary>
    private static int CountDifferences(int[] before, int[] after)
    {
        var length = Math.Min(before.Length, after.Length);
        var differing = 0;
        for (var index = 0; index < length; index++)
        {
            if (before[index] != after[index]) differing++;
        }

        return differing;
    }

    /// <summary>内容层采集的计数事实（是否落成、排除了几个玻璃面/前景、失败几个）。</summary>
    private struct ContentPass
    {
        /// <summary>页场层来源事实（applied/absent/no-host/size-mismatch；null = 未走到分层）。</summary>
        internal string? PageField;

        /// <summary>页场层相对不透明页色的采样点变化数（0 = 该层未落成像素）。</summary>
        internal int PageDiffering;

        /// <summary>落笔成功（WM_PRINT 未抛异常）的非玻璃控件数。注意：这是**结构事实**，不等于像素产出——是否真出像素由签名差分 <c>differing</c> 判定。</summary>
        internal int Painted;

        /// <summary>被自采样防护排除的玻璃面数（其子控件仍递归）。</summary>
        internal int Excluded;

        /// <summary>因压在玻璃面上方而被排除的控件数（整棵子树只记一层）。</summary>
        internal int Occluded;

        /// <summary>扁平化时即被裁掉/零尺寸的控件数。</summary>
        internal int Skipped;

        /// <summary>落笔时已消失/越界的控件数（切片间变化）。</summary>
        internal int Vanished;

        /// <summary>单个控件落笔失败数（含坐标换算失败）。</summary>
        internal int Failed;

        /// <summary>首个失败的原因（异常类型名；用于帧 Detail 的归因，不逐控件刷日志）。</summary>
        internal string? FirstFailure;
    }

    /// <summary>扁平化后的单个落笔项：控件 + 祖先可见裁剪。</summary>
    private readonly record struct CaptureNode(Control Control, Rectangle Clip);

    /// <summary>切片结果（决定提交流程）。</summary>
    private enum SliceOutcome
    {
        /// <summary>还有剩余控件。</summary>
        Progressed,

        /// <summary>已走完全部控件。</summary>
        Completed,

        /// <summary>窗口几何在切片间变化，本 pass 作废。</summary>
        Invalidated,

        /// <summary>pass 超时/超片数，本 pass 作废。</summary>
        Expired,
    }

    /// <summary>一次整窗采集的状态（跨切片保持；同一 UI 线程独占）。</summary>
    private sealed class CapturePass : IDisposable
    {
        internal CapturePass(Form form, Bitmap bitmap, Size size, int dpi, Point originPx, long contentVersion, long startedAt)
        {
            Form = form;
            Bitmap = bitmap;
            Size = size;
            Dpi = dpi;
            OriginPx = originPx;
            ContentVersion = contentVersion;
            StartedAt = startedAt;
            SampleStride = SurfaceWindowBackdropSource.StrideOf(size.Width, size.Height);
        }

        internal Form Form { get; }

        internal Bitmap Bitmap { get; }

        internal Size Size { get; }

        internal int Dpi { get; }

        internal Point OriginPx { get; }

        internal long ContentVersion { get; }

        internal long StartedAt { get; }

        internal int SampleStride { get; }

        internal int[] Baseline { get; set; } = Array.Empty<int>();

        internal List<CaptureNode> Nodes { get; } = new();

        /// <summary>已落笔的玻璃面矩形（窗体客户区物理像素），按绘制序累积 = 判定前景遮挡的依据。</summary>
        internal List<Rectangle> GlassRects { get; } = new();

        internal ContentPass Counts;

        internal int Index;

        internal int Slices;

        internal Control? LastPaintedControl;

        /// <summary>位图已交给帧（不得再由本 pass 释放）。</summary>
        internal bool HandedOff;

        public void Dispose()
        {
            if (!HandedOff) Bitmap.Dispose();
        }
    }

    private sealed class CaptureState
    {
        internal object Sync { get; } = new();

        /// <summary>内容层缓存（<see cref="CaptureContentLayer"/>）。</summary>
        internal FrameSlot Content { get; } = new();

        /// <summary>已退休、尚未释放的帧（避免内存翻倍）。</summary>
        internal Queue<SurfaceTextureFrame> Retired { get; } = new();

        /// <summary>在飞切片采集（null ⇒ 无 pass）。</summary>
        internal CapturePass? Pass;

        /// <summary>续片已投递（防同一 pass 排多片）。</summary>
        internal int ContinuationScheduled;

        /// <summary>采集主驱动重入闸（同线程 WM_PRINT 内再次要求采集）。</summary>
        internal int Driving;

        /// <summary>最近一次真正落成的控件（pass 走完后踢一拍用；失败不清空）。</summary>
        internal Control? LastPaintedControl;

        /// <summary>
        /// 窗口背后内容版本（<see cref="NotifyContentChanged"/> 唯一写入，单调整体增）。
        /// <para>进入缓存键：内容变了就必须换帧，否则玻璃里是「上一个内容状态」的背景。</para>
        /// </summary>
        internal long ContentVersion;
    }

    private sealed class FrameSlot
    {
        internal SurfaceTextureFrame? Frame;

        /// <summary>最近一次判定为不可用的帧（带原因码与结构事实；节流窗内复用它回答「为什么」）。</summary>
        internal SurfaceTextureFrame? Failure;

        internal int Width;
        internal int Height;
        internal int Dpi;

        /// <summary>采集时客户区左上角的屏幕坐标（物理像素）：<see cref="FrameGeometry"/> 的第三个输入，必须参与节流键。</summary>
        internal Point ScreenOriginPx;

        /// <summary>本帧捕获时使用的内容版本（与 <see cref="CaptureState.ContentVersion"/> 同源）。</summary>
        internal long ContentVersionAt;

        /// <summary>本帧的位图版本号（<see cref="SurfaceTextureFrame.Version"/> 的留存副本，供 Info 上报）。</summary>
        internal long Version;
        internal long At;
    }

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int SaveDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int RestoreDC(IntPtr hdc, int savedDc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int SetViewportOrgEx(IntPtr hdc, int x, int y, IntPtr previousOrigin);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int IntersectClipRect(IntPtr hdc, int left, int top, int right, int bottom);
}
