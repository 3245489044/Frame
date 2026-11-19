#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Share.SurfacePaint.Raster;

namespace Share.SurfacePaint.Ambient;

/// <summary>
/// 壁纸解码缓存（**唯一解码点**）：源图（id+版本）+ 预处理模糊变体 → 位图 + 平均色 + 亮度/细节度。
/// <para>两级缓存：源图 ≤2 条（后台预热 <see cref="PreloadAsync"/> 与度量 <see cref="TryDescribe"/> 共用），
/// 模糊变体 ≤2 条（键含半径）。模糊为 0 的变体**共享**源图位图（<c>Owned=false</c>），淘汰时不 Dispose。</para>
/// <para><see cref="TryGet"/> 返回的位图由本类持有，调用方必须**同步画完**
/// （场景构建在 <c>SurfaceAmbientScene.Gate</c> 内串行；后台预热只增源图，不换体位图）。</para>
/// <para>安全边界：文件大小 ≤48 MiB、像素数 ≤64 MP、最长边 ≤2560；越界即拒绝并记 <c>surface.wallpaper</c>，不解压炸弹。</para>
/// </summary>
internal static class SurfaceWallpaperDecoder
{
    private const int Capacity = 2;
    private const long MaxFileBytes = 48L * 1024 * 1024;
    private const long MaxPixels = 64_000_000;
    private const int MaxEdge = 2560;
    /// <summary>细节度采样步长上限（≥128 边时按步长抽样，避免整图逐像素读）。</summary>
    private const int DescribeSamples = 128;

    private sealed class Source
    {
        internal Bitmap Image = null!;
        internal Color Average;
        internal float AverageLuma;
        internal float DetailScore;
        internal long Used;
        /// <summary>正在构建模糊变体的在途引用数：>0 时禁止 <see cref="EvictSources"/> 释放本图。</summary>
        internal int Pins;
    }

    private sealed class Variant
    {
        internal Bitmap Image = null!;
        internal bool Owned;
        internal Color Average;
        internal long Used;
    }

    private static readonly Dictionary<string, Source> Sources = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Variant> Variants = new(StringComparer.Ordinal);
    private static readonly object Gate = new();

    /// <summary>已缓存源图条数（诊断/测试复算载体；上界 = <see cref="Capacity"/>）。</summary>
    internal static int CachedSourceCount
    {
        get
        {
            lock (Gate)
            {
                return Sources.Count;
            }
        }
    }

    /// <summary>已缓存模糊变体条数（诊断/测试复算载体；上界 = <see cref="Capacity"/>）。</summary>
    internal static int CachedVariantCount
    {
        get
        {
            lock (Gate)
            {
                return Variants.Count;
            }
        }
    }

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
            if (Variants.TryGetValue(key, out var hit))
            {
                hit.Used = Environment.TickCount64;
                image = hit.Image;
                average = hit.Average;
                return true;
            }
        }

        // pin=true：确保本调用返回后 source.Image 在模糊构建期间不被后台 Preload 的 EvictSources 释放。
        if (!TryEnsureSource(spec, out var source, pin: true)) return false;

        Bitmap variantImage;
        bool owned;
        try
        {
            if (radius > 0)
            {
                variantImage = SurfaceRaster.Blur(source.Image, radius);
                owned = true;
            }
            else
            {
                // 无模糊 ⇒ 直接共享源图（避免整图复制）；淘汰侧按 Owned 决定是否 Dispose。
                variantImage = source.Image;
                owned = false;
            }
        }
        catch
        {
            lock (Gate) source.Pins--;
            throw;
        }

        lock (Gate)
        {
            if (Variants.TryGetValue(key, out var existing))
            {
                if (owned) variantImage.Dispose();
                existing.Used = Environment.TickCount64;
                source.Pins--;
                image = existing.Image;
                average = existing.Average;
                return true;
            }

            EvictVariants();
            Variants[key] = new Variant
            {
                Image = variantImage,
                Owned = owned,
                Average = source.Average,
                Used = Environment.TickCount64,
            };
            source.Pins--;
            image = variantImage;
            average = source.Average;
            return true;
        }
    }

    /// <summary>亮度/细节度度量（切图提示用）：缺源图 ⇒ 失败，不编造数值。</summary>
    /// <param name="spec">目录项。</param>
    /// <param name="averageLuma">平均亮度 0..1（Rec.601 加权）。</param>
    /// <param name="detailScore">细节度 0..1（抽样亮度标准差 / 0.25）。</param>
    internal static bool TryDescribe(SurfaceWallpaperSpec spec, out float averageLuma, out float detailScore)
    {
        if (!TryEnsureSource(spec, out var source))
        {
            averageLuma = 0f;
            detailScore = 0f;
            return false;
        }

        averageLuma = source.AverageLuma;
        detailScore = source.DetailScore;
        return true;
    }

    /// <summary>
    /// 后台预热源图（不阻塞 UI）：只解码 + 入源图缓存，不解模糊变体。
    /// <para>取消只影响本次等待：已完成的正确解码允许留在缓存（不改变选择、不覆盖新选择）。</para>
    /// </summary>
    /// <param name="spec">目录项。</param>
    /// <param name="cancellationToken">取消令牌（禁 None 字面量：调用方必须传真实令牌）。</param>
    internal static Task<bool> PreloadAsync(SurfaceWallpaperSpec spec, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Run(
            () =>
            {
                if (cancellationToken.IsCancellationRequested) return false;
                return TryEnsureSource(spec, out _);
            },
            cancellationToken);
    }

    /// <summary>清空缓存（卸载/测试）。共享变体不单独 Dispose（所有权在源图）。</summary>
    internal static void Reset()
    {
        lock (Gate)
        {
            foreach (var variant in Variants.Values)
            {
                if (variant.Owned) variant.Image.Dispose();
            }

            Variants.Clear();
            foreach (var source in Sources.Values) source.Image.Dispose();
            Sources.Clear();
        }
    }

    private static bool TryEnsureSource(SurfaceWallpaperSpec spec, out Source source, bool pin = false)
    {
        lock (Gate)
        {
            if (Sources.TryGetValue(spec.Identity, out var cached))
            {
                cached.Used = Environment.TickCount64;
                if (pin) cached.Pins++;
                source = cached;
                return true;
            }
        }

        if (!TryDecodeSource(spec, out var decoded, out var average, out var luma, out var detail))
        {
            source = null!;
            return false;
        }

        lock (Gate)
        {
            if (Sources.TryGetValue(spec.Identity, out var existing))
            {
                decoded.Dispose();
                existing.Used = Environment.TickCount64;
                if (pin) existing.Pins++;
                source = existing;
                return true;
            }

            EvictSources();
            var entry = new Source
            {
                Image = decoded,
                Average = average,
                AverageLuma = luma,
                DetailScore = detail,
                Used = Environment.TickCount64,
                Pins = pin ? 1 : 0,
            };
            Sources[spec.Identity] = entry;
            source = entry;
            return true;
        }
    }

    private static void EvictVariants()
    {
        while (Variants.Count >= Capacity)
        {
            string? oldestKey = null;
            var oldest = long.MaxValue;
            foreach (var pair in Variants)
            {
                if (pair.Value.Used >= oldest) continue;
                oldest = pair.Value.Used;
                oldestKey = pair.Key;
            }

            if (oldestKey is null) return;
            var variant = Variants[oldestKey];
            if (variant.Owned) variant.Image.Dispose();
            Variants.Remove(oldestKey);
        }
    }

    /// <summary>淘汰源图：被共享变体引用的源图**不淘汰**（否则变体持有已释放位图）。</summary>
    private static void EvictSources()
    {
        while (Sources.Count >= Capacity)
        {
            string? oldestKey = null;
            var oldest = long.MaxValue;
            foreach (var pair in Sources)
            {
                if (pair.Value.Used >= oldest) continue;
                // 在途变体构建（TryGet 锁外 Blur）或已登记变体仍在借用本图 ⇒ 不可释放。
                if (pair.Value.Pins > 0 || IsReferenced(pair.Value.Image)) continue;
                oldest = pair.Value.Used;
                oldestKey = pair.Key;
            }

            if (oldestKey is null) return;
            Sources[oldestKey].Image.Dispose();
            Sources.Remove(oldestKey);
        }
    }

    private static bool IsReferenced(Bitmap image)
    {
        foreach (var variant in Variants.Values)
        {
            if (ReferenceEquals(variant.Image, image)) return true;
        }

        return false;
    }

    private static bool TryDecodeSource(
        SurfaceWallpaperSpec spec, out Bitmap bitmap, out Color average, out float averageLuma, out float detailScore)
    {
        bitmap = null!;
        average = Color.Empty;
        averageLuma = 0f;
        detailScore = 0f;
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

            average = SurfaceRaster.TryAverageArgb(scaled, new Rectangle(0, 0, scaled.Width, scaled.Height), out var argb)
                ? Color.FromArgb(argb)
                : Color.FromArgb(255, 32, 32, 32);
            Describe(scaled, out averageLuma, out detailScore);

            bitmap = scaled;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
        {
            SurfaceAmbientLog.RecordWallpaper("decode-failed", spec.Id, ex.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// 度量：抽样（≤<see cref="DescribeSamples"/> 边）算亮度均值与标准差。
    /// <para>公式（单源，可复算）：luma = (0.299R+0.587G+0.114B)/255；detail = clamp(σ(luma)/0.25, 0, 1)。</para>
    /// </summary>
    private static void Describe(Bitmap image, out float averageLuma, out float detailScore)
    {
        var step = Math.Max(1, Math.Max(image.Width, image.Height) / DescribeSamples);
        double sum = 0;
        double sumSquares = 0;
        var count = 0;
        for (var y = 0; y < image.Height; y += step)
        {
            for (var x = 0; x < image.Width; x += step)
            {
                var luma = SurfaceWallpaperMetrics.Luma(image.GetPixel(x, y));
                sum += luma;
                sumSquares += (double)luma * luma;
                count++;
            }
        }

        if (count == 0)
        {
            averageLuma = 0f;
            detailScore = 0f;
            return;
        }

        averageLuma = (float)(sum / count);
        var variance = Math.Max(0d, sumSquares / count - (double)averageLuma * averageLuma);
        detailScore = Math.Clamp((float)Math.Sqrt(variance) / 0.25f, 0f, 1f);
    }

    private static (int Width, int Height) FitWithin(int width, int height, int maxEdge)
    {
        var longest = Math.Max(width, height);
        if (longest <= maxEdge) return (width, height);
        var factor = maxEdge / (float)longest;
        return (Math.Max(1, (int)Math.Round(width * factor)), Math.Max(1, (int)Math.Round(height * factor)));
    }
}