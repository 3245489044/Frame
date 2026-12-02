#nullable enable

using System;
using Card.Contract.Plan;
using Modules.CapabilityResolution;
using Share.SurfacePaint.Carrier;
using Ui.Vocabulary;

namespace Share.SurfacePaint.Composition;

/// <summary>
/// 单张 face 的合成请求（合成层的唯一输入；除脏矩形与「不依赖背板时的背板版本」外，全部字段参与修订键，缺一即抛）。
/// <para>请求只描述「要什么面」，不含像素生产者、不采样背板、不计算模糊——
/// 这些属于其他层；本层据此做缓存命中 / 失效判定。</para>
/// <para>类型身份复用 <see cref="Share.SurfacePaint.Carrier"/> 的共享契约（窗口键 / 矩形 / 写出口 / 写者），
/// 本层不另立第二份。</para>
/// </summary>
/// <param name="Window">窗口作用域（DPI/尺寸/质量/几何修订）。</param>
/// <param name="TargetKey">目标稳定键（控件/卡片键）。</param>
/// <param name="MaterialId">材质 id（唯一身份）。</param>
/// <param name="MaterialRevision">材质/主题修订号。</param>
/// <param name="StateId">状态 id（hover/press/focus/default）。</param>
/// <param name="FallbackStep">回落梯度步。</param>
/// <param name="BackdropKind">背板来源类别（<see cref="UiBackdropKind.None"/> = 纯实心）。</param>
/// <param name="BackdropVersion">背板版本（-1 = 无背板）。</param>
/// <param name="EffectiveSigmaDip">有效模糊 σ（DIP；0 = 不模糊）。</param>
/// <param name="BlurRecipeId">模糊配方身份（预算档投影）。</param>
/// <param name="Outlet">写出口。</param>
/// <param name="Writer">像素写者。</param>
/// <param name="Source">源取样矩形（实心/Css 可为空）。</param>
/// <param name="Destination">落笔目标矩形（像素；非空）。</param>
public readonly record struct SurfaceComposeRequest(
    WindowSurfaceKey Window,
    string TargetKey,
    string MaterialId,
    long MaterialRevision,
    string StateId,
    SurfaceFallbackStep FallbackStep,
    UiBackdropKind BackdropKind,
    long BackdropVersion,
    float EffectiveSigmaDip,
    string BlurRecipeId,
    UiWriteOutlet Outlet,
    SurfaceWriterKind Writer,
    SurfaceRectPx Source,
    SurfaceRectPx Destination)
{
    /// <summary>
    /// 本拍允许重画的脏矩形（像素；null / 空 = 不做局部裁剪）。
    /// <para>只影响「未命中且不相交」的新 face 是否值得产：首帧仍必须全量（见 <c>ComposeFrame</c>）。</para>
    /// </summary>
    public SurfaceRectPx? DirtyPx { get; init; }

    /// <summary>是否依赖背板像素（纯实心面为 false）。</summary>
    public bool BackdropDependent => BackdropKind != UiBackdropKind.None;

    /// <summary>是否消费模糊像素（σ &gt; 0）。</summary>
    public bool NeedsBlur => EffectiveSigmaDip > 0f;

    /// <summary>
    /// 校验请求（结构事实，缺项即抛；禁止默认值补位后当成合法请求）。
    /// </summary>
    public static void Validate(in SurfaceComposeRequest request)
    {
        ValidateWindow(request.Window);

        if (string.IsNullOrWhiteSpace(request.TargetKey))
        {
            throw new ArgumentException("目标键不得为空：缺键的 face 必然串味", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.MaterialId))
        {
            throw new ArgumentException("材质 id 不得为空", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.StateId))
        {
            throw new ArgumentException("状态 id 不得为空（无状态请显式给 default）", nameof(request));
        }

        if (!Enum.IsDefined(request.FallbackStep))
        {
            throw new ArgumentOutOfRangeException(nameof(request), request.FallbackStep, "未知回落档位");
        }

        if (!Enum.IsDefined(request.BackdropKind))
        {
            throw new ArgumentOutOfRangeException(nameof(request), request.BackdropKind, "未知背板类别");
        }

        if (request.BackdropVersion < -1)
        {
            throw new ArgumentOutOfRangeException(nameof(request), request.BackdropVersion, "背板版本必须 >= -1");
        }

        if (!float.IsFinite(request.EffectiveSigmaDip) || request.EffectiveSigmaDip < 0f)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request), request.EffectiveSigmaDip, "σ 必须为有限非负数");
        }

        if (string.IsNullOrWhiteSpace(request.BlurRecipeId))
        {
            throw new ArgumentException("模糊配方 id 不得为空（不模糊请显式给 none）", nameof(request));
        }

        if (!Enum.IsDefined(request.Outlet))
        {
            throw new ArgumentOutOfRangeException(nameof(request), request.Outlet, "未知写出口");
        }

        if (!Enum.IsDefined(request.Writer))
        {
            throw new ArgumentOutOfRangeException(nameof(request), request.Writer, "未知像素写者");
        }

        if (request.Destination.IsEmpty)
        {
            throw new ArgumentException("落笔目标矩形不得为空", nameof(request));
        }

        if (request.DirtyPx is { } dirty && (dirty.Width < 0 || dirty.Height < 0))
        {
            throw new ArgumentOutOfRangeException(nameof(request), dirty, "脏矩形尺寸不得为负");
        }
    }

    internal static void ValidateWindow(in WindowSurfaceKey window)
    {
        if (string.IsNullOrWhiteSpace(window.WindowId))
        {
            throw new ArgumentException("窗口 id 不得为空：无窗口命名空间的缓存必然串窗", nameof(window));
        }

        if (window.Dpi <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(window), window.Dpi, "DPI 必须为正");
        }

        if (window.WidthPx <= 0 || window.HeightPx <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(window), window.WidthPx + "x" + window.HeightPx, "窗口像素尺寸必须为正");
        }

        if (string.IsNullOrWhiteSpace(window.Quality))
        {
            throw new ArgumentException("质量档不得为空：它进修订键", nameof(window));
        }
    }
}
