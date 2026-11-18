#nullable enable

using System;
using Share.SurfacePaint.Hosting;

namespace FrontEndDriven.Hosting.Surface;

/// <summary>
/// 单窗口的 Surface 运行态（**所有权 = 窗口**）：当前只承载呈现设置，后续材质/页色/宿主事实按窗口逐步并入。
/// <para>与旧静态开关的区别：同一进程的多窗口各持一份；一个窗口切质量/关引擎不会影响另一个窗口。</para>
/// <para>写入只允许本窗口宿主（UI 线程）调用；读取方（组合器/后端/页面场）只读快照。</para>
/// </summary>
internal sealed class SurfaceWindowState : ISurfacePresentationSource
{
    private readonly object _gate = new();
    private SurfacePresentationSettings? _override;

    /// <summary>按窗口 id 构造（窗口关闭即随宿主释放）。</summary>
    /// <param name="windowId">窗口 id（与刷新宿主的 <c>_windowId</c> 同源）。</param>
    public SurfaceWindowState(string windowId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(windowId);
        WindowId = windowId;
    }

    /// <summary>窗口 id（诊断与缓存域键）。</summary>
    public string WindowId { get; }

    /// <inheritdoc />
    /// <remarks>
    /// 未显式设置本窗口覆盖 ⇒ **实时回落**旧静态开关：既有「全局画质设置」路径继续对所有窗口生效；
    /// 一旦 <see cref="ApplyPresentation"/> 写入覆盖，本窗口才与全局解耦。
    /// </remarks>
    public SurfacePresentationSettings Current
    {
        get
        {
            lock (_gate)
            {
                return _override ?? SurfacePresentationSettings.FromLegacy();
            }
        }
    }

    /// <summary>本窗口呈现设置代次（每次显式覆盖/清除 +1；缓存/日志键用）。</summary>
    public long Revision { get; private set; }

    /// <summary>设置本窗口的呈现设置（per-window 覆盖；换值即换代次）。</summary>
    public void ApplyPresentation(SurfacePresentationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_gate)
        {
            _override = settings;
            Revision++;
        }
    }

    /// <summary>清除本窗口覆盖，回到「实时跟随全局设置」。</summary>
    public void ClearPresentationOverride()
    {
        lock (_gate)
        {
            _override = null;
            Revision++;
        }
    }
}
