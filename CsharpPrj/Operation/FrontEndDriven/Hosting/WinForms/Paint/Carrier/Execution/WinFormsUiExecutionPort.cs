#nullable enable

using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Card.Contract.Plan;
using Card.Contract.Ports;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using FrontEndDriven.WinForms.Paint.Carrier.Skin;

namespace FrontEndDriven.WinForms.Paint.Carrier.Execution;

/// <summary>
/// WinForms 执行端口（<see cref="IUiExecutionPort"/> 的**唯一** WinForms 实现）。
/// <para>纪律：只按 <see cref="UiExecutionOp.Channel"/> 落笔；不读呈现模型分支、不对控件类型/槽名做分支、
/// 不自取色（色值已由 Card 的投影段落定，本类只做值 → 平台调用的翻译）。</para>
/// <para>失败姿态：目标控件解析不到 ⇒ 记账可见（<c>UiExecutionPort_target_missing</c>），不静默跳过。</para>
/// </summary>
internal sealed class WinFormsUiExecutionPort : IUiExecutionPort
{
    private readonly Func<string, Control?> _resolve;

    // 逐控件位图缓存：键 = 最终 ARGB + 尺寸 + DPI（同代同尺寸不重复分配）。
    private static readonly ConditionalWeakTable<Control, ImageCache> Images = new();

    /// <summary>按控件键取控件（宿主装配期注入；不在此猜控件身份）。</summary>
    /// <param name="resolve">控件键 → 控件（<see cref="SurfaceAmbient.IdOf"/> 同源）。</param>
    internal WinFormsUiExecutionPort(Func<string, Control?> resolve)
    {
        _resolve = resolve ?? throw new ArgumentNullException(nameof(resolve));
    }

    /// <inheritdoc />
    public void Apply(UiExecutionPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        foreach (var op in plan.Ops)
        {
            var control = _resolve(op.ControlKey);
            if (control is null || control.IsDisposed)
            {
                // 计划给出的控件在此宿主不存在 = 宿主事实与计划不一致，必须可见。
                FrontEndDrivenLog.Log("UiExecutionPort_target_missing", new
                {
                    plan = plan.WindowKey,
                    control = op.ControlKey,
                    channel = op.Channel.ToString(),
                    note = op.Note,
                });
                continue;
            }

            switch (op.Channel)
            {
                case UiExecutionChannel.Visibility:
                    // 不落笔：显式卸除（原因已在 note），禁静默保留旧绘制。
                    SkinDecorator.Detach(control);
                    if (SkinDecorator.IsAttached(control)) ReportVisibilityNotExecuted(plan, op, "still-attached");
                    break;

                case UiExecutionChannel.Fill:
                    ApplyFill(control, op);
                    break;

                case UiExecutionChannel.Image:
                    ApplyImage(control, op);
                    break;

                case UiExecutionChannel.Stroke:
                    ApplyStroke(control, op);
                    break;
            }
        }
    }

    /// <summary>
    /// 执行「不落笔」并核验实际 Visibility op：只有计划确实含 Visibility/none 指令，才报告已执行。
    /// 接口无逐 op 结果通道，因此失败以结构化日志可见，不把「调用了 Apply」当成功。
    /// </summary>
    internal bool TryApplyNone(UiExecutionPlan plan, string controlKey, out string reason)
    {
        ArgumentNullException.ThrowIfNull(plan);
        UiExecutionOp? operation = null;
        foreach (var op in plan.Ops)
        {
            if (string.Equals(op.ControlKey, controlKey, StringComparison.Ordinal)
                && op.Channel == UiExecutionChannel.Visibility)
            {
                operation = op;
                break;
            }
        }

        if (operation is null)
        {
            reason = "visibility-op-missing";
            return false;
        }

        var control = _resolve(controlKey);
        if (control is null || control.IsDisposed)
        {
            reason = "target-missing";
            return false;
        }

        Apply(plan);
        if (SkinDecorator.IsAttached(control))
        {
            reason = "detach-not-confirmed";
            ReportVisibilityNotExecuted(plan, operation, reason);
            return false;
        }

        reason = string.Empty;
        return true;
    }

    private static void ReportVisibilityNotExecuted(UiExecutionPlan plan, UiExecutionOp op, string reason)
        => FrontEndDrivenLog.Log("UiExecutionPort_visibility_unconfirmed", new
        {
            plan = plan.WindowKey,
            control = op.ControlKey,
            note = op.Note,
            reason,
        });

    /// <summary>底色填充：<c>surface</c> 面归合成器（本条不写像素），<c>property</c> 面走统一属性出口。</summary>
    private static void ApplyFill(Control control, UiExecutionOp op)
    {
        if (IsSurface(op.Surface))
        {
            // 整窗合成切片：像素由 Composer 拥有（INV-1），本条只表达「已委托」。
            return;
        }

        // 计划已给最终 ARGB；复用投影器同一载体出口，避免直写绕过 alpha/圆角/所有权规则。
        var argb = unchecked((int)op.Argb);
        if (!WinFormsPropertyProjector.TryApplyPlannedColor(control, argb, out var reason))
        {
            FrontEndDrivenLog.Log("UiExecutionPort_fill_unavailable", new
            {
                control = control.Name,
                surface = op.Surface,
                reason,
                note = op.Note,
            });
        }
    }

    /// <summary>
    /// Detach 时释放执行端自己的位图租约；仅当当前 BackgroundImage 正是本缓存图时才解绑，
    /// 避免清掉叶子面/其他写者后换上的图。
    /// </summary>
    internal static void ReleaseControlResources(Control control)
    {
        if (!Images.TryGetValue(control, out var cache)) return;
        if (cache.Image is not null && ReferenceEquals(control.BackgroundImage, cache.Image))
            control.BackgroundImage = null;
        cache.Image?.Dispose();
        cache.Image = null;
        Images.Remove(control);
    }

    /// <summary>逐控件位图：贴 <see cref="Control.BackgroundImage"/>（控件仍自绘文字/勾选）。</summary>
    private static void ApplyImage(Control control, UiExecutionOp op)
    {
        var width = Math.Max(1, control.ClientSize.Width);
        var height = Math.Max(1, control.ClientSize.Height);
        var dpi = control.DeviceDpi;
        var cache = Images.GetValue(control, static _ => new ImageCache());
        if (cache.Matches(op.Argb, width, height, dpi))
        {
            control.BackgroundImageLayout = ImageLayout.Stretch;
            control.BackgroundImage = cache.Image;
            return;
        }

        var previous = cache.Image;
        cache.Image = CreateBitmap(op.Argb, width, height);
        cache.Argb = op.Argb;
        cache.Width = width;
        cache.Height = height;
        cache.Dpi = dpi;

        control.BackgroundImageLayout = ImageLayout.Stretch;
        control.BackgroundImage = cache.Image;
        previous?.Dispose();
    }

    /// <summary>描边：仅自绘外壳族（Flat 按钮）有可写边位；其余显式记账「本载体无声明边位」。</summary>
    private static void ApplyStroke(Control control, UiExecutionOp op)
    {
        if (control is ButtonBase button)
        {
            button.FlatAppearance.BorderSize = Math.Max(0, op.WidthPx);
            button.FlatAppearance.BorderColor = SurfaceColorOf.FromArgb(op.Argb);
            return;
        }

        FrontEndDrivenLog.Log("UiExecutionPort_stroke_unavailable", new
        {
            type = control.GetType().Name,
            control = control.Name,
            width = op.WidthPx,
            note = op.Note,
        });
    }

    private static bool IsSurface(string? surface)
        => string.Equals((surface ?? string.Empty).Trim(), "surface", StringComparison.OrdinalIgnoreCase);

    /// <summary>32bppARGB 位图（纯色面；不在此解析材质、不另算模糊）。</summary>
    private static Bitmap CreateBitmap(uint argb, int width, int height)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        var data = bitmap.LockBits(
            new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            var row = new int[width];
            Array.Fill(row, unchecked((int)argb));
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(row, 0, data.Scan0 + (y * data.Stride), width);
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        return bitmap;
    }

    private sealed class ImageCache
    {
        internal Bitmap? Image { get; set; }

        internal uint Argb { get; set; } = uint.MaxValue;

        internal int Width { get; set; } = -1;

        internal int Height { get; set; } = -1;

        internal int Dpi { get; set; } = -1;

        internal bool Matches(uint argb, int width, int height, int dpi)
            => Image is not null && Argb == argb && Width == width && Height == height && Dpi == dpi;
    }
}
