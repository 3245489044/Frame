#nullable enable

using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Modules.Frameworks.Frame.Capture;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 背板结构证据与内容签名的**唯一采样实现**（载体无关，层 2）。
/// <para>
/// 一次遍历同时产出：
/// <c>Differing</c> = 相对不透明页色有差分的采样点数；
/// <c>Pairs/Detailed</c> = 相邻采样对中色彩跳变超过
/// <see cref="SurfaceBackdropContentClassifier.DetailDelta"/> 的比例。
/// </para>
/// <para>
/// 采样口径逐字保持既有实现：跨步 = <c>sqrt(面积 / 采样预算)</c>，下限 1 像素；
/// 逐行拷贝后跨步比较，避免 <c>GetPixel</c> 的逐点开销。
/// 这里刻意不复用 <see cref="SignatureDiff.StrideFor"/>：后者的语义是「增量抬升跨步直到点数不超过上限」，
/// 与「按面积开方定跨步、点数允许略超预算」不是同一判据；交换会改变采样点，进而改变分类结果。
/// </para>
/// <para>
/// 内容签名保持既有 FNV-1a 口径，仅作为帧缓存身份使用，不参与像素决策。
/// 注意：本实现的 offset basis 与 <c>MathematicalAlgorithms.Core.ContentSignature</c> 不同，
/// 不得互换；互换会改变签名、进而改变缓存命中（像素不变但重建节奏变）。
/// </para>
/// </summary>
public static class BackdropContentSampling
{
    /// <summary>页场差分采样的目标点数（跨步取整后不超过它）。</summary>
    public const int SampleBudget = 4096;

    /// <summary>颜色差阈值（B+G+R 绝对差之和；与页底色比较，用于证明页场层真的落成像素）。</summary>
    public const int ColorDelta = 6;

    /// <summary>页场像素签名（弱键）：页场位图每拍新建，签名让缓存身份不再依赖引用。</summary>
    private static readonly ConditionalWeakTable<Bitmap, SignatureBox> Signatures = new();

    /// <summary>跨步长度：使采样点数不超过 <see cref="SampleBudget"/>（下限 1 像素）。</summary>
    /// <param name="width">像素宽（&gt;0）。</param>
    /// <param name="height">像素高（&gt;0）。</param>
    public static int StrideOf(int width, int height)
    {
        var area = Math.Max(1L, (long)width * height);
        var stride = (int)Math.Sqrt(area / (double)SampleBudget);
        return Math.Max(1, stride);
    }

    /// <summary>给定尺寸与跨步时的采样点数（复用层 1 的唯一实现）。</summary>
    /// <param name="width">像素宽（&gt;0）。</param>
    /// <param name="height">像素高（&gt;0）。</param>
    /// <param name="stride">跨步像素数（&gt;0）。</param>
    public static int SampleCount(int width, int height, int stride)
        => SignatureDiff.SampleCount(width, height, stride);

    /// <summary>
    /// 背板结构证据的**唯一采集点**（一次遍历同时产出差分与细节）。
    /// </summary>
    /// <param name="bitmap">待采样的背板位图（物理像素）。</param>
    /// <param name="pageBase">不透明页底色（差分基准）。</param>
    /// <param name="stride">跨步像素数（来自 <see cref="StrideOf"/>）。</param>
    public static SurfaceContentEvidence Sample(Bitmap bitmap, Color pageBase, int stride)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(stride);

        var differing = 0;
        var pairs = 0;
        var detailed = 0;
        var rowBytes = bitmap.Width * 4;
        var row = new byte[rowBytes];
        var previous = new byte[rowBytes];
        var hasPrevious = false;
        var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (var y = 0; y < bitmap.Height; y += stride)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, rowBytes);

                for (var x = 0; x < bitmap.Width; x += stride)
                {
                    var index = x * 4;
                    var delta = Math.Abs(row[index] - pageBase.B)
                                + Math.Abs(row[index + 1] - pageBase.G)
                                + Math.Abs(row[index + 2] - pageBase.R);
                    if (delta > ColorDelta) differing++;
                }

                for (var x = 0; x + stride < bitmap.Width; x += stride)
                {
                    pairs++;
                    if (PixelDelta(row, x, x + stride) > SurfaceBackdropContentClassifier.DetailDelta) detailed++;
                }

                if (hasPrevious)
                {
                    for (var x = 0; x < bitmap.Width; x += stride)
                    {
                        pairs++;
                        if (PixelDelta(previous, row, x) > SurfaceBackdropContentClassifier.DetailDelta) detailed++;
                    }
                }

                // 交换缓冲：下一采样行写入旧 previous，本行成为纵向比较基准。
                (previous, row) = (row, previous);
                hasPrevious = true;
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        return new SurfaceContentEvidence(differing, pairs, detailed);
    }

    /// <summary>页场像素签名（64 位 FNV-1a；稀疏采样，避免整窗逐像素读取）。</summary>
    /// <param name="bitmap">页场位图。</param>
    public static long SignatureOf(Bitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);

        var box = Signatures.GetValue(bitmap, static _ => new SignatureBox());
        var value = Volatile.Read(ref box.Value);
        if (value != 0L)
        {
            return value;
        }

        value = ComputeSignature(bitmap) | 1L;
        Volatile.Write(ref box.Value, value);
        return value;
    }

    private static long ComputeSignature(Bitmap bitmap)
    {
        const int TargetSamples = 1024;
        var width = bitmap.Width;
        var height = bitmap.Height;
        if (width <= 0 || height <= 0)
        {
            return 0L;
        }

        var step = Math.Max(1, (int)Math.Sqrt((double)width * height / TargetSamples));
        var rect = new Rectangle(0, 0, width, height);
        var data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var hash = 1469598103934665603UL;
        try
        {
            var row = new byte[width * 4];
            for (var y = 0; y < height; y += step)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                for (var x = 0; x < width; x += step)
                {
                    var i = x * 4;
                    hash = (hash ^ row[i]) * 1099511628211UL;
                    hash = (hash ^ row[i + 1]) * 1099511628211UL;
                    hash = (hash ^ row[i + 2]) * 1099511628211UL;
                    hash = (hash ^ row[i + 3]) * 1099511628211UL;
                }
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        return unchecked((long)hash);
    }

    /// <summary>同一行内两个采样像素的 B+G+R 绝对差之和。</summary>
    private static int PixelDelta(byte[] row, int left, int right)
        => Math.Abs(row[left * 4] - row[right * 4])
           + Math.Abs(row[left * 4 + 1] - row[right * 4 + 1])
           + Math.Abs(row[left * 4 + 2] - row[right * 4 + 2]);

    /// <summary>两条采样行在同一列上的 B+G+R 绝对差之和。</summary>
    private static int PixelDelta(byte[] first, byte[] second, int x)
        => Math.Abs(first[x * 4] - second[x * 4])
           + Math.Abs(first[x * 4 + 1] - second[x * 4 + 1])
           + Math.Abs(first[x * 4 + 2] - second[x * 4 + 2]);

    private sealed class SignatureBox
    {
        internal long Value;
    }
}
