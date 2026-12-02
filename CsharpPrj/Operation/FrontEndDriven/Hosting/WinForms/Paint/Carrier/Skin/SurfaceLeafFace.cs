#nullable enable

using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows.Forms;
using FrontEndDriven.WinForms.Paint.Carrier.Adapter;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using FrontEndDriven.WinForms.Paint.Carrier.Present;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Carrier;
using Share.SurfacePaint.Compat;
using Share.SurfacePaint.Hosting;
using Share.SurfacePaint.Materials;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Carrier.Skin;

/// <summary>
/// 自绘叶子（Button/CheckBox）的背景面：把**同代整窗合成切片**贴到控件
/// <see cref="Control.BackgroundImage"/>，原生控件负责在其上绘制文字/勾选。
/// <para>为什么用 BackgroundImage：WinForms 子 HWND 的 Paint 事件在原生 OnPaint **之后**触发，
/// 在事件里落笔会盖掉控件自己画的文字；BackgroundImage 由控件在文字之前绘制，是唯一
/// 「不改控件类型 + 文字仍单写者」的真像素路径。</para>
/// <para>像素来源**唯一** = 整窗合成切片（声明 <c>surface=surface</c> 的语义）。切片已包含页场/父卡面/本卡玻璃，
/// 因此底色不再需要 A=255 下界；代次落后时必须拒绝贴片（残影的唯一来源）。</para>
/// <para><b>判据</b>：是否在跑只看 <see cref="Snapshot"/>（Applied 与其余出口的比值），不看「处理器已挂」。</para>
/// </summary>
internal static class SurfaceLeafFace
{
    private static readonly ConditionalWeakTable<Control, LeafCache> Caches = new();

    /// <summary>切片构建失败（每控件一条；成功重建后重新武装）。</summary>
    private static readonly PerControlOnce<Control> SliceFailureLogged = new();

    /// <summary>状态兜底图构建失败（每控件一条；成功后重新武装）。</summary>
    private static readonly PerControlOnce<Control> FallbackFailureLogged = new();

    private static long _applied;
    private static long _noSnapshot;
    private static long _noComposite;
    private static long _stale;
    private static long _outOfBounds;
    private static long _outletUnknown;
    private static long _sizeDrift;
    private static long _keyMissing;

    /// <summary>
    /// 叶子路径计数（进程级累计）：applied / no-snapshot / no-composite / stale / out-of-bounds / outlet-unknown。
    /// <para>判据（D2/E9）：<c>NoComposite</c> 持续增长而 <c>Applied</c> 恒 0 ⇒ 整窗合成未接管；
    /// <c>Stale</c> 增长 ⇒ 切片代次落后（残影风险，B2 守卫生效）。否定结果必须有自己的载体。</para>
    /// </summary>
    public static (long Applied, long NoSnapshot, long NoComposite, long Stale, long OutOfBounds, long OutletUnknown) Snapshot()
        => (Interlocked.Read(ref _applied), Interlocked.Read(ref _noSnapshot), Interlocked.Read(ref _noComposite),
            Interlocked.Read(ref _stale), Interlocked.Read(ref _outOfBounds), Interlocked.Read(ref _outletUnknown));

    /// <summary>
    /// 几何守卫计数：<c>SizeDrift</c> = 已发布几何的尺寸 ≠ 控件当前尺寸（旧切片刻度不符，拒贴）；
    /// <c>KeyMissing</c> = 该控件不在已发布几何里（退回当前矩形裁剪，首帧/非卡控件）。
    /// </summary>
    internal static (long SizeDrift, long KeyMissing) GeometryGuardCounts()
        => (Interlocked.Read(ref _sizeDrift), Interlocked.Read(ref _keyMissing));

    /// <summary>把本控件区域的**同代整窗合成切片**贴成背景图（同代同尺寸不重复分配）。</summary>
    /// <param name="control">目标控件（Button/CheckBox）。</param>
    internal static bool Apply(Control control)
    {
        if (control.IsDisposed) return false;
        // 写者守卫（INV-1）：只有 ComposerSlice 才贴切片；其余写者不写像素。
        var plan = SurfacePixelPlanRules.Of(control);
        if (plan.Writer != SurfaceWriterKind.Composer) return false;
        var form = control.FindForm();
        if (form is null) return false;

        // 本地状态（hover/press）是叶子自己的像素输入：同一代切片换态也必须重建，
        // 因此状态 id 是缓存键的一部分（与整窗合成是否换代无关）。
        var state = WinFormsStateChannel.CellOf(control).Current;
        var stateId = StateIdOf(state);

        var lookup = SurfaceRefreshHost.LookupSnapshot(form);
        if (lookup.Snapshot is not { } snapshot)
        {
            Interlocked.Increment(ref _noSnapshot);
            if (TryApplyBackdrop(control, state, stateId, out _)) return true;
            if (!HasRetainedImage(control)) ClearPixelSource(control);
            return false;
        }

        // 像素来源**唯一** = 同代整窗合成切片（声明 surface=surface 的语义；不读卡表、不设第二来源）。
        if (!SurfacePresentHost.TryGetComposite(form, out var composite, out var compositeGeneration)
            || composite is null)
        {
            // 像素纪律（与 SurfacePresentHost.TryPaintComposed 的「贴最后一张好帧」同口径）：
            // 本拍没有合成图 ⇒ 停在上一张已知正确的切片；只有从未贴过图时才退到页底色。
            // 旧实现在此无条件清图，于是「合成缺失 → 页色块 → 合成恢复 → 切片」在屏上表现为闪一下实心块。
            // 现在先取**下方真实像素**（父级/页场/下层控件）；采样不可用才停在上一次已知正确图。
            Interlocked.Increment(ref _noComposite);
            if (TryApplyBackdrop(control, state, stateId, out _)) return true;
            if (!HasRetainedImage(control)) ClearPixelSource(control);
            return false;
        }

        // 代次守卫（B2）：落后一代 = 上一拍几何/内容的像素，不得当本拍切片贴。
        // 但与整窗贴片同口径：**保留上一张已知正确的图**（它锚在旧发布矩形上，控件位移后仍对得上），
        // 只有从未贴过图时才退到页底色——清图会让每次换代闪一次实心块。
        if (compositeGeneration != snapshot.Generation)
        {
            Interlocked.Increment(ref _stale);
            SurfacePresentHost.NoteStaleSliceReject();
            if (TryApplyBackdrop(control, state, stateId, out _)) return true;
            if (HasRetainedImage(control)) return false;
            ClearPixelSource(control);
            return false;
        }

        var width = Math.Max(1, control.ClientSize.Width);
        var height = Math.Max(1, control.ClientSize.Height);

        // 切片原点**只取已发布几何**：控件当前屏幕矩形可能在合成之后被布局移动，
        // 用当前矩形去旧图上裁就会取到相邻区域（透明按钮错位的结构性成因）。
        Rectangle source;
        if (SurfacePresentHost.TryGetPublishedCard(form, SurfaceAmbient.IdOf(control), out var published)
            && !published.IsEmpty)
        {
            if (published.Width != width || published.Height != height)
            {
                // 尺寸已变：该几何对应的面按旧尺寸烘焙，贴上去就是「整体平移半个尺寸差」的错位。
                Interlocked.Increment(ref _sizeDrift);
                if (TryApplyBackdrop(control, state, stateId, out _)) return true;
                ClearPixelSource(control);
                return false;
            }

            source = published;
        }
        else
        {
            // 未发布该键（首帧 / 非卡控件）：**禁止猜测切片原点**。
            // 用「当前屏幕矩形」去旧合成图上裁，取到的是相邻区域（父卡/页场像素）——这正是
            // 「按钮矩形里出现完整背景、看不到按钮」的结构性成因：裁到的不是它自己的像素。
            // 出口：本拍不贴；已有上一张已知正确切片则停住，从未贴过才退页色。
            Interlocked.Increment(ref _keyMissing);
            if (TryApplyBackdrop(control, state, stateId, out _)) return true;
            if (!HasRetainedImage(control)) ClearPixelSource(control);
            return false;
        }

        var clipped = Rectangle.Intersect(source, new Rectangle(Point.Empty, composite.Size));
        if (clipped.Width <= 0 || clipped.Height <= 0)
        {
            // 与 no-composite/stale 同一出口：本拍无可用切片 ⇒ 停住上一张已知正确图，不清空。
            Interlocked.Increment(ref _outOfBounds);
            if (TryApplyBackdrop(control, state, stateId, out _)) return true;
            if (!HasRetainedImage(control)) ClearPixelSource(control);
            return false;
        }

        // 布局模式恒为 None：切片与客户区同尺寸，拉伸只会把几何差放大成可见错位。
        if (control.BackgroundImageLayout != ImageLayout.None)
            control.BackgroundImageLayout = ImageLayout.None;

        var cache = Caches.GetValue(control, static _ => new LeafCache());
        if (cache.Image is not null
            && cache.Generation == snapshot.Generation
            && cache.Source == source
            && cache.Width == width
            && cache.Height == height
            && string.Equals(cache.StateId, stateId, StringComparison.Ordinal))
        {
            return true;
        }

        Bitmap? image = null;
        try
        {
            image = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            using var graphics = Graphics.FromImage(image);
            graphics.Clear(Color.Transparent);
            // 源裁到合成图后，目标侧按同一偏移落笔：切片始终锚在「发布几何的左上角」。
            graphics.DrawImage(
                composite,
                new Rectangle(clipped.X - source.X, clipped.Y - source.Y, clipped.Width, clipped.Height),
                clipped,
                GraphicsUnit.Pixel);
            // 整窗合成图不含原生下层控件：把目标**下方**的真实控件像素补进来（上层/自身不采）。
            WinFormsSurfaceBackdropSampler.OverlayBelow(control, graphics);
            // 状态墨在**同一张切片**上落笔：圆角/阴影由 alpha 遮罩自然保留。
            ApplyStateInk(image, state);
        }
        catch (Exception ex)
        {
            image?.Dispose();
            // NoSilentOutlet：切片构建失败必须可归因（否则表现为「按钮变空白」且日志无痕）。
            if (SliceFailureLogged.TryMark(control))
            {
                FrontEndDriven.Diagnostics.FrontEndDrivenLog.Log("SurfaceLeafFace_slice_failed", new
                {
                    type = control.GetType().Name,
                    control = control.Name,
                    generation = snapshot.Generation,
                    reason = "slice-build-failed",
                    exception = ex.ToString(),
                });
            }

            ClearPixelSource(control);
            return false;
        }

        var previous = cache.Image;
        cache.Image = image;
        cache.Generation = snapshot.Generation;
        cache.Source = source;
        cache.Width = width;
        cache.Height = height;
        cache.StateId = stateId;

        control.BackgroundImage = image;
        previous?.Dispose();
        SliceFailureLogged.Forget(control);
        Interlocked.Increment(ref _applied);
        return true;
    }

    /// <summary>采样代次（-2 = 来自下方真实像素，不是整窗合成代次）。</summary>
    private const long BackdropSampleGeneration = -2;

    /// <summary>
    /// 合成切片不可用时，取目标**下方真实像素**（父级/页场/下层控件）直接成图。
    /// <para>与合成切片同一像素纪律：只落在目标客户区；状态墨仍叠在同一张图上。
    /// 采样失败返回 false，调用方再按「保留上一张已知正确图 / 清到页色」的既有出口处理。</para>
    /// </summary>
    /// <param name="control">目标控件。</param>
    /// <param name="state">本地状态。</param>
    /// <param name="stateId">状态 id（缓存第四维）。</param>
    /// <param name="reason">采样原因码。</param>
    private static bool TryApplyBackdrop(
        Control control, ResolvedVisualState state, string stateId, out string reason)
    {
        reason = string.Empty;
        var width = Math.Max(1, control.ClientSize.Width);
        var height = Math.Max(1, control.ClientSize.Height);
        var cache = Caches.GetValue(control, static _ => new LeafCache());
        if (cache.Image is not null
            && cache.Generation == BackdropSampleGeneration
            && cache.Width == width
            && cache.Height == height
            && string.Equals(cache.StateId, stateId, StringComparison.Ordinal))
        {
            return true;
        }

        if (!WinFormsSurfaceBackdropSampler.TryCapture(control, out var image, out reason) || image is null)
        {
            return false;
        }

        if (image.Width != width || image.Height != height)
        {
            image.Dispose();
            reason = "sample-size-mismatch";
            return false;
        }

        try
        {
            ApplyStateInk(image, state);
        }
        catch
        {
            image.Dispose();
            reason = "sample-ink-failed";
            return false;
        }

        var previous = cache.Image;
        cache.Image = image;
        cache.Generation = BackdropSampleGeneration;
        cache.Source = Rectangle.Empty;
        cache.Width = width;
        cache.Height = height;
        cache.StateId = stateId;

        control.BackgroundImageLayout = ImageLayout.None;
        control.BackgroundImage = image;
        previous?.Dispose();
        Interlocked.Increment(ref _applied);
        return true;
    }

    /// <summary>卸除时释放缓存图（幂等）。</summary>
    /// <param name="control">目标控件。</param>
    internal static void Reset(Control? control)
    {
        if (control is null) return;
        control.BackgroundImage = null;
        if (!Caches.TryGetValue(control, out var cache)) return;
        cache.Image?.Dispose();
        cache.Image = null;
        cache.Generation = -1;
        cache.Source = Rectangle.Empty;
        cache.Width = 0;
        cache.Height = 0;
        cache.StateId = string.Empty;
        Caches.Remove(control);
    }

    /// <summary>
    /// 是否已持有「上一张已知正确」的切片。
    /// <para>像素纪律：新图拿不到时停在它上面，而不是把像素来源置空——置空会把控件退成页色块，
    /// 恢复时再贴回去，屏上就是一次可见闪烁（且按钮矩形看起来「透出背景、没有按钮」）。</para>
    /// <para>与 <see cref="SurfacePresentHost.TryPaintComposed"/> 的既有口径一致：已接管后，
    /// 上一帧图是最后一张已知正确的像素，贴它永远优于留空。</para>
    /// </summary>
    private static bool HasRetainedImage(Control control)
        => Caches.TryGetValue(control, out var cache) && cache.Image is not null;

    /// <summary>
    /// 切片缺失/落后时**清掉像素来源**（不留上一代像素）。
    /// <para>**只在从未有过图时调用**（首帧）：一旦有过图，缺失拍必须停住（见 <see cref="HasRetainedImage"/>）。</para>
    /// <para>为什么仍要保留本方法：首帧无图可停，必须给出确定下界（页色）——否则控件在
    /// 「不自绘 + 无背景图」下会停在未初始化像素。</para>
    /// </summary>
    private static void ClearPixelSource(Control control)
    {
        control.BackgroundImage = null;
        if (Caches.TryGetValue(control, out var cache))
        {
            cache.Image?.Dispose();
            cache.Image = null;
            cache.Generation = -1;
            cache.Source = Rectangle.Empty;
            cache.Width = 0;
            cache.Height = 0;
            cache.StateId = string.Empty;
        }

        ApplyBackColor(control);
        // 切片缺席时仍有反馈：页色底 + 状态墨的最小底图（hover/press 不再依赖帧管线）。
        ApplyStateFallback(control);
    }

    /// <summary>
    /// 叶子底色（切片缺席时的确定下界）。取值优先级 = 背板采样 → 页底色。
    /// <para>**不得**取整窗合成图：切片缺失即「没有当前代像素」，采样旧图 = 残影。
    /// 切片可用时声明通常给出 Preserve ⇒ 本方法提前返回，不写底色。</para>
    /// </summary>
    private static void ApplyBackColor(Control control)
    {
        // 同一归属内写底色：写者已裁决为 ComposerSlice（Apply 的守卫），此处只复核，防未来新增调用点绕过。
        if (SurfacePixelPlanRules.Of(control).Writer != SurfaceWriterKind.Composer) return;

        // 写出口决策（唯一读取面）：合成切片拥有像素 ⇒ 本路径不写底色（写不透明色会把透明面涂实）。
        var decision = SkinDecorator.DecisionOf(control);
        if (decision is { Alpha: Ui.Vocabulary.UiAlphaHandling.Preserve, Outlet: Card.Contract.Plan.UiWriteOutlet.CompositeSlice })
        {
            return;
        }

        if (decision is null)
        {
            // 决策缺失 = 写者无声明依据：显式记账（每控件同原因只一条），禁静默按不透明落笔。
            if (OutletUnknownLogged.TryMark(control))
            {
                Interlocked.Increment(ref _outletUnknown);
                FrontEndDriven.Diagnostics.FrontEndDrivenLog.Log("surface_writer_outlet_unknown", new
                {
                    type = control.GetType().Name,
                    control = control.Name,
                    slot = SkinDecorator.SlotOf(control),
                    reason = "surface-decision-missing",
                });
            }
        }
        else if (decision.Alpha == Ui.Vocabulary.UiAlphaHandling.PrecompositeOpaque)
        {
            // 逐控件位图面/属性面结构上不接受 alpha：显式记账（每控件同原因只一条），像素仍按不透明落笔。
            SkinDecorator.NoteOpaqueOnly(control, decision);
        }

        // 背板采样（L1 磨砂）已删除：属性面/叶子底色只允许来自本帧数据面或页色端口。
        // 页色单源 = 窗口级端口优先（未建窗口态 ⇒ 进程端口）；未发布 ⇒ 保持现值（不读第二份材质目录/计划直读）。
        var windowState = SurfaceRefreshHost.StateOfControl(control);
        if (Share.SurfacePaint.PageColorSource.Resolve(windowState) is { } pageArgb)
        {
            var page = Color.FromArgb(unchecked((int)pageArgb));
            control.BackColor = Color.FromArgb(255, page.R, page.G, page.B);
        }
    }

    /// <summary>「写出口决策缺失」每控件只落一条（恢复后重新武装由状态重挂自然覆盖）。</summary>
    private static readonly PerControlOnce<Control> OutletUnknownLogged = new();

    /// <summary>状态 id（Idle ⇒ 空串）：作为切片缓存的第四维，换态即重建。</summary>
    private static string StateIdOf(ResolvedVisualState state)
        => state.HasState ? state.PrimaryId ?? state.Effective.ToString() : string.Empty;

    /// <summary>状态 → 叠加墨色（叶子与整窗共用 <see cref="VisualStateInk"/> 的同一组色值）。</summary>
    private static Color TintOf(ResolvedVisualState state)
        => state.Effective switch
        {
            VisualState.Pressed => VisualStateInk.PressOverlay,
            VisualState.Hover or VisualState.Focus or VisualState.Selected => VisualStateInk.HoverOverlay,
            _ => Color.Empty,
        };

    /// <summary>把状态墨叠进切片（按 alpha 遮罩；A=0 的卡面外不落墨）。</summary>
    private static void ApplyStateInk(Bitmap image, ResolvedVisualState state)
    {
        var tint = TintOf(state);
        if (tint.A == 0) return;
        SurfaceStateInkPainter.Apply(image, tint);
    }

    /// <summary>
    /// 切片不可用时的状态反馈：以当前页色为底生成一张不透明底图再叠墨。
    /// <para>这是「帧管线停摆时按钮仍能回应指针」的唯一兜底；Idle 时不做任何事（保留属性面/页色）。</para>
    /// </summary>
    private static void ApplyStateFallback(Control control)
    {
        var state = WinFormsStateChannel.CellOf(control).Current;
        var tint = TintOf(state);
        if (tint.A == 0) return;

        var width = Math.Max(1, control.ClientSize.Width);
        var height = Math.Max(1, control.ClientSize.Height);
        var stateId = StateIdOf(state);
        if (Caches.TryGetValue(control, out var existing)
            && existing.Image is not null
            && existing.Generation == -1
            && existing.Width == width
            && existing.Height == height
            && string.Equals(existing.StateId, stateId, StringComparison.Ordinal))
        {
            return;
        }

        Bitmap? image = null;
        try
        {
            image = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            using (var graphics = Graphics.FromImage(image))
            {
                var page = control.BackColor;
                graphics.Clear(Color.FromArgb(255, page.R, page.G, page.B));
            }

            SurfaceStateInkPainter.Apply(image, tint);
        }
        catch (Exception ex)
        {
            image?.Dispose();
            // NoSilentOutlet：状态兜底图失败也要可归因，否则 Idle 之外的反馈消失且无痕。
            if (FallbackFailureLogged.TryMark(control))
            {
                FrontEndDriven.Diagnostics.FrontEndDrivenLog.Log("SurfaceLeafFace_fallback_failed", new
                {
                    type = control.GetType().Name,
                    control = control.Name,
                    state = stateId,
                    reason = "fallback-face-build-failed",
                    exception = ex.ToString(),
                });
            }

            return;
        }

        var cache = Caches.GetValue(control, static _ => new LeafCache());
        var previous = cache.Image;
        cache.Image = image;
        cache.Generation = -1;
        cache.Source = Rectangle.Empty;
        cache.Width = width;
        cache.Height = height;
        cache.StateId = stateId;

        control.BackgroundImage = image;
        previous?.Dispose();
        FallbackFailureLogged.Forget(control);
    }

    private sealed class LeafCache
    {
        internal Bitmap? Image;
        internal long Generation = -1;

        /// <summary>本次切片在合成图里的源矩形（发布几何）。位置变了必须重裁，故它是键的一部分。</summary>
        internal Rectangle Source;

        internal int Width;
        internal int Height;

        /// <summary>切片生成时的本地状态 id（hover/press）；同代换态也必须重建。</summary>
        internal string StateId = string.Empty;
    }
}
