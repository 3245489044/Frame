#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using ContractFramework.Runtime;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.WinForms.Paint.Carrier.Diagnostics;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using FrontEndDriven.WinForms.Paint.Carrier.Present;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;
using FrontEndDriven.WinForms.Paint.Ports;
using MathematicalAlgorithms.Lighting;
using MathematicalAlgorithms.Surface;
using Modules.CapabilityResolution;
using Strategy.SurfaceHosting.Caching;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint;
using Share.SurfacePaint.Geometry;
using Share.SurfacePaint.Compat;
using Share.SurfacePaint.Hosting;
using Share.SurfacePaint.Materials;
using Strategy.SurfaceHosting;
using SurfacePaint.Contracts;
using UiBackend;
// 缺口判定的唯一实现已迁到 Materials；Compat 只留同名转发别名，此处显式取框架实现，避免两处同名歧义。
using SurfaceMaterialGap = Share.SurfacePaint.Materials.SurfaceMaterialGap;

namespace FrontEndDriven.WinForms.Paint.Carrier.Skin;

/// <summary>
/// 皮肤装饰器·绘制分部：绘制回调、外阴影带的画/擦、窗口帧采集、逐卡失效与三空间矩形换算。
/// <para>本分部是卡矩形三空间换算的唯一实现（<see cref="SpaceOf"/>）。</para>
/// </summary>
public static partial class SkinDecorator
{
    /// <summary>父画布上的外阴影带：只画控件矩形之外的那圈（同一父级只挂一个钩子，避免 N 次重画）。</summary>
    private static void PaintChildShadowOverflow(Control parent, PaintEventArgs e)
    {
        try
        {
            var form = parent.FindForm();
            if (form is null) return;
            // 四态查找（D1）：NoHost/NotProduced 都意味着「没有卡面可补」，显式返回；不再用 Empty 冒充空卡表。
            var lookup = SurfaceRefreshHost.LookupSnapshot(form);
            if (lookup.Snapshot is not { } snapshot) return;

            PaintShadowBands(parent, e.Graphics, snapshot.Cards, snapshot.OrderedKeys);
        }
        catch (Exception ex)
        {
            // 顶层兜底：绘制回调异常不得穿透 WinForms Paint / 触发 ThreadException。
            FrontEndDrivenLog.Log("SkinDecorator_paint_failed", new
            {
                type = parent.GetType().Name,
                control = parent.Name,
                material = (string?)null,
                exception = "shadow-overflow: " + ex,
            });
        }
    }

    /// <summary>
    /// 按卡面补外阴影带（绘制回调内的唯一循环）。
    /// <para>卡面缺失（<see cref="SurfaceCardFace.Face"/> 为 null / 已释放 / 零尺寸）⇒ 跳过该卡，
    /// 其余卡照常落笔：绘制回调里一次异常会中断整个父容器本次 Paint。</para>
    /// <para>顺序：落笔序 = 快照声明序（<see cref="SurfaceFrameSnapshot.OrderedKeys"/> 的排名），
    /// 不再按 <see cref="Control.ControlCollection"/> 的枚举序。band 与卡面属于同一次绘制，
    /// 两者顺序不同源就是「同一窗口两套叠放真源」的另一半（03 §2.2）。</para>
    /// </summary>
    /// <param name="parent">承载子控件的父画布。</param>
    /// <param name="graphics">父画布绘制面（已按父级坐标系）。</param>
    /// <param name="cards">窗口帧卡片面（键 = <see cref="SurfaceAmbient.IdOf"/>）。</param>
    /// <param name="order">声明落笔序（快照 OrderedKeys；键不在表内 ⇒ 排最后；null/空 ⇒ 无声明可读，按控件集合序）。</param>
    internal static void PaintShadowBands(
        Control parent, Graphics graphics, IReadOnlyDictionary<string, SurfaceCardFace> cards,
        IReadOnlyList<string>? order = null)
    {
        // 一次成帧（P1/X6）：整窗合成已接管时，阴影带已烘进卡面位图；父画布再画一次 = 同一像素两处落笔
        // （接缝处阴影/高光错一拍，分析 11.17 E11/B8）。判据 = 生效模型，不是构造期申请。
        if (SurfacePixelPlanRules.WindowCompositeOwns(parent.FindForm())) return;

        // 名次表只查单源（SurfacePresentOrder.Ranks）：本类不再自建第二份「键 → 名次」容器。
        var rank = SurfacePresentOrder.Ranks.Of(order);
        var children = new List<Control>(parent.Controls.Count);
        foreach (Control child in parent.Controls)
        {
            if (!States.TryGetValue(child, out var state) || state.Session is null) continue;
            if (!child.Visible || child.Width <= 0 || child.Height <= 0) continue;
            if (!cards.TryGetValue(SurfaceAmbient.IdOf(child), out _)) continue;
            children.Add(child);
        }

        // 升序：唯一比较键 = 声明排名；同排名（声明表外的键）保持控件集合序（OrderBy 稳定）。
        var ordered = children.OrderBy(child => rank.RankOrLast(SurfaceAmbient.IdOf(child))).ToList();

        foreach (var child in ordered)
        {
            States.TryGetValue(child, out var state);
            if (!cards.TryGetValue(SurfaceAmbient.IdOf(child), out var card)) continue;

            var face = card.Face;
            // 卡面缺失（快照尚未合成 / 已释放 / 并发占用）：统一经 SurfaceFaceVisibility 判可用，
            // 跳过本卡外阴影，不把 GDI+ 异常（Parameter is not valid / Object is currently in use）
            // 抛进 WinForms 绘制回调中断整个父容器 Paint。
            if (!SurfaceFaceVisibility.TryGetSize(face, out var faceSize)) continue;
            try
            {
                // 卡矩形 = 卡本地客户区矩形 → **父容器客户区**（唯一换算入口；尺寸取 ClientSize 而非 Size）；
                // 外盒与裁剪带都取自框架几何（SurfaceShadowBand 的唯一对外形态），宿主不再自算外扩。
                var space = SpaceOf(child);
                var cardRect = space.CardInParent(child.ClientSize);
                // 与贴图门**同一契约**：覆盖 + 尺寸匹配才补带（面偏大/偏小同样拒画，否则整条彩环按旧面尺寸
                // 落到父画布上）；期望面尺寸与子控件贴图门同一算法（卡面自报 DIP 几何 + 当前客户区像素）。
                var expectedFace = SurfaceFaceGeometry.ExpectedFaceSizeOfCard(
                    card.FaceBoundsDip, card.Bounds, child.ClientSize, space.Scale);
                var fit = SurfaceFaceGeometry.FitOfFace(cardRect, faceSize, expectedFace);
                if (!fit.Matches) continue;
                // 外扩**只走正算**（ComputePadPx，与 InvalidateShadowBand / 失效范围同一来源）：
                // 旧实现从面尺寸反推（ShadowBandOfFace），奇数外扩在两侧被对半截断成不同的整数，
                // 于是「画出来的环」与「失效的环」各有一套宽度（03 §3.1 的 1px 错位）。
                var pad = SurfaceFaceGeometry.ComputePadPx(state?.Session?.Material, space.Scale);
                using var band = SurfaceFaceGeometry.ShadowBand(cardRect, pad);
                var saved = graphics.Save();
                try
                {
                    graphics.SetClip(band, CombineMode.Intersect);
                    graphics.DrawImageUnscaled(face, fit.OuterPx.Location);
                }
                finally
                {
                    graphics.Restore(saved);
                }
            }
            catch (Exception ex) when (SurfaceFaceVisibility.IsGdiFailure(ex))
            {
                // 单卡 GDI 失败只跳过本卡：其余卡照常落笔，不级联为 ThreadException / refresh.failed。
                continue;
            }
            catch (Exception ex)
            {
                // 非 GDI 失败同样隔离到单卡，并留下可见诊断（不得静默跳过）。
                FrontEndDrivenLog.Log("SkinDecorator_paint_failed", new
                {
                    type = child.GetType().Name,
                    control = child.Name,
                    material = state?.Session?.Material?.MaterialId,
                    exception = "shadow-band: " + ex,
                });
                continue;
            }
        }
    }

    /// <summary>该控件是否已挂上父画布外阴影通道（装配判据）。</summary>
    internal static bool HasShadowOverflowPass(Control control)
        => States.TryGetValue(control, out var state) && state.ShadowHost is not null;

    /// <summary>
    /// 该控件是否是「玻璃面」（owner-draw 卡面）。
    /// <para>这是**背板自采样防护的唯一判据**：背板采集必须排除玻璃面自身的像素
    /// （卡面已由合成层落笔，采进来就是幽灵），但仍要递归它的子控件（文字不是玻璃面）。</para>
    /// <para>判据取 <see cref="SkinState.Session"/> 而不是「有没有 backdrop 材质」：属性通道控件根本不进
    /// <see cref="States"/>，而进了 <see cref="States"/> 且持有会话的控件才是 owns-pixels 的卡面。</para>
    /// </summary>
    internal static bool IsGlassSurface(Control? control)
        => control is not null && States.TryGetValue(control, out var state) && state.Session is not null;

    private static void InvalidateShadowBand(Control child, SkinState state)
    {
        var parent = state.ShadowHost;
        if (parent is null || parent.IsDisposed || !parent.IsHandleCreated) return;

        // 旧带显式失效（E-01）：控件移动/滚动/隐藏后，旧位置的带没有任何新几何可正算，
        // 只能按上一次真实失效过的矩形擦除；否则去掉整窗失效即留下残影。
        if (!child.Visible || child.Width <= 0 || child.Height <= 0)
        {
            InvalidateLastBand(state, parent);
            return;
        }

        // 外扩正算单源 = SurfaceFaceGeometry.ComputePadPx；DPI 口径统一走 ViewportOf（不再自算 DeviceDpi/96）。
        var pad = SurfaceFaceGeometry.ComputePadPx(
            state.Session?.Material, SurfaceAmbient.ViewportOf(child).Scale);
        // 位图外扩取「材质可达半径」与「实际背板外扩」的较大者；取不到时保守 32px（不整屏重绘）。
        if (pad <= 0) pad = 32;
        // 失效范围与绘制带读**同一份**几何（SurfaceShadowBand），且卡矩形与绘制侧同源（父客户区 + ClientSize）：
        // 任一不同源都会表现为「画了带没失效」或「失效了带没画」。
        var cardRect = SpaceOf(child).CardInParent(child.ClientSize);
        var current = SurfaceShadowBand.FromPad(cardRect, pad).OuterPx;
        var union = state.LastBandPx.IsEmpty ? current : Rectangle.Union(state.LastBandPx, current);
        parent.Invalidate(union);
        state.LastBandPx = current;
    }

    /// <summary>
    /// 显式失效「最近一次真实画过/失效过的外阴影带」并清空记录（飞行层起飞前调用）：
    /// 不再依赖 <c>Visible=false</c> 的 VisibleChanged 回调去补旧带（E-01 的硬补通道）。
    /// </summary>
    internal static void InvalidateShadowBandOf(Control? child)
    {
        if (child is null || !States.TryGetValue(child, out var state)) return;
        var parent = state.ShadowHost;
        if (parent is null || parent.IsDisposed || !parent.IsHandleCreated) return;
        InvalidateLastBand(state, parent);
    }

    /// <summary>失效并清空已记录的阴影带（唯一实现；旧带矩形只在这里与 <see cref="InvalidateShadowBand"/> 中维护）。</summary>
    private static void InvalidateLastBand(SkinState state, Control parent)
    {
        if (state.LastBandPx.IsEmpty) return;
        parent.Invalidate(state.LastBandPx);
        state.LastBandPx = Rectangle.Empty;
    }

    /// <summary>
    /// 控件三空间矩形（<see cref="SurfaceRectSpaceKind.CardLocal"/> / <see cref="SurfaceRectSpaceKind.ParentClient"/> /
    /// <see cref="SurfaceRectSpaceKind.FormClient"/>）的换算入口：**本方法是全类唯一**做卡矩形
    /// <c>PointToScreen/PointToClient</c> 换算的地方（采集、外阴影带、失效范围都只经它取矩形）。
    /// <para>指针命中测试（<c>SkinDecorator.State</c>）不算空间矩形换算，不走本入口。</para>
    /// </summary>
    /// <param name="control">目标控件。</param>
    /// <param name="form">已知窗体（可空 ⇒ 现查 <see cref="Control.FindForm"/>；查不到时按控件自身）。</param>
    private static SurfaceRectSpace SpaceOf(Control control, Form? form = null)
    {
        var host = form ?? control.FindForm() ?? control;
        // 客户区原点（屏幕像素）：父/窗体两处换算都以它为准，**不用** Control.Location
        // （后者是窗口原点，带边框/滚动条的控件与非客户区宽度不同）。
        var clientOrigin = control.PointToScreen(Point.Empty);
        var originInForm = host.PointToClient(clientOrigin);
        var parent = control.Parent;
        var originInParent = parent is null ? originInForm : parent.PointToClient(clientOrigin);
        return new SurfaceRectSpace(originInParent, originInForm)
        {
            // 像素 / DIP = DipsToPixels(1)（单一换算入口，与 SurfaceViewport.Scale 同值）。
            // 这里直接算而不调 ViewportOf：本方法在父画布每次 Paint 的逐控件循环里，不引额外 PointToScreen。
            Scale = BorderUnits.DipsToPixels(1f, control.DeviceDpi),
        };
    }

    /// <summary>
    /// 本窗口的合成输入（窗体客户区像素）：**键 → 卡矩形 + 祖先裁剪**，只提供几何、不提供顺序。
    /// <para>为什么是字典而不是列表：旧实现返回 <see cref="ConditionalWeakTable{TKey,TValue}"/> 的枚举序列表，
    /// 唯一消费方（整窗合成）没有按快照重排，声明顺序被整体丢弃（03 §2.3）。
    /// 现在顺序的唯一执行点是 <see cref="SurfacePresentOrder"/>，本方法不再有「顺序」这个字段。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    internal static Dictionary<string, SurfaceComposedCard> ComposedCardsByKey(Form? form)
    {
        var cards = new Dictionary<string, SurfaceComposedCard>(StringComparer.Ordinal);
        if (form is null || form.IsDisposed) return cards;

        foreach (var pair in States)
        {
            var control = pair.Key;
            if (control.IsDisposed || !control.Visible || pair.Value.Session is null) continue;
            if (!ReferenceEquals(control.FindForm(), form)) continue;

            var clientSize = control.ClientSize;
            if (clientSize.Width <= 0 || clientSize.Height <= 0) continue;

            var space = SpaceOf(control, form);
            cards[SurfaceAmbient.IdOf(control)] = new SurfaceComposedCard(
                SurfaceAmbient.IdOf(control),
                space.CardInForm(clientSize),
                ClipInForm(control, form),
                clientSize,
                space.Scale);
        }

        return cards;
    }

    /// <summary>
    /// 本窗口「卡键 → 控件」（键口径与 <see cref="ComposedCardsByKey"/> 完全一致：<see cref="SurfaceAmbient.IdOf"/>）。
    /// <para>为什么需要它：场景构建要把控件文字变成层数据，键必须与卡键同源；两处各算一次键
    /// 会让文字层挂到不存在的卡上（静默丢失）。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    internal static Dictionary<string, Control> ComposedControlsByKey(Form? form)
    {
        var map = new Dictionary<string, Control>(StringComparer.Ordinal);
        if (form is null || form.IsDisposed) return map;

        foreach (var pair in States)
        {
            var control = pair.Key;
            if (control.IsDisposed || !control.Visible || pair.Value.Session is null) continue;
            if (!ReferenceEquals(control.FindForm(), form)) continue;

            var key = SurfaceAmbient.IdOf(control);
            if (!map.ContainsKey(key)) map[key] = control;
        }

        return map;
    }

    /// <summary>控件祖先裁剪（窗体客户区像素；逐级取父容器 ClientRectangle 交）。</summary>
    private static Rectangle ClipInForm(Control control, Form form)
    {
        var clip = form.ClientRectangle;
        for (var parent = control.Parent; parent is not null && !ReferenceEquals(parent, form); parent = parent.Parent)
        {
            if (parent.IsDisposed) break;
            // 与采集/外阴影带共用同一换算入口（SpaceOf），不再各自 PointToScreen/PointToClient。
            clip = Rectangle.Intersect(clip, SpaceOf(parent, form).CardInForm(parent.ClientSize));
            if (clip.Width <= 0 || clip.Height <= 0) return Rectangle.Empty;
        }

        return clip;
    }

    /// <summary>
    /// 按窗口帧卡片键失效（仅命中本窗口已挂载控件；供 <see cref="SurfaceRefreshHost"/> 的逐卡片失效使用）。
    /// </summary>
    internal static void InvalidateCards(Form? form, IReadOnlyCollection<string> keys)
    {
        if (form is null || keys.Count == 0) return;

        var wanted = new HashSet<string>(keys, StringComparer.Ordinal);
        foreach (var pair in States)
        {
            var control = pair.Key;
            if (control.IsDisposed || !ReferenceEquals(control.FindForm(), form)) continue;
            if (!wanted.Contains(SurfaceAmbient.IdOf(control))) continue;
            control.Invalidate();
        }
    }

    /// <summary>
    /// 窗体「不可采集」判据的**唯一实现**：<see cref="SurfaceCaptureAbsence.WindowDisposed"/> 只从这里产出。
    /// <para>为什么收敛成一个方法：宿主在发起封送前也要问同一个问题（否则会对已释放窗体 <c>BeginInvoke</c>）——
    /// 两处各写一份 <c>IsDisposed || Disposing</c> 会让「什么算不可采集」出现两个真相，
    /// 一处补了新条件另一处不知道，而两处注释又会各自声称「唯一」。</para>
    /// </summary>
    /// <param name="form">窗口根（调用方保证非 null）。</param>
    /// <returns>已释放/正在释放 ⇒ <see cref="SurfaceCaptureAbsence.WindowDisposed"/>；可采集 ⇒ null。</returns>
    internal static SurfaceCaptureAbsence? WindowAbsenceOf(Form form)
        => form.IsDisposed || form.Disposing ? SurfaceCaptureAbsence.WindowDisposed : null;

    /// <summary>
    /// 采集窗口级帧输入（**UI 线程**）：只取像素，投影自 <see cref="CaptureAttempt"/>（null = 本拍不可成像，原因不在本重载表达）。
    /// <para>不再逐控件抓背景：背景由窗口级事实/后续批次统一提供。</para>
    /// </summary>
    internal static SurfaceFrameInput? CaptureWindow(Form form) => CaptureWindow(form, null);

    /// <summary>同 <see cref="CaptureWindow(Form)"/>（只取像素：<see cref="CaptureAttempt"/> 的机械投影）。</summary>
    internal static SurfaceFrameInput? CaptureWindow(Form form, IKeyedChangeCache<Control, SurfaceCardGeometry>? cache)
        => CaptureAttempt(form, cache).Input;

    /// <summary>
    /// 本窗口采集的**唯一状态产出口**：控件/材质/视口 → 不可变请求集，或者一个显式缺席原因。
    /// <para>三个「不可成像」点各有名字，不再共用一个 null：窗体已释放
    /// （<see cref="SurfaceCaptureAbsence.WindowDisposed"/>，判据唯一实现在 <see cref="WindowAbsenceOf"/>）、
    /// 视口暂时无效/布局尚未落定（<see cref="SurfaceCaptureAbsence.ViewportInvalid"/>）、零可成像卡
    /// （<see cref="SurfaceCaptureAbsence.CaptureEmpty"/>）。前两者是「本拍还做不了」，后者是「做完了但没有」——
    /// 下游据此决定能否沿用上一拍输入。</para>
    /// <para>不再逐控件抓背景：背景由窗口级事实/后续批次统一提供。</para>
    /// <para><paramref name="cache"/> 非空 ⇒ 只对脏控件重算几何（PointToScreen/ClientSize 等 Win32 换算），
    /// 其余直接复用缓存；null ⇒ 全量重算（旧行为，测试/无缓存调用）。</para>
    /// </summary>
    internal static SurfaceCaptureAttempt CaptureAttempt(Form form, IKeyedChangeCache<Control, SurfaceCardGeometry>? cache)
    {
        if (WindowAbsenceOf(form) is { } windowAbsence)
        {
            return SurfaceCaptureAttempt.Missing(windowAbsence);
        }

        var windowViewport = SurfaceAmbient.ViewportOf(form);
        if (!windowViewport.IsValid) return SurfaceCaptureAttempt.Missing(SurfaceCaptureAbsence.ViewportInvalid);

        var full = cache is null || cache.IsFull;
        var cards = new List<SurfaceCardGeometry>();
        var recomputed = 0;
        HashSet<Control>? live = cache is null ? null : new HashSet<Control>();
        foreach (var pair in States)
        {
            var control = pair.Key;
            var state = pair.Value;
            if (control.IsDisposed || !control.IsHandleCreated || !control.Visible) continue;
            if (!ReferenceEquals(control.FindForm(), form)) continue;
            live?.Add(control);

            // 增量命中：几何与材质槽都沿用上次结果（材质槽只在 Attach/MarkDirty 时可能变化）。
            if (!full && cache!.Reuse(control) is { } cached)
            {
                cards.Add(cached);
                continue;
            }

            var viewport = SurfaceAmbient.ViewportOf(control);
            if (!viewport.IsValid)
            {
                // 该控件本次不可成像：同时清掉缓存，避免「本次丢弃、下次又复用旧几何」的抖动。
                cache?.Forget(control);
                continue;
            }

            // 采集期只取几何 + 槽名（不解析材质、不采样光）。几何一律 DIP（px 在非 96 DPI 下会让光斑/引擎偏移二次缩放）。
            recomputed++;
            var dpi = BorderUnits.NormalizeDpi(control.DeviceDpi);
            var scale = BorderUnits.BaseDpi / dpi;
            // 卡矩形与父画布外阴影带同源：卡本地客户区 → **窗体客户区**（唯一换算入口），再按控件 DPI 换 DIP。
            var cardFormPx = SpaceOf(control, form).CardInForm(control.ClientSize);
            var bounds = new Rectangle(
                (int)Math.Round(cardFormPx.X * scale),
                (int)Math.Round(cardFormPx.Y * scale),
                Math.Max(1, (int)Math.Round(cardFormPx.Width * scale)),
                Math.Max(1, (int)Math.Round(cardFormPx.Height * scale)));
            var slot = state.Session?.Material?.Slot ?? SurfaceCardGeometry.NoMaterial;
            // B6-3：容器键 = 控件声明名（与 surface.ushar 的 key 对齐）；空名 ⇒ 视图根直属。
            var containerKey = string.IsNullOrWhiteSpace(control.Name) ? null : control.Name;
            var card = new SurfaceCardGeometry(
                SurfaceAmbient.IdOf(control), bounds, "control", containerKey, DepthHint: DepthOf(form, control), MaterialSlot: slot);
            cards.Add(card);
            cache?.Store(control, card);
        }

        // 精确统计本次真正做 Win32 换算的控件数（判据「每次封送处理的控件数」；全量时 = 全部已挂控件）。
        cache?.NoteComputed(recomputed);
        cache?.Complete(live, cards.Count > 0);
        if (cards.Count == 0) return SurfaceCaptureAttempt.Missing(SurfaceCaptureAbsence.CaptureEmpty);

        // 窗口级背景：唯一 producer（节流 + 重入闸 + 内容版本键）；失败为显式 Unavailable，不伪造像素。
        // 采样内容是**页背景 + 非玻璃控件的内容层**（文字/色块）；玻璃卡自身由 IsGlassSurface 排除。
        // 旧实现只采「不含子控件的纯窗口背景」，而页面是平坦渐变 ⇒ blur/refract/dispersion 全部落空（05 §0 R1）。
        var backdrop = SurfaceBackdropFieldHost.For(form).CaptureWindowFrame();
        // 事实所有权（基座层）：窗口覆盖层 = 本窗口运行期采集值（唯一权威）。
        // 基础层只装装配期声明，不再镜像运行期背板（旧镜像只为尚未接入窗口事实源的读取方保留，
        // 读取方现已统一走 SurfaceFactReader）；键展开由 SurfaceFactKey.Expanded 单点决定。
        var windowFacts = SurfaceRefreshHost.StateOf(form);
        if (windowFacts is not null)
        {
            foreach (var key in SurfaceFactKey.Expanded(WinFormsStateChannel.CarrierId, SurfaceHostFacts.DefaultView))
            {
                windowFacts.DeclareBackdrop(key.Carrier, key.View, backdrop);
            }
        }

        return SurfaceCaptureAttempt.Of(new SurfaceFrameInput(
            SurfaceAmbient.IdOf(form),
            windowViewport,
            // B5-1：光只由 Composer 的 SurfaceLightPointer.Apply 采样一次；采集期不再持有光态。
            Light: null,
            cards,
            Array.Empty<string>(),
            backdrop)
        {
            Pointer = WinFormsPointerSource.Instance.Read(),
        });
    }

    /// <summary>
    /// 父链深度（不含窗体；窗体自身 = 0）：角色派生与层序都要用它，
    /// 旧值恒为 0 会让「结构容器 vs 内容卡」无法区分。
    /// </summary>
    private static int DepthOf(Control form, Control control)
    {
        var depth = 0;
        var guard = 0;
        for (var parent = control.Parent;
             parent is not null && !ReferenceEquals(parent, form) && guard++ < 32;
             parent = parent.Parent)
        {
            depth++;
        }

        return depth;
    }

    /// <summary>一帧绘制：委托 <see cref="SurfacePaintSession"/>；本层只做重入闸、异常隔离与诊断记账。</summary>
    private static void PaintControl(Control control, SkinState state, PaintEventArgs e)
    {
        // 像素产出单源（SurfacePixelPlan）：整窗合成接管时，本控件像素由 Attach 的 PaintFree 分支
        // 先从合成图拷片（那是一切「拷片失败」的显式回退点）；本方法只服务「控件自绘面」这一条。
        var session = state.Session;
        if (session is null) return;

        // 失败后不再走绘制通道（避免同帧反复抛）；保持属性实心面。
        if (state.Failed)
        {
            ApplyDegradedFace(control, state);
            return;
        }

        try
        {
            var bounds = new Rectangle(Point.Empty, control.ClientSize);
            // E-3：三态查找，禁止把 NoHost/NotProduced 压平成 Empty 后当「有快照但缺面」。
            var lookup = SurfaceRefreshHost.LookupSnapshot(control.FindForm());
            var snapshot = lookup.Snapshot;
            // 探针只读：绘制由探针触发时不得改写生产状态（释放窗口帧/推进诊断账）。
            var probing = SkinPixelProbe.IsProbing;
            var result = session.Paint(e.Graphics, bounds, snapshot);
            var report = result.Report;
            if (!probing)
            {
                // 单帧单代（判据 C 的观测点）：把本控件实际绑定的代次交给窗口宿主归档；
                // 一个 Paint 周期内出现 ≥2 个代次即「同屏混代」，由交付侧计数（不再靠逐控件各自读最新）。
                if (snapshot is not null)
                {
                    SurfaceRefreshHost.RecordPaintedGeneration(control.FindForm(), snapshot.Generation);
                    SurfaceRefreshHost.ReleaseConsumed(control, snapshot);
                }

                SkinDiagnostics.RecordFrame(report);

                // F-06：缺面不是「只记一次」的终点——按**帧代次**登记一次待补面请求。
                // E-04：原判据用 session.Frame（每次 Paint 自增）与上一次 Paint 帧号比较，下一次必然不等 ⇒ 守卫恒真。
                // 现在只随「新快照代次」重开一次：同一代次内反复 Paint 不再自激 MarkDirty。
                var missingFace = IsCardFaceMissing(report);
                var missingGeneration = snapshot?.Generation ?? -1L;
                if (missingFace
                    && lookup.Kind != SurfaceRefreshHost.SurfaceSnapshotKind.NoHost
                    && state.LastMissingRequestGeneration != missingGeneration)
                {
                    state.LastMissingRequestGeneration = missingGeneration;
                    SurfaceRefreshHost.MarkDirty(control, "paint-missing");
                }
                if (session.Material is { } material)
                {
                    SkinDiagnostics.RecordPaintCount(material.MaterialId, report, SurfaceAmbient.IdOf(control));
                }

                // 判据 A（legacy 口径）的观测点：真实落笔序（按控件 z 序发生）。
                // 只有画了卡面的控件才记（缺面 = 没落笔），交付侧再与 OrderedKeys 比对单调性。
                if (!missingFace) SurfaceRefreshHost.RecordPaintedOrder(control.FindForm(), SurfaceAmbient.IdOf(control));
            }

            if (report.Details.Count > 0 && !probing
                && SurfaceLogEmission.TryEmitSkippedReport(out var suppressed))
            {
                // 明细是结构化降级清单：宿主不再拼判定串，只把结构体投影成日志字段。
                FrontEndDrivenLog.Log("SkinDecorator_skipped", new
                {
                    material = session.Material?.MaterialId,
                    // 旧形态保留（既有模板/分析按 skipped=<码> 命中）；结构化事实另走下面两个字段。
                    skipped = report.Details.RenderItems(),
                    degradationKinds = report.Details.RenderKinds(),
                    degradationSubjects = report.Details.RenderSubjects(),
                    suppressed,
                });
            }
        }
        catch (Exception ex)
        {
            // P2-2：绘制链异常不得穿透消息泵；记账后降级到属性实心面。
            state.Failed = true;
            FrontEndDrivenLog.Log("SkinDecorator_paint_failed", new
            {
                type = control.GetType().Name,
                control = control.Name,
                material = session.Material?.MaterialId,
                exception = ex.ToString(),
            });
            ApplyDegradedFace(control, state);
        }
    }

    /// <summary>本帧报告里是否有「本卡卡面不可用」这一条降级（按码精确判）。</summary>
    /// <para>两类都要请求补面：<c>snapshot-face-missing</c>（没有面）与
    /// <c>snapshot-face-stale</c>（面尺寸不再覆盖当前控件矩形，贴图门已拒绝落笔）。</para>
    /// <para>为什么必须用 <see cref="SurfaceDegradationSet.ContainsCode"/> 而不是 <see cref="SurfaceDegradationSet.ContainsKind"/> 或文本包含：</para>
    /// <list type="bullet">
    /// <item>文本包含（旧 <c>Contains("snapshot-face-missing")</c>）会命中「细节里提到同义词」的任意条目，且码一改名就静默失效；</item>
    /// <item><c>snapshot-face-missing</c> <b>不在受控词表内</b>，结构化后落成 <see cref="SurfaceReason.Unspecified"/> +
    /// 原文 Detail；<c>ContainsKind</c> 只能判到 <c>unspecified</c>，会把所有未入词表的旧码混成一类（误触发重绘）；</item>
    /// <item><see cref="SurfaceDegradationSet.ContainsCode"/> 走归一后的码文本，序数全等（含未入词表的旧码原文），
    /// 既是精确判又能在改名时由编译期常量收口。</item>
    /// </list>
    /// </summary>
    /// <param name="report">本帧绘制报告。</param>
    private static bool IsCardFaceMissing(SurfacePaintReport report)
        => report.Details.ContainsCode("snapshot-face-missing")
           || report.Details.ContainsCode("snapshot-face-stale");

    /// <summary>绘制失败后的属性实心面降级（唯一写点仍走投影器；降级入口显式豁免归属守卫）。</summary>
    private static void ApplyDegradedFace(Control control, SkinState state)
    {
        var material = state.Session?.Material;
        if (material is null) return;

        try
        {
            // 走投影器的降级入口：owner-draw 控件的像素归 Composer，常规 TryApply 会被归属守卫拒绝。
            if (!WinFormsPropertyProjector.TryApplyDegraded(control, material, out var reason))
            {
                // 连属性实心面都落不下来：必须可见，否则失败后控件停在旧像素/空白且无痕（NoSilentOutlet）。
                FrontEndDrivenLog.Log("SkinDecorator_paint_failed", new
                {
                    type = control.GetType().Name,
                    control = control.Name,
                    material = material.MaterialId,
                    reason = reason ?? "degraded-face-unavailable",
                });
            }
        }
        catch (Exception ex)
        {
            FrontEndDrivenLog.Log("SkinDecorator_paint_failed", new
            {
                type = control.GetType().Name,
                control = control.Name,
                material = material.MaterialId,
                exception = ex.ToString(),
            });
        }
    }

    /// <summary>冻结一帧输入（探针：绘制期间不再自行解析时间/光标/快照）。</summary>
    internal static IDisposable PinInputs(Control control, SurfaceRenderInputs inputs)
        => States.TryGetValue(control, out var state) && state.Session is { } session
            ? session.PinInputs(inputs)
            : NoopScope.Instance;

    /// <summary>构建一帧动态输入（运行时光 + 背后快照）；探针用它冻结「实际/期望」同一份输入。</summary>
    internal static SurfaceRenderInputs BuildRenderInputs(
        Control control, ResolvedMaterial material, SurfaceLightState? light = null)
        => States.TryGetValue(control, out var state) && state.Session is { } session
            ? session.BuildRenderInputs(SurfaceAmbient.ViewportOf(control), light)
            : SurfaceRenderInputs.Create(light, null, 0);

    /// <summary>最近一帧证据（探针据此区分「没画」与「画了但颜色错」）。</summary>
    internal static SkinFrameReport LastFrameOf(Control? control)
        => control is not null && States.TryGetValue(control, out var state) && state.Session is { } session
            ? new SkinFrameReport(session.Frame, session.LastReport)
            : new SkinFrameReport(0, SurfacePaintReport.Empty);

    /// <summary>帧证据（帧序号 + 结构化报告）。</summary>
    internal readonly record struct SkinFrameReport(long Frame, SurfacePaintReport Report);

    /// <summary>测试/诊断用可控光源（转发载体光源端口）。</summary>
    internal static Func<Control, SurfaceLightState?>? LightOverride
    {
        get => WinFormsLightSource.Override;
        set => WinFormsLightSource.Override = value;
    }

    private sealed class NoopScope : IDisposable
    {
        internal static readonly NoopScope Instance = new();

        public void Dispose() { }
    }
}
