#nullable enable

using System.Globalization;

namespace Share.SurfacePaint.Composition;

/// <summary>
/// 修订键的**唯一计算点**（设计稿 §2.6 的 H(...)）。
/// <para>为什么不用 <c>string.GetHashCode</c>：它跨进程不稳定，日志/落盘复算会对不上。
/// 这里用 FNV-1a 64 位，同输入恒同键。</para>
/// <para>几何（取样/落笔矩形）也进键：它们改变像素，属「任何一项变化都必须产生新 face」。
/// 脏矩形**不**进键：它是本拍提示，不是像素身份。</para>
/// </summary>
public static class SurfaceRevision
{
    private const ulong OffsetBasis = 14695981039346656037UL;
    private const ulong Prime = 1099511628211UL;

    /// <summary>计算修订键（同输入恒同值；跨进程稳定）。</summary>
    /// <param name="request">合成请求（调用方应先 <see cref="SurfaceComposeRequest.EnsureValid"/>）。</param>
    public static string Compute(in SurfaceComposeRequest request)
    {
        var hash = OffsetBasis;

        AddText(ref hash, request.Window.WindowId);
        AddInt(ref hash, request.Window.Dpi);
        AddInt(ref hash, request.Window.WidthPx);
        AddInt(ref hash, request.Window.HeightPx);
        AddText(ref hash, request.Window.Quality);
        AddLong(ref hash, request.Window.GeometryRevision);

        AddText(ref hash, request.MaterialId);
        AddLong(ref hash, request.MaterialRevision);
        AddText(ref hash, request.StateId);
        AddInt(ref hash, (int)request.FallbackStep);
        AddInt(ref hash, (int)request.BackdropKind);
        // 背板版本只对**消费背板的 face** 参与身份：纯实心面（BackdropKind=None）不读背板像素，
        // 背板换版不得让它重产（否则制造「无效合成」）。
        if (request.BackdropDependent) AddLong(ref hash, request.BackdropVersion);
        AddInt(ref hash, System.BitConverter.SingleToInt32Bits(request.EffectiveSigmaDip));
        AddText(ref hash, request.BlurRecipeId);
        AddInt(ref hash, (int)request.Outlet);
        AddInt(ref hash, (int)request.Writer);

        AddInt(ref hash, request.Source.X);
        AddInt(ref hash, request.Source.Y);
        AddInt(ref hash, request.Source.Width);
        AddInt(ref hash, request.Source.Height);
        AddInt(ref hash, request.Destination.X);
        AddInt(ref hash, request.Destination.Y);
        AddInt(ref hash, request.Destination.Width);
        AddInt(ref hash, request.Destination.Height);

        return "rev-" + hash.ToString("x16", CultureInfo.InvariantCulture);
    }

    private static void AddText(ref ulong hash, string? value)
    {
        if (value is null)
        {
            AddInt(ref hash, -1);
            return;
        }

        AddInt(ref hash, value.Length);
        foreach (var ch in value)
        {
            hash ^= ch;
            hash *= Prime;
        }
    }

    private static void AddInt(ref ulong hash, int value)
    {
        hash ^= (uint)value;
        hash *= Prime;
    }

    private static void AddLong(ref ulong hash, long value)
    {
        AddInt(ref hash, (int)(value & 0xFFFFFFFF));
        AddInt(ref hash, (int)((value >> 32) & 0xFFFFFFFF));
    }
}
