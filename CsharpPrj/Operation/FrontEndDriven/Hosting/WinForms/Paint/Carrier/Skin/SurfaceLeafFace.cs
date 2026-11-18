#nullable enable

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows.Forms;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Hosting;
using Share.SurfacePaint.Materials;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Carrier.Skin;

/// <summary>
/// 自绘叶子（Button/CheckBox）的背景面：把 Composer 产出的 card face **内容区**贴到控件
/// <see cref="Control.BackgroundImage"/>，原生控件负责在其上绘制文字/勾选。
/// <para>为什么不在 Paint 事件里直接画：原生控件在自身 OnPaint 之后才触发 Paint，直接落笔会盖掉文字；
/// BackgroundImage 由控件在文字之前绘制，是唯一不需要替换控件类型的真像素路径。</para>
/// <para>单一真源：背景像素只来自帧快照的 card face（不在此重复解析材质/不另算模糊）。</para>
/// <para><b>判据</b>：是否在跑只看 <see cref="Snapshot"/>（Applied 与 NoCard 的比值），不看「处理器已挂」。</para>
/// </summary>
internal static class SurfaceLeafFace
{
    private static readonly ConditionalWeakTable<Control, LeafCache> Caches = new();

    private static long _applied;
    private static long _noSnapshot;
    private static long _noCard;
    private static long _noFace;

    /// <summary>
    /// 叶子路径计数（进程级累计）：applied / no-snapshot / no-card / no-face。
    /// <para>判据（D2/E9）：<c>NoCard</c> 持续增长而 <c>Applied</c> 恒 0 ⇒ Composer 卡表没有该叶子键；
    /// 只看「处理器已挂」不足以证明路径在跑（否定结果必须有自己的载体）。</para>
    /// </summary>
    public static (long Applied, long NoSnapshot, long NoCard, long NoFace) Snapshot()
        => (Interlocked.Read(ref _applied), Interlocked.Read(ref _noSnapshot),
            Interlocked.Read(ref _noCard), Interlocked.Read(ref _noFace));

    /// <summary>把本控件对应的 card face 贴成背景图（同代同尺寸不重复分配）。</summary>
    /// <param name="control">目标控件（Button/CheckBox）。</param>
    internal static bool Apply(Control control)
    {
        if (control.IsDisposed) return false;
        // 像素产出单源（SurfacePixelPlan）：本路径只服务「像素归合成器」的面；其余一律不写像素。
        var plan = SurfacePixelPlanRules.Of(control);
        if (plan.SelfPaints) return false;
        var form = control.FindForm();
        if (form is null) return false;

        // 像素来源**唯一**：本控件自己的卡面。整窗合成图里「属于本控件的那一块」是它自己的旧像素
        // （同代复用还会滞后一拍），贴上去 = 自引用 ⇒ 背景板里出现按钮、按钮随几何变化重影。
        // 无自有面 ⇒ 显式不产像素（返回 false，底色由 ApplyBackColor 的页色承接），不设第二来源。
        var lookup = SurfaceRefreshHost.LookupSnapshot(form);
        if (lookup.Snapshot is not { } snapshot)
        {
            Interlocked.Increment(ref _noSnapshot);
            ClearPixelSource(control);
            return false;
        }

        if (!snapshot.Cards.TryGetValue(SurfaceAmbient.IdOf(control), out var card))
        {
            Interlocked.Increment(ref _noCard);
            ClearPixelSource(control);
            return false;
        }

        if (card.Face is not { } face)
        {
            Interlocked.Increment(ref _noFace);
            ClearPixelSource(control);
            return false;
        }

        var width = Math.Max(1, control.ClientSize.Width);
        var height = Math.Max(1, control.ClientSize.Height);
        var faceHash = RuntimeHelpers.GetHashCode(face);
        var cache = Caches.GetValue(control, static _ => new LeafCache());
        if (cache.Image is not null
            && cache.Generation == snapshot.Generation
            && cache.FaceHash == faceHash
            && cache.Width == width
            && cache.Height == height)
        {
            return true;
        }

        Bitmap? image = null;
        try
        {
            image = new Bitmap(width, height);
            if (control.DeviceDpi > 0) image.SetResolution(control.DeviceDpi, control.DeviceDpi);
            using var graphics = Graphics.FromImage(image);
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            var padX = Math.Max(0, (face.Width - width) / 2);
            var padY = Math.Max(0, (face.Height - height) / 2);
            var sourceWidth = Math.Min(width, Math.Max(1, face.Width - padX * 2));
            var sourceHeight = Math.Min(height, Math.Max(1, face.Height - padY * 2));
            graphics.DrawImage(
                face,
                new Rectangle(0, 0, width, height),
                new Rectangle(padX, padY, sourceWidth, sourceHeight),
                GraphicsUnit.Pixel);
        }
        catch
        {
            image?.Dispose();
            return false;
        }

        var previous = cache.Image;
        cache.Image = image;
        cache.Generation = snapshot.Generation;
        cache.FaceHash = faceHash;
        cache.Width = width;
        cache.Height = height;

        control.BackgroundImageLayout = ImageLayout.Stretch;
        control.BackgroundImage = image;
        ApplyBackColor(control);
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
        cache.FaceHash = 0;
        Caches.Remove(control);
    }

    /// <summary>
    /// 自有面缺失时**清掉像素来源**（不留上一代面孔）。
    /// <para>为什么必须清：像素来源已收敛为「自有卡面」唯一一条；面消失后若保留 <c>BackgroundImage</c>，
    /// 屏上就是上一代卡片像素的残影（正是「背景板里出现按钮」的同族缺陷）。清空后底色由页色承接。</para>
    /// </summary>
    private static void ClearPixelSource(Control control)
    {
        control.BackgroundImage = null;
        if (Caches.TryGetValue(control, out var cache))
        {
            cache.Image?.Dispose();
            cache.Image = null;
            cache.Generation = -1;
            cache.FaceHash = 0;
        }

        ApplyBackColor(control);
    }

    /// <summary>
    /// 叶子底色（透明边缘的下界，必须不透明）。取值优先级 = 背板采样 → 页底色。
    /// <para>**不得**再取整窗合成图：那张图包含本控件自己的上一代像素（同代复用还会滞后一拍），
    /// 采样它 = 自引用，正是「背景板里出现按钮 / 按钮重影」的第二条来源。</para>
    /// </summary>
    private static void ApplyBackColor(Control control)
    {
        // 同一归属内写底色：owner 已裁决为 Composer（Apply 的守卫），此处只复核，防未来新增调用点绕过。
        if (SurfacePixelPlanRules.Of(control).SelfPaints) return;

        // 写出口决策（唯一读取面）：合成切片拥有像素 ⇒ 本路径不写底色（写不透明色会把透明面涂实）。
        var decision = SkinDecorator.DecisionOf(control);
        if (decision is { Alpha: Ui.Vocabulary.UiAlphaHandling.Preserve, Outlet: Card.Contract.Plan.UiWriteOutlet.CompositeSlice })
        {
            return;
        }

        // 逐控件位图面/属性面结构上不接受 alpha：显式记账（每控件同原因只一条），像素仍按不透明落笔。
        if (decision is not null) SkinDecorator.NoteOpaqueOnly(control, decision);

        if (SurfaceFrostedFace.TryBehindUngated(control, out var behindArgb))
        {
            var behind = Color.FromArgb(behindArgb);
            control.BackColor = Color.FromArgb(255, behind.R, behind.G, behind.B);
            return;
        }

        // 页色单源 = 窗口级端口优先（未建窗口态 ⇒ 进程端口）；未发布 ⇒ 保持现值（不读第二份材质目录/计划直读）。
        var windowState = SurfaceRefreshHost.StateOfControl(control);
        if ((windowState?.Current ?? Share.SurfacePaint.PageColorSource.Current) is { } pageArgb)
        {
            var page = Color.FromArgb(unchecked((int)pageArgb));
            control.BackColor = Color.FromArgb(255, page.R, page.G, page.B);
        }
    }

    private sealed class LeafCache
    {
        internal Bitmap? Image;
        internal long Generation = -1;
        internal int FaceHash;
        internal int Width;
        internal int Height;
    }
}
