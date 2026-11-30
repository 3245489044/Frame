#nullable enable

using System;
using FrontEndDriven.Diagnostics;
using Strategy.SurfaceHosting;

namespace FrontEndDriven.WinForms.Paint.Carrier.Skin;

/// <summary>
/// 窗口帧视图声明体检（**Frame 唯一发射点**）：把「端口已装 + 视图声明可用/不可用」这一机制事实
/// 落到 fde 词表，宿主只提供 <see cref="ISurfaceFrameViewFacts"/> 事实，不再自带 warm 门闩与日志。
/// <para>同一源实例只报一次（门闩在 <see cref="SkinDecoratorState.EnsureFrameSources"/>）；重复安装记 Debug。</para>
/// </summary>
internal static class SurfaceFrameSourceDiagnostics
{
    /// <summary>报告一次声明体检结果。</summary>
    /// <param name="source">已安装的视图声明端口。</param>
    /// <param name="moduleSource">已安装的宿主子模块端口（null ⇒ 装配未闭合，不得声称 warmed）。</param>
    /// <param name="repeat">同实例重复安装次数（0 = 首次）。</param>
    internal static void Report(
        ISurfaceFrameGatherSource source, ISurfaceFrameModuleSource? moduleSource, int repeat)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (repeat > 0)
        {
            FrontEndDrivenLog.Log("surface-frame-view-warm-skipped", new { repeat });
            return;
        }

        var facts = source as ISurfaceFrameViewFacts;
        var view = "-";
        string? sourcePath = null;
        string? fingerprint = null;
        string? diagnostic = null;
        var available = false;

        try
        {
            if (facts is not null)
            {
                if (!string.IsNullOrWhiteSpace(facts.ViewKey)) view = facts.ViewKey;
                sourcePath = facts.SourcePath;
                fingerprint = facts.Fingerprint;
                diagnostic = facts.Diagnostic;
            }

            // 端口安装事实必须两半都成立：gather（声明）+ module（宿主子模块）。
            // 只校验 gather 就发 warmed 会让「模块缺失」拖到首帧才以 port-missing 暴露。
            var moduleInstalled = moduleSource is not null;
            available = moduleInstalled && source.View is not null;
            if (!available && string.IsNullOrWhiteSpace(diagnostic))
            {
                diagnostic = moduleInstalled ? "视图未在声明面登记" : "宿主子模块端口未安装";
            }
        }
        catch (Exception ex)
        {
            // 端口取声明/取事实抛异常也是「不可用」的一种；同一 msgId 的字段集保持不变（禁双形态）。
            available = false;
            diagnostic = ex.Message;
        }

        FrontEndDrivenLog.Log(
            available ? "surface-frame-view-warmed" : "surface-frame-view-unavailable",
            new
            {
                view,
                available,
                sourcePath = sourcePath ?? "-",
                fingerprint = fingerprint ?? "-",
                diagnostic,
            });
    }
}
