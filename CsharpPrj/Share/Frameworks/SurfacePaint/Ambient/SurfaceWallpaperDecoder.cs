#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using Share.SurfacePaint.Raster;

namespace Share.SurfacePaint.Ambient;

/// <summary>
/// 壁纸解码缓存（**唯一解码点**）：id+版本+预处理模糊 → 位图 + 平均色。
/// <para>缓存 ≤2 条（当前图与上一张，来回切换不重复解码）；<see cref="TryGet"/> 返回的位图由本类持有，
/// 调用方必须**同步画完**（场景构建在 <c>SurfaceAmbientScene.Gate</c> 内串行，替换条目也只在该锁内发生）。</para>
/// <para>安全边界：文件大小 ≤48 MiB、像素数 ≤64 MP、最长边 ≤4096；越界即拒绝并记 <c>surface.wallpaper.too-large</c>，不解压炸弹。</para>
/// </summary>
internal static class SurfaceWallpaperDecoder
{
    private const int Capacity = 2;
    private const long MaxFileBytes = 48L * 1024 * 1024;
    private const long MaxPixels = 64_000_000;
    private const int MaxEdge = 4096;

    private sealed class Entry
    {
        internal Bitmap Image = null!;
        internal Color Average;
        internal long Used;
    }

    private static readonly Dictionary<string, Entry> Cache = new(StringComparer.Ordinal);
    private static readonly object Gate = new();

    /// <summary>取（或解码）缓存位图与平均色；失败 ⇒ false（调用方可见回退，不伪造空白图）。</summary>
    /// <param name="spec">目录项。</param>
    /// <param name="blurDip">预处理模糊（DIP；0 = 不模糊）。</param>
    /// <param name="scale">宿主 DPI 缩放（DIP → 像素）。</param>
    /// <param name="image">缓存位图（借用；同步绘制）。</param>
    /// <param name="average">整图平均色（压暗方向与 letterbox 基色）。</param>
    internal static bool TryGet(
        SurfaceWallpaperSpec spec, float blurDip, float scale, out Bitmap image, out Color average)
    {
        image = null!;
        average = Color.Empty;
        var radius = (int)Math.Round(Math.Clamp(blurDip * Math.Max(scale, 0.1f), 0f, 64f));
        var key = spec.Identity + "|b" + radius.ToString(CultureInfo.InvariantCulture);
        lock (Gate)
        {
            if (Cache.TryGetValue(key, out var hit))
            {
                hit.Used = Environment.TickCount64;
                image = hit.Image;
                average = hit.Average;
                return true;
            }

            if (!TryDecode(spec, radius, out var bitmap, out var avg)) return false;

            Evict();
            var entry = new Entry { Image = bitmap, Average = avg, Used = Environment.TickCount64 };
            Cache[key] = entry;
            image = entry.Image;
            average = entry.Average;
            return true;
        }
    }

    /// <summary>清空缓存（卸载/测试）。</summary>
    internal static void Reset()
    {
        lock (Gate)
        {
            foreach (var entry in Cache.Values) entry.Image.Dispose();
            Cache.Clear();
        }
    }

    private static void Evict()
    {
        while (Cache.Count >= Capacity)
        {
            string? oldestKey = null;
            var oldest = long.MaxValue;
            foreach (var pair in Cache)
            {
                if (pair.Value.Used >= oldest) continue;
                oldest = pair.Value.Used;
                oldestKey = pair.Key;
            }

            if (oldestKey is null) return;
            Cache[oldestKey].Image.Dispose();
            Cache.Remove(oldestKey);
        }
    }

    private static bool TryDecode(SurfaceWallpaperSpec spec, int radius, out Bitmap bitmap, out Color average)
    {
        bitmap = null!;
        average = Color.Empty;
        try
        {
            var info = new FileInfo(spec.FilePath);
            if (!info.Exists)
            {
                SurfaceAmbientLog.RecordWallpaper("missing", spec.Id, spec.FilePath);
                return false;
            }

            if (info.Length > MaxFileBytes)
            {
                SurfaceAmbientLog.RecordWallpaper("too-large", spec.Id, info.Length.ToString(CultureInfo.InvariantCulture));
                return false;
            }

            using var source = new Bitmap(spec.FilePath);
            if ((long)source.Width * source.Height > MaxPixels)
            {
                SurfaceAmbientLog.RecordWallpaper("too-large", spec.Id, $"{source.Width}x{source.Height}");
                return false;
            }

            var (width, height) = FitWithin(source.Width, source.Height, MaxEdge);
            var scaled = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            using (var graphics = Graphics.FromImage(scaled))
            {
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                graphics.DrawImage(source, new Rectangle(0, 0, width, height));
            }

            if (radius > 0)
            {
                var blurred = SurfaceRaster.Blur(scaled, radius);
                scaled.Dispose();
                scaled = blurred;
            }

            average = SurfaceRaster.TryAverageArgb(scaled, new Rectangle(0, 0, scaled.Width, scaled.Height), out var argb)
                ? Color.FromArgb(argb)
                : Color.FromArgb(255, 32, 32, 32);
            if (average.GetBrightness() < 0.02f)
            {
                SurfaceAmbientLog.RecordWallpaper("flat", spec.Id, "detail<0.02");
            }

            bitmap = scaled;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException)
        {
            SurfaceAmbientLog.RecordWallpaper("decode-failed", spec.Id, ex.GetType().Name);
            return false;
        }
    }

    private static (int Width, int Height) FitWithin(int width, int height, int maxEdge)
    {
        var longest = Math.Max(width, height);
        if (longest <= maxEdge) return (width, height);
        var factor = maxEdge / (float)longest;
        return (Math.Max(1, (int)Math.Round(width * factor)), Math.Max(1, (int)Math.Round(height * factor)));
    }
}