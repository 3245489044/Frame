#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using ContractFramework.Facts;
using MathematicalAlgorithms.Surface;
using FrontEndDriven.WinForms.Paint;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using Plate.HtmlViewer;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Compat;
using SurfacePaint.Contracts;
using UiBackend;
using UiBackend.Html;

namespace FrontEndDriven.HtmlViewerBridge.Surface;

/// <remarks>
/// 平台面（B1）：视口探针/DPI 兜底/重试泵属宿主事实，随本件迁出 <c>Rendering\Html\Surface</c>；
/// 投影面（CSS/端口声明）仍留在 Rendering，二者同属一个 partial 类。
/// </remarks>
public static partial class SurfaceThemeRuntime
{
    private static System.Windows.Forms.Timer? _viewportRetryTimer;
    private static Guid _viewportRetryViewerId;

    /// <summary>视口重试的唯一终点：成功、耗尽、viewer 销毁/无控件均复位门闩与预算。</summary>
    private static void FinishViewportRetry()
    {
        var timer = _viewportRetryTimer;
        _viewportRetryTimer = null;
        _viewportRetryViewerId = Guid.Empty;
        if (timer is not null)
        {
            timer.Stop();
            timer.Dispose();
        }

        Interlocked.Exchange(ref _viewportRetryAttempts, 0);
        Interlocked.Exchange(ref _viewportRetryStarted, 0);
    }

    /// <summary>
    /// 取当前帧的光样本。锚点是帧级量、与面板位置无关，故探针取整个覆盖区即可。
    /// <para>帧未发布 ⇒ 返回 null（并且不生成 <c>--sl-*</c>）：动态光显式取消，不再局部伪造太阳帧。</para>
    /// <para>
    /// 帧锚点是<b>虚拟屏 DIP</b>，而 CSS <c>background-attachment:fixed</c> 的定位区是 WebView 视口 px。
    /// 换算 <c>viewportPx = anchorScreenDIP − webViewClientOriginDIP</c>（96 DPI 下 1 CSS px = 1 DIP），
    /// 视口原点取控件客户区左上角的屏幕位置 —— 不是「约差 30%」的估值。
    /// </para>
    /// </summary>
    private static SurfaceLightState? LightSample()
    {
        var viewport = TryViewportFrame(out var viewportReasonCode, out var viewportReasonDetail);
        var read = SurfaceLightReader.Read();
        var frame = read.Frame;

        SurfaceLightState? sample;
        if (frame is null)
        {
            // 原因码区分「引擎没起来」与「起来了但本窗口尚未发布帧」：两者处置不同（等启动 vs 等出帧）。
            var reason = ResolveFrameUnavailableReason(read.Reason);
            SkinDiagnostics.RecordLightDegraded(
                SkinDiagnostics.LightDegradedStages.Sample,
                reason, DescribeLightPort());
            // 指针光与环境光帧解耦：HTML 本地读开关打开时仍产出「仅指针」光态（HasValue=false）；
            // 否则无帧即无指针（禁伪造环境光）。位置由页面本地写，这里只提供存在性/半径/权重。
            sample = PointerOnlySample(viewport);
            if (sample is null) return null;
        }
        else
        {
            // 唯一采样点 = SurfaceLightPointer.Apply（与窗口帧/页场同一份光）。
            // 指针成员来自 C# 单源 registry（ApplyPublished 只读发布值，不在页面内采样鼠标）。
            // HTML 区内 WebView2 吞掉父窗体 MouseMove，registry 恒为空；
            // 显式豁免开关打开时用「存在性样本」补指针成员，位置仍由页面本地 mousemove 写 --sl-pointer-x/y。
            var coverage = ResolveSampleCoverage(frame, viewport);
            sample = SurfaceLightPointer.HtmlLocalRead && SurfaceLightRegistry.Pointer is null
                ? PointerExistenceSample(frame, coverage)
                : SurfaceLightPointer.ApplyPublished(frame, coverage, 96);
        }

        // 不在这里减视口原点：共享 CSS 已不发布 --sl-anchor-x/y（唯一发布点是逐载体推送），
        // 若此处再减一次，同一帧里就会出现「推送用世界坐标、样本用局部坐标」的双重减法隐患。
        if (frame is not null && viewport is null)
        {
            // 原因码 viewport-*：光帧在，但 WebView 视口解析失败（锚点未换算）；按失败环节细分，各打一次。
            SkinDiagnostics.RecordLightDegraded(
                SkinDiagnostics.LightDegradedStages.Viewport,
                viewportReasonCode, viewportReasonDetail);
            // 装配期首次投影时视口往往尚未建句柄；此处起一次性有界重试，
            // 视口就绪后重算并记录（探针自身的进程内门闩保证只成功记录一次）。
            RetryWhenViewportReady();
        }

        if (frame is not null && viewport is { } v)
        {
            ProbeAnchorOnce(
                frame,
                new SurfaceCarrierFrame(v.OriginX, v.OriginY, v.WidthDip, v.HeightDip, v.Dpi),
                v.ControlRect,
                fallbackUsed: false);
        }
        return sample;
    }

    /// <summary>
    /// 无环境帧时的「仅指针」光态（显式豁免开关打开才产出）。
    /// <para>指针位置对 CSS 无意义（圆心由页面 <c>--sl-pointer-x/y</c> 覆盖），这里只给存在性 + 半径/权重，
    /// 峰值仍由 <see cref="SurfaceLightPointer.Apply"/> 的同一套公式计算，环境层保持 <c>HasValue=false</c>。</para>
    /// </summary>
    private static SurfaceLightState? PointerOnlySample(ViewportFrame? viewport)
    {
        if (!SurfaceLightPointer.HtmlLocalRead) return null;
        var coverage = viewport is { } v
            ? SurfaceLightCoverage.FromHost(v.OriginX, v.OriginY, v.WidthDip, v.HeightDip)
            : ScreenCoverage(HostDpi());
        return ApplyPointerExistence(null, coverage);
    }

    /// <summary>有环境帧但指针成员未发布（HTML 区内被 WebView2 吞掉消息）时，用页面存在性样本补齐指针成员。</summary>
    private static SurfaceLightState? PointerExistenceSample(SurfaceLightFrame frame, SurfaceLightCoverage coverage)
        => ApplyPointerExistence(frame, coverage);

    /// <summary>HTML 采样覆盖区：宿主窗口（与 GDI/引擎同源）；无视口 ⇒ 退回帧覆盖区，仍无 ⇒ 虚拟屏。</summary>
    private static SurfaceLightCoverage ResolveSampleCoverage(SurfaceLightFrame? frame, ViewportFrame? viewport)
        => viewport is { } v
            ? SurfaceLightCoverage.FromHost(v.OriginX, v.OriginY, v.WidthDip, v.HeightDip)
            : frame?.Coverage ?? ScreenCoverage(HostDpi());

    private static SurfaceLightState? ApplyPointerExistence(SurfaceLightFrame? frame, SurfaceLightCoverage coverage)
    {
        if (coverage.Width <= 0 || coverage.Height <= 0) return null;
        // 页面本地读只负责「位置」：此处给覆盖区中心的「存在性」坐标，CSS 圆心由 --sl-pointer-x/y 覆盖。
        var pointer = new SurfacePointerState(coverage.Width * 0.5f, coverage.Height * 0.5f, true, 0);
        return SurfaceLightPointer.Apply(frame, coverage, UiScale.ContractDpi, pointer, coverage.Width, coverage.Height);
    }

    /// <summary>虚拟屏 → DIP 覆盖区（与光泵同一换算：96/dpi 缩放）。</summary>
    private static SurfaceLightCoverage ScreenCoverage(int dpi)
    {
        var screen = System.Windows.Forms.SystemInformation.VirtualScreen;
        var scale = UiScale.FromDpi(dpi).InverseScale;
        return SurfaceLightCoverage.FromHost(
            screen.X * scale, screen.Y * scale, screen.Width * scale, screen.Height * scale);
    }

    /// <summary>光场端口状态（一次性降级诊断的事实面：区分「引擎未注册」与「已注册未出帧」）。</summary>
    private static string DescribeLightPort()
    {
        var port = FrontEndDriven.WinForms.Paint.Ports.WinFormsSurfacePorts.Engine;
        if (port is null) return "engineRegistered=False, port=absent";

        var status = port.Status;
        return $"engineRegistered={status.Readiness != PortReadiness.Missing}, readiness={status.Readiness}"
            + $", reason={(string.IsNullOrEmpty(status.Reason) ? "-" : status.Reason)}";
    }

    /// <summary>
    /// 光帧缺失原因码的统一细分：只有基础码 <c>engine-frame-unavailable</c> 会被拆成
    /// <c>light-engine-not-started</c>（光引擎会话未进入 Running/Blocked）与 <c>light-engine-frame-not-published</c>（会话在跑但本窗口没拿到帧）。
    /// <para>其他原因码（如 <c>light-stale</c>）原样透传；寄存器探测失败时保留基础码 —— 不把探测失败伪造成「没起来」。</para>
    /// <para>前缀 <c>light-engine-</c> 是归因声明：本通道的「engine」指**光采样引擎会话**，与帧合成行
    /// <c>engineReady</c>（合成后端可用性）不是同一事实；同前缀并列会让两个相反结论在同一秒互相否定。</para>
    /// </summary>
    private static string ResolveFrameUnavailableReason(string baseReason)
    {
        if (!string.Equals(baseReason, "engine-frame-unavailable", StringComparison.Ordinal)) return baseReason;
        try
        {
            var registry = Share.Registry.RegistryCoordinator.Registry;
            if (!registry.TryGetDelegate("Engine_SessionState", out var function) || function is not Func<string> state)
            {
                return "light-engine-not-started";
            }

            var text = state() ?? string.Empty;
            var started = text.IndexOf("Running", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("Blocked", StringComparison.OrdinalIgnoreCase) >= 0;
            return started ? "light-engine-frame-not-published" : "light-engine-not-started";
        }
        catch (Exception)
        {
            return baseReason;
        }
    }

    /// <summary>WebView 视口在屏幕上的位置（DIP）与客户区屏幕矩形（诊断用）。</summary>
    private readonly record struct ViewportFrame(
        float OriginX, float OriginY, float WidthDip, float HeightDip, string ControlRect, int Dpi);

    /// <summary>
    /// 解析 WebView 控件客户区原点；控件未就绪（未注入/未建句柄/已释放）⇒ null（本帧退回未换算锚点）。
    /// <para><paramref name="code"/> 为**稳定原因码**（一次性诊断按它去重，保证每种原因一条），
    /// <paramref name="detail"/> 为该次失败的结构事实（可见性/尺寸/异常类型）。</para>
    /// </summary>
    private static ViewportFrame? TryViewportFrame(out string code, out string detail)
    {
        code = "viewport-unknown";
        detail = string.Empty;
        try
        {
            var viewer = Host.ResolveViewer(Host.PrimaryViewerName);
            if (viewer is null)
            {
                code = "viewport-viewer-null";
                detail = "控件尚未注册（本帧未解析到；有界重试链稍后重取）：" + Host.PrimaryViewerName;
                return null;
            }
            if (viewer.IsDisposed)
            {
                code = "viewport-viewer-disposed";
                detail = "控件已释放";
                return null;
            }
            if (!viewer.IsHandleCreated)
            {
                code = "viewport-viewer-no-handle";
                detail = "控件句柄未创建";
                return null;
            }
            // 句柄已建 ≠ 视口已就绪：控件刚创建、尚未被布局时会有默认小矩形（实测 184×58），
            // 此时换算出的原点不是最终客户区，必须等布局落定再取（否则探针会把「未布局」当结论）。
            var client = viewer.ClientSize;
            if (!viewer.Visible || client.Width < 200 || client.Height < 100)
            {
                code = "viewport-layout-pending";
                detail = $"visible={viewer.Visible}, {client.Width}x{client.Height}px";
                return null;
            }
            var carrier = SurfaceLightCarrierOrigin.Of(viewer);
            var rect = viewer.RectangleToScreen(viewer.ClientRectangle);
            code = "ok";
            return new ViewportFrame(
                carrier.ScreenXDip,
                carrier.ScreenYDip,
                carrier.WidthDip,
                carrier.HeightDip,
                $"{rect.X},{rect.Y},{rect.Width},{rect.Height}px",
                carrier.Dpi);
        }
        catch (Exception ex)
        {
            // 控件跨线程/句柄竞态：本帧不换算，下一帧（光帧每秒重投影）再试。
            code = "viewport-exception";
            detail = ex.GetType().Name + ":" + ex.Message;
            return null;
        }
    }

    /// <summary>
    /// 视口就绪后重试一次：装配/首帧投影可能早于 WebView 布局落定，此时 <see cref="TryViewportFrame"/> 返回 null；
    /// 旧实现之后没有任何重试。
    /// <para>
    /// 这里起一次性有界重试链，每拍重新 <see cref="Rebind"/>；探针门闩保证只成功记录一次。
    /// 定时器必须活在带消息循环的线程上：投影可能来自后台渲染线程，故先 BeginInvoke 回 UI 线程。
    /// </para>
    /// </summary>
    private static void RetryWhenViewportReady()
    {
        if (Volatile.Read(ref _anchorProbeWritten) == 1) return;
        if (Interlocked.CompareExchange(ref _viewportRetryStarted, 1, 0) == 1) return;

        HtmlViewer? viewer;
        try
        {
            viewer = Host.ResolveViewer(Host.PrimaryViewerName);
        }
        catch (Exception)
        {
            viewer = null;
        }

        // 尚无控件可挂靠：放开门闩，交给后续光帧变更（OnLightChanged → Rebind）继续机会式重试。
        if (viewer is null || viewer.IsDisposed || !viewer.IsHandleCreated)
        {
            FinishViewportRetry();
            return;
        }

        _viewportRetryViewerId = viewer.InstanceId;
        try
        {
            viewer.BeginInvoke(new Action(ArmViewportRetry));
        }
        catch (Exception)
        {
            FinishViewportRetry();
        }
    }

    /// <summary>在 UI 线程上建一次性重试定时器；成功（探针已写）或预算耗尽即自行停表。</summary>
    private static void ArmViewportRetry()
    {
        if (Volatile.Read(ref _anchorProbeWritten) == 1)
        {
            FinishViewportRetry();
            return;
        }

        var timer = new System.Windows.Forms.Timer { Interval = 250 };
        _viewportRetryTimer = timer;
        timer.Tick += (_, _) =>
        {
            if (Volatile.Read(ref _anchorProbeWritten) == 1
                || Interlocked.Increment(ref _viewportRetryAttempts) >= ViewportRetryLimit)
            {
                FinishViewportRetry();
                return;
            }

            Rebind();
            // Rebind 内探针成功即结束；不能等下一拍才释放重试门闩。
            if (Volatile.Read(ref _anchorProbeWritten) == 1) FinishViewportRetry();
        };
        timer.Start();
    }

    /// <summary>
    /// 一次性坐标诊断：虚拟屏、控件屏幕矩形、实际播出的锚点各打印一次。
    /// 未布版的控件（尺寸门限内）不占位，避免把「未换算」的数当成结论。
    /// </summary>
    private static void ProbeAnchorOnce(
        SurfaceLightFrame frame, SurfaceCarrierFrame carrier, string controlRect, bool fallbackUsed)
    {
        if (Volatile.Read(ref _anchorProbeWritten) == 1) return;
        // 未布版的控件（默认小矩形 184×48）不占位：与推送侧的尺寸门限同一判据。
        if (carrier.WidthDip < 200f || carrier.HeightDip < 100f) return;
        if (Interlocked.Exchange(ref _anchorProbeWritten, 1) == 1) return;
        var screen = System.Windows.Forms.SystemInformation.VirtualScreen;
        var coverage = frame.Coverage;
        // 锚点与局部坐标分开记录：world 是帧级世界坐标，local 由唯一换算入口投影得出，
        // 避免「样本已被减过原点」的值被当成世界坐标（双重减法隐患）。
        var local = SurfaceLightCarrierProjection.Project(frame.Anchor, carrier);
        SkinDiagnostics.RecordAnchorProbe(
            FormattableString.Invariant($"{screen.X},{screen.Y},{screen.Width},{screen.Height}px"),
            FormattableString.Invariant($"{controlRect}@dpi{carrier.Dpi}"),
            FormattableString.Invariant($"coverage={coverage.X},{coverage.Y},{coverage.Width},{coverage.Height}dip")
            + FormattableString.Invariant($" world={frame.Anchor.X:F1},{frame.Anchor.Y:F1} local={local.X:F1},{local.Y:F1}")
            + $" frame={(fallbackUsed ? "default" : "engine")}");
    }

    /// <summary>宿主实际 DPI（默认帧 coverage 的换算依据）：存活 viewer → 解析器已知控件 → 屏幕 DC → 96 兜底。</summary>
    private static int HostDpi()
    {
        foreach (var viewer in HtmlViewerLiveRegistry.Snapshot())
        {
            if (!viewer.IsDisposed && viewer.DeviceDpi > 0) return viewer.DeviceDpi;
        }

        try
        {
            foreach (var name in Host.ViewerNames)
            {
                var viewer = Host.ResolveViewer(name);
                if (viewer is { IsDisposed: false } && viewer.DeviceDpi > 0) return viewer.DeviceDpi;
            }
        }
        catch (Exception)
        {
            // 解析器未就绪：继续走屏幕 DC 兜底。
        }

        try
        {
            using var graphics = System.Drawing.Graphics.FromHwnd(IntPtr.Zero);
            var dpi = (int)Math.Round(graphics.DpiX);
            return dpi > 0 ? dpi : 96;
        }
        catch (Exception)
        {
            return 96;
        }
    }

    /// <summary>
    /// 把逐载体锚点推给所有已渲染页面：每个 viewer 用自己的客户区原点换算，值未变不触 DOM。
    /// <para>共享 CSS 模块已删除全局 --sl-anchor-x/y，本方法是这些变量的唯一发布点。</para>
    /// </summary>
    private static void PushAnchorToRenderedPages()
    {
        foreach (var viewer in HtmlViewerLiveRegistry.Snapshot())
        {
            try
            {
                if (viewer.IsDisposed || !viewer.IsHandleCreated) continue;
                if (viewer.InvokeRequired)
                {
                    viewer.BeginInvoke(new Action(() => PushOneOnUi(viewer)));
                    continue;
                }

                PushOneOnUi(viewer);
            }
            catch (Exception ex)
            {
                SkinDiagnostics.RecordLightPush(
                    ViewerLabel(viewer), viewer.InstanceId, string.Empty, string.Empty,
                    "exception:" + ex.GetType().Name, inside: false, landed: false);
            }
        }

        AssertDistinctAnchors();
    }

    /// <summary>
    /// 多 viewer 独立性断言：同窗口内两个 viewer 的本地锚点值不得完全相同
    /// （除非两者视口原点也相同）。只记账不抛；每签名一次。
    /// </summary>
    private static void AssertDistinctAnchors()
    {
        if (_pushedAnchor.Count < 2) return;

        var seen = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var pair in _pushedAnchor)
        {
            if (seen.TryGetValue(pair.Value, out var first) && first != pair.Key)
            {
                if (_anchorCollisionLogged.TryAdd(pair.Value, 0))
                {
                    FrontEndDriven.Diagnostics.FrontEndDrivenLog.Log("surface-anchor-collision", new
                    {
                        signature = pair.Value,
                        first = first.ToString(),
                        second = pair.Key.ToString(),
                    });
                }

                continue;
            }

            seen[pair.Value] = pair.Key;
        }
    }

    /// <summary>UI 线程上的单 viewer 推送：单一换算入口 + 值变化门闩 + 可观测失败。</summary>
    private static void PushOneOnUi(HtmlViewer viewer)
    {
        try
        {
            if (viewer.IsDisposed || !viewer.IsHandleCreated) return;
            // 显式豁免（默认关闭）：仅 light_pointer_html_local=1 时，页面内只读鼠标位置。
            // 光数学/发布仍由 C# 单源；关闭时这里不执行任何脚本，也不生成 --sl-pointer-*。
            EnsurePointerLocalScript(viewer);
            var carrier = SurfaceLightCarrierOrigin.Of(viewer);
            // 未布局的控件（默认小矩形）不推：否则会把“还没布局”记成越界。
            if (carrier.WidthDip < 200f || carrier.HeightDip < 100f) return;
            // 无帧 ⇒ 不推送锚点（不伪造太阳）；每 viewer 记一次原因码。
            var read = SurfaceLightReader.Read();
            if (read.Frame is null)
            {
                // CSS 侧此时回退到页面中心（50%/30%）；回退可见化，每 viewer 一次。
                // 该 viewer 的「原因码 + 上下文」只在这里播报一次（不再另记一条同因诊断）。
                // CSS 侧此时回退到页面中心（50%/30%）；回退可见化由形状签名闸承载（同因 60s 心跳）。
                // 该 viewer 的「原因码 + 上下文」在这里播报（去重键 = viewer + 原因码，不再永久静默）。
                // 回退可见化：锚点终态并入帧事实账（原因码 + 上下文一次输出），不再单独逐 viewer 落行。
                var reason = ResolveFrameUnavailableReason(read.Reason);
                if (_unboundLogged.TryAdd(viewer.InstanceId, 0))
                    SkinDiagnostics.RecordAnchorUnbound(reason);

                return;
            }

            var frame = read.Frame;
            var local = SurfaceLightCarrierProjection.Project(frame.Anchor, carrier);

            // 消费前策略门：投影保持「只算不夹取」的纯函数契约（有测试保护）。
            // 锚点是**屏幕级世界光源**，落在某个 viewer 之外是常态（多 viewer 不可能同时包含同一点）；
            // 越界只记账，不拒绝推送——CSS 的径向光完全可以从元素外部照射，拒绝会让所有页面永远退回页面中心。
            // 只有非有限值（NaN/∞）才是真正的坏输入，必须拒绝。
            if (!float.IsFinite(local.X) || !float.IsFinite(local.Y))
            {
                var label = ViewerLabel(viewer);
                SkinDiagnostics.RecordLightPush(
                    label, viewer.InstanceId, string.Empty, "non-finite-anchor",
                    "rejected-before-push", inside: false, landed: false);
                _pushedAnchor.TryRemove(viewer.InstanceId, out _);
                return;
            }

            var dispatch = DispatchGate.GuardBoundary(local, local.Inside, allowOutOfBounds: true);
            if (dispatch.Decision == DispatchDecision.Reject)
            {
                var label = ViewerLabel(viewer);
                SkinDiagnostics.RecordCarrierOutOfBounds("html:" + label, local.OutOfBoundsDetail);
                SkinDiagnostics.RecordLightPush(
                    label, viewer.InstanceId, string.Empty, dispatch.Reason,
                    "rejected-before-push", inside: false, landed: false);
                // 本帧没有推送，不得留下占位阻止后续帧重试。
                _pushedAnchor.TryRemove(viewer.InstanceId, out _);
                return;
            }

            // 探针的稳定性键只用尺寸/DPI：窗口移动不应让探针重新计时。
            ProbeAnchorOnce(
                frame, carrier,
                FormattableString.Invariant($"{carrier.WidthDip:F0}x{carrier.HeightDip:F0}@{carrier.Dpi}"),
                fallbackUsed: false);
            var signature = FormattableString.Invariant($"{local.X:F1},{local.Y:F1}");

            string previous = string.Empty;
            if (_pushedAnchor.TryGetValue(viewer.InstanceId, out var cached))
            {
                if (cached == signature) return; // 值未变：不碰 DOM
                previous = cached;
            }

            // 先占位，避免同一秒内重入重复推送；失败时 PushAsync 会移除以便下一帧重试。
            _pushedAnchor[viewer.InstanceId] = signature;
            var x = FormattableString.Invariant($"{local.X:F1}");
            var y = FormattableString.Invariant($"{local.Y:F1}");
            var js = "(()=>{const d=document.documentElement;"
                + "const z=(window.visualViewport&&window.visualViewport.scale)||1;"
                + "const inv=1/z;d.style.setProperty('--sl-zoom-inv',inv+'');"
                + "const ox=d.style.getPropertyValue('--sl-anchor-x');"
                + "const oy=d.style.getPropertyValue('--sl-anchor-y');"
                + "d.style.setProperty('--sl-anchor-x',(" + x + "*inv)+'px');"
                + "d.style.setProperty('--sl-anchor-y',(" + y + "*inv)+'px');"
                + "return JSON.stringify({ox:ox,oy:oy,x:d.style.getPropertyValue('--sl-anchor-x'),"
                + "y:d.style.getPropertyValue('--sl-anchor-y'),zoom:z});})()";

            _ = PushAsync(viewer, ViewerLabel(viewer), previous, signature, carrier, frame.Anchor, local, js);
        }
        catch (Exception ex)
        {
            _pushedAnchor.TryRemove(viewer.InstanceId, out _);
            SkinDiagnostics.RecordLightPush(
                ViewerLabel(viewer), viewer.InstanceId, string.Empty, string.Empty,
                "exception:" + ex.GetType().Name, inside: false, landed: false);
        }
    }

    private static async Task PushAsync(
        HtmlViewer viewer,
        string label,
        string oldValue,
        string newValue,
        SurfaceCarrierFrame carrier,
        SurfaceLightAnchor world,
        SurfaceLightCarrierPoint local,
        string js)
    {
        try
        {
            var page = await ((IHtmlChannel)viewer).ExecuteScriptAsync(js).ConfigureAwait(false);
            if (string.IsNullOrEmpty(page) || page == "null")
            {
                throw new InvalidOperationException("empty-execute-result");
            }

            // 只在「该 viewer 记录过的值」真正变化时落事件：整页重写后的同值重推不落事件，
            // 否则日志页自身重写会与推送事件形成自激刷新。
            var changedSinceLogged = !_loggedAnchor.TryGetValue(viewer.InstanceId, out var logged)
                || !string.Equals(logged, newValue, StringComparison.Ordinal);
            var inside = local.Inside;
            SkinDiagnostics.RecordCarrierProjection("html:" + label, world, carrier, local);
            if (!inside)
            {
                // 越界不是成功：先把越界事实记下，再让推送记录的 ok=false 承载它（NoSilentOutlet）。
                SkinDiagnostics.RecordCarrierOutOfBounds("html:" + label, local.OutOfBoundsDetail);
            }
            if (changedSinceLogged)
            {
                // inside 只由本侧唯一换算入口判定（不受页面实现差异影响）；landed=脚本返回非空（上方已校验）。
                SkinDiagnostics.RecordLightPush(label, viewer.InstanceId, oldValue, newValue, page, inside, landed: true);
                _loggedAnchor[viewer.InstanceId] = newValue;
            }
        }
        catch (Exception ex)
        {
            _pushedAnchor.TryRemove(viewer.InstanceId, out _);
            SkinDiagnostics.RecordLightPush(
                label, viewer.InstanceId, oldValue, newValue,
                "exception:" + ex.GetType().Name, inside: false, landed: false);
        }
    }

    private static string ViewerLabel(HtmlViewer viewer)
        => string.IsNullOrEmpty(viewer.Name) ? "viewer-" + viewer.InstanceId : viewer.Name;

    /// <summary>整页导航后 inline 锚点已丢失：清该实例缓存并立即重推。</summary>
    private static void OnViewerContentWritten(HtmlViewer viewer)
    {
        var id = viewer.InstanceId;
        _pushedAnchor.TryRemove(id, out _);
        _pointerLocalScript.TryRemove(id, out _);
        // 整页重写会重建表头 ⇒ 主题 style 节点也丢了；清签名缓存后按最近一次绑定文本重推。
        _pushedTheme.TryRemove(id, out _);
        _pushedTokens.TryRemove(id, out _);
        _loggedAnchor.TryRemove(id, out _);
        _unboundLogged.TryRemove(id, out _);
        _resampleDone.TryRemove(id, out _);
        _themeFrameCommits.TryRemove(id, out _);
        EnsurePointerLocalScript(viewer);
        PushAnchorToRenderedPages();
        PushThemeToRenderedPages();
    }

    /// <summary>
    /// HTML 本地读指针的**唯一注入点**（显式豁免；开关 = <c>light_pointer_html_local</c>，声明默认开启，
    /// 置 0 即完全回滚：不注入脚本、不生成 <c>--sl-pointer-*</c>）。
    /// <para>只写 <c>--sl-pointer-x/y</c>（CSS px = DIP@96，zoom=1）；半径/颜色/衰减全部来自 C# 静态 CSS，
    /// 页面内不做任何光数学。关闭时不注册监听，也不生成指针变量（无隐形旁路）。</para>
    /// </summary>
    private static void EnsurePointerLocalScript(HtmlViewer viewer)
    {
        if (!SurfaceLightPointer.HtmlLocalRead)
        {
            // 用户关掉「鼠标光源」：已注入的页面监听必须真正移除，否则 --sl-pointer-x/y 仍被写
            // （虽无 CSS 消费，但属于隐形旁路）。停止脚本幂等，只对记录过的实例执行一次。
            if (_pointerLocalScript.TryRemove(viewer.InstanceId, out _))
                _ = ExecutePointerStopScriptAsync(viewer);
            return;
        }

        if (!_pointerLocalScript.TryAdd(viewer.InstanceId, 0)) return;
        _ = ExecutePointerLocalScriptAsync(viewer);
    }

    private static async Task ExecutePointerStopScriptAsync(HtmlViewer viewer)
    {
        const string js =
            "(()=>{try{if(window.__slPointerLocalStop)window.__slPointerLocalStop();return 'stopped';}"
            + "catch(e){return 'error:'+e;}})()";
        try
        {
            await ((IHtmlChannel)viewer).ExecuteScriptAsync(js).ConfigureAwait(false);
        }
        catch
        {
            // 页面尚未就绪/导航中：恢复记录，下一次锚点推送重试。
            _pointerLocalScript.TryAdd(viewer.InstanceId, 0);
        }
    }

    private static async Task ExecutePointerLocalScriptAsync(HtmlViewer viewer)
    {
        const string js =
            "(()=>{if(window.__slPointerLocal)return 'already';"
            + "const root=document.documentElement;let last=0;"
            + "const set=(x,y)=>{root.style.setProperty('--sl-pointer-x',x+'px');"
            + "root.style.setProperty('--sl-pointer-y',y+'px');};"
            + "const onMove=e=>{const t=performance.now();"
            + "if(t-last<33)return;last=t;set(e.clientX,e.clientY);};"
            + "const onLeave=()=>set(-100000,-100000);"
            + "document.addEventListener('mousemove',onMove,{passive:true});"
            + "document.addEventListener('mouseleave',onLeave,{passive:true});"
            + "window.__slPointerLocal=true;"
            // 关闭开关时的唯一停用入口：解绑监听并清掉位置变量（不留变量写入旁路）。
            + "window.__slPointerLocalStop=()=>{document.removeEventListener('mousemove',onMove);"
            + "document.removeEventListener('mouseleave',onLeave);"
            + "root.style.removeProperty('--sl-pointer-x');"
            + "root.style.removeProperty('--sl-pointer-y');"
            + "window.__slPointerLocal=false;delete window.__slPointerLocalStop;};"
            + "return 'installed';})()";
        try
        {
            await ((IHtmlChannel)viewer).ExecuteScriptAsync(js).ConfigureAwait(false);
        }
        catch
        {
            // 页面尚未就绪/导航中：移除门闩，下一次锚点推送重试。
            _pointerLocalScript.TryRemove(viewer.InstanceId, out _);
        }
    }
}
