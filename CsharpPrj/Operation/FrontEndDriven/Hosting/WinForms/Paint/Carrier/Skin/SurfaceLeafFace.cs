#nullable enable

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;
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
/// </summary>
internal static class SurfaceLeafFace
{
    private static readonly ConditionalWeakTable<Control, LeafCache> Caches = new();

    /// <summary>把本控件对应的 card face 贴成背景图（同代同尺寸不重复分配）。</summary>
    /// <param name="control">目标控件（Button/CheckBox）。</param>
    internal static bool Apply(Control control)
    {
        if (control.IsDisposed) return false;
        var form = control.FindForm();
        if (form is null) return false;

        var lookup = SurfaceRefreshHost.LookupSnapshot(form);
        if (lookup.Snapshot is not { } snapshot) return false;
        if (!snapshot.Cards.TryGetValue(SurfaceAmbient.IdOf(control), out var card) || card.Face is not { } face)
            return false;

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
        // BackgroundImage 覆盖整个客户区；BackColor 只作透明边缘的下界（必须是可承载的不透明色）。
        control.BackColor = SkinMaterialCatalog.PageBackground ?? control.BackColor;
        previous?.Dispose();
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

    private sealed class LeafCache
    {
        internal Bitmap? Image;
        internal long Generation = -1;
        internal int FaceHash;
        internal int Width;
        internal int Height;
    }
}
