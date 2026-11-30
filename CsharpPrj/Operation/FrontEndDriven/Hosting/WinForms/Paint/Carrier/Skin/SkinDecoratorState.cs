#nullable enable

using System.Threading;

namespace FrontEndDriven.WinForms.Paint.Carrier.Skin;

/// <summary>
/// <see cref="SkinDecorator"/> 的运行期可变状态（**实例载体**）。
/// <para>
/// 静态侧只保留 <c>static readonly</c> 引用与转发入口，不再声明静态可变字段/自动属性（CW-09 / CM-GLOBAL-STATE）。
/// 形态与 <c>KeySpaceDeclarationHolder</c> 一致：消费方（Frame）定义持有者，组合根（Agent.Ui
/// <c>SurfaceThemeRuntime</c>）经 <see cref="SkinDecorator.ConfigureFrameSources"/> 做端口唯一写入，
/// Frame 侧不反向依赖 Agent.Ui。
/// </para>
/// </summary>
internal sealed class SkinDecoratorState
{
    private bool _enabled;

    /// <summary>是否启用 owner-draw（回退开关；默认关闭）。</summary>
    internal bool Enabled
    {
        get => Volatile.Read(ref _enabled);
        set => Volatile.Write(ref _enabled, value);
    }

    /// <summary>窗口帧视图声明端口（组合根注入一次；null ⇒ 渲染器走显式回退）。</summary>
    internal ISurfaceFrameGatherSource? FrameGatherSource { get; private set; }

    /// <summary>窗口帧宿主子模块装配端口（组合根注入一次；null ⇒ 渲染器可见降级）。</summary>
    internal ISurfaceFrameModuleSource? FrameModuleSource { get; private set; }

    /// <summary>最近一次报告过声明事实的端口实例（按引用去重；卸载时清空）。</summary>
    private ISurfaceFrameGatherSource? _reportedSource;

    /// <summary>同实例重复安装次数（幂等门可见化）。</summary>
    private int _reportRepeat;

    private readonly object _reportGate = new();

    /// <summary>端口唯一写入点（组合根装配期调用；幂等）。</summary>
    internal void ConfigureFrameSources(
        ISurfaceFrameGatherSource? gatherSource, ISurfaceFrameModuleSource? moduleSource)
    {
        FrameGatherSource = gatherSource;
        FrameModuleSource = moduleSource;

        // 材质/降级来源的安装点（E8）：Kernel 只持 IUiMaterialSource 接口，默认空来源；
        // 由 Paint 层在此组合端口单点安装实现，方向恒为 Paint → Kernel（禁 Kernel 反向 new Paint 实现）。
        FrontEndDriven.Kernel.UiKernelEntry.MaterialSource = PaintMaterialSource.Instance;
    }

    /// <summary>
    /// 端口安装 + 视图声明体检（**机制唯一入口**）：写入端口后按实例幂等报告一次；
    /// 同实例重复安装只记 Debug 计数（不重复装载声明、不重复刷 Info）。
    /// <para>卸载（null）只清报告门闩，不发射「不可用」——解绑不是缺陷事实。</para>
    /// </summary>
    internal void EnsureFrameSources(
        ISurfaceFrameGatherSource? gatherSource, ISurfaceFrameModuleSource? moduleSource)
    {
        ConfigureFrameSources(gatherSource, moduleSource);
        if (gatherSource is null)
        {
            lock (_reportGate)
            {
                _reportedSource = null;
                _reportRepeat = 0;
            }

            return;
        }

        var repeat = 0;
        lock (_reportGate)
        {
            if (ReferenceEquals(_reportedSource, gatherSource))
            {
                repeat = ++_reportRepeat;
            }
            else
            {
                _reportedSource = gatherSource;
                _reportRepeat = 0;
            }
        }

        SurfaceFrameSourceDiagnostics.Report(gatherSource, moduleSource, repeat);
    }
}
